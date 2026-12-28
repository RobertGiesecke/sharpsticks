using System.Collections.Immutable;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// Which branch of a profile this window shows, and the branch that a conflict with another window makes (library
// design, section 6c and "Keeping several editors in step").
public partial class Editor
{
	private const string BranchStorage = "sharpsticks.branch.";

	/// <summary>The open workspace is moving to another branch. Nothing may be saved on either of them meanwhile.</summary>
	private bool _IsBranching;

	private bool _IsReturning;

	/// <summary>Apply on a branch that doesn't run waits for the answer whether it is to run.</summary>
	private bool _AsksToRun;

	/// <summary>Names a branch among those of all profiles.</summary>
	internal static string KeyOf(string profileId, string branch) => $"{profileId}/{branch}";

	private static string? KeyOf(Workspace? work) => work?.Key;

	private static void WriteBranch(Utf8JsonWriter json, Workspace work)
	{
		json.WriteString("profile", work.ProfileId);
		json.WriteString("branch", work.Branch);
	}

	private StoredProfile? OpenProfile => _Profiles?.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, _Work?.ProfileId));

	/// <summary>Whether the branch that is shown is the one that runs, or would run.</summary>
	private bool ShowsRunning => OpenProfile is not { } profile || _Work!.Branch == profile.Open;

	private static string BranchName(StoredProfile? profile, string branch) =>
		profile?.Branches.FirstOrDefault(other => other.Id == branch)?.Name ?? "Default";

	// The tab's own storage: every window has its own, and it is still there after a reload.
	private string? RememberedBranch(string profileId) =>
		((IJSInProcessRuntime)Js).Invoke<string?>("sessionStorage.getItem", BranchStorage + profileId) is { } branch
		&& _Profiles?.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, profileId))?.Branches.Any(other => other.Id == branch) == true
			? branch
			: null;

	private void RememberBranch(string profileId, string branch) =>
		((IJSInProcessRuntime)Js).InvokeVoid("sessionStorage.setItem", BranchStorage + profileId, branch);

	private Task OpenBranchAsync(string branch) => Try(async () =>
	{
		await LoadAsync(_Work!.ProfileId, branch);
		_FocusNext = FocusList;
	});

	/// <summary>The branch that this window shows was removed.</summary>
	private async Task LeaveBranchAsync(Workspace work)
	{
		_DraftWait?.Cancel();
		_Synced.Remove(work.Key);
		await Try(() => LoadAsync(work.ProfileId, OpenProfile!.Open));
		_Notice ??= "The branch was removed in another window.";
		StateHasChanged();
	}

	private Task RenameBranchAsync(string name) => Try(async () => TakeProfiles(await _Host!.AskAsync("branch.rename", json =>
	{
		WriteBranch(json, _Work!);
		json.WriteString("name", name);
	})));

	private Task RemoveBranchAsync() => Try(async () =>
	{
		var work = _Work!;
		await LoadAsync(work.ProfileId, OpenProfile!.Open);
		TakeProfiles(await _Host!.AskAsync("branch.delete", json => WriteBranch(json, work)));
		_FocusNext = FocusList;
	});

	/// <summary>Takes something from another branch or from a version. The app keeps what is here before.</summary>
	private async Task TakeOverAsync(ImmutableArray<ProfileChange> changes)
	{
		// What is kept should have the last edits too.
		await SaveDraftAsync();
		_Work!.Cause = EditorSession.TakeOverCause;
		Take(changes);
	}

	private void Take(ImmutableArray<ProfileChange> changes)
	{
		try
		{
			_Work!.Edit(document => ProfileDiff.Apply(document, changes));
		}
		catch (ProfileException exception)
		{
			_Notice = exception.Message;
		}
	}

	/// <summary>
	/// The edits made here contradict those of another window, which has saved first. They go to a new branch that
	/// starts where both were the same. The shared branch stays as the other window has made it.
	/// </summary>
	private async Task BranchOffAsync(Workspace work, ProfileDocument start, BranchConflict conflict)
	{
		_IsBranching = true;
		try
		{
			var sent = work.Document;
			var reply = await _Host!.AskAsync("branch.create", json =>
			{
				WriteBranch(json, work);
				json.WriteString("name", $"From another window, {DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture)}");
				json.WritePropertyName("start");
				json.WriteRawValue(ProfileJson.Write(start));
				json.WritePropertyName("document");
				json.WriteRawValue(ProfileJson.Write(sent));
			});
			Move(work, () => work.BranchOff(reply.GetProperty("branch").GetString()!, start, conflict));
			_Synced[work.Key] = new(sent, reply.GetProperty("serial").GetInt64());
			TakeProfiles(reply);
		}
		catch (HostException exception)
		{
			// Still not saved. The next edit tries it again.
			_Notice = $"Your changes can’t be saved as a new branch: {exception.Message}";
			StateHasChanged();
		}
		finally
		{
			_IsBranching = false;
		}

		if (work == _Work)
		{
			await SayOpenAsync();
			SaveDraftSoon();
		}
	}

	/// <summary>The workspace shows another branch from now on, with its steps for undo.</summary>
	private void Move(Workspace work, Action move)
	{
		var isOpen = work == _Work;
		_Synced.Remove(work.Key);
		_Unapplied.Remove(work.Key);
		if (isOpen)
		{
			// The new state is saved when the app's answer to it is known.
			_DraftWait?.Cancel();
			work.Changed -= OnWorkChanged;
		}

		move();
		if (isOpen)
		{
			work.Changed += OnWorkChanged;
		}
		else
		{
			_Unapplied[work.Key] = work;
		}

		RememberBranch(work.ProfileId, work.Branch);
	}

	/// <summary>Goes back to the shared branch once the user has taken the other value everywhere.</summary>
	private void ReturnIfSettled(Workspace work)
	{
		if (work.Conflict is { } conflict && conflict.Open(work.Document).IsEmpty)
		{
			_ = ReturnAsync(work, () => work.Conflict?.Open(work.Document).IsEmpty == true);
		}
	}

	private void OnConflictUndone() => _ = ReturnAsync(_Work!, static () => true);

	/// <param name="isWanted">Asked again when nothing else is going on: a drag passes many values.</param>
	private async Task ReturnAsync(Workspace work, Func<bool> isWanted)
	{
		if (_IsReturning)
		{
			return;
		}

		_IsReturning = true;
		try
		{
			while (IsBusy || IsHolding)
			{
				await Task.Delay(_Turn);
			}

			if (work == _Work && work.Conflict is { } conflict && isWanted())
			{
				_IsBranching = true;
				await ReturnAsync(work, conflict);
			}
		}
		catch (HostException exception) when (exception.Code == UnknownBranchCode)
		{
			// Nowhere to go back to, so the edits stay where they are.
			work.SetConflict(null);
		}
		catch (Exception exception) when (exception is HostException or ProfileException)
		{
			_Notice = exception.Message;
		}
		catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The connection is gone, which the page says by itself.
		}
		finally
		{
			_IsReturning = _IsBranching = false;
		}

		SaveDraftSoon();
		StateHasChanged();
	}

	private async Task ReturnAsync(Workspace work, BranchConflict conflict)
	{
		var state = ForeignChange.Read(await _Host!.AskAsync("profile.get", json =>
		{
			json.WriteString("profile", work.ProfileId);
			json.WriteString("branch", conflict.Shared);
		}));
		var stored = state.Stored!.Value;
		var theirs = state.Draft ?? stored.Document;
		var (next, again) = conflict.GoBack(theirs, work.Document);
		if (again is not null)
		{
			work.Edit(_ => next);
			work.SetConflict(again);
			return;
		}

		var left = work.Branch;
		Move(work, () => work.GoBackTo(conflict.Shared, stored, next));
		_Synced[work.Key] = new(ProfileJson.Write(work.Document) == ProfileJson.Write(theirs) ? work.Document : theirs, state.Serial);
		TakeProfiles(await _Host!.AskAsync("branch.delete", json =>
		{
			json.WriteString("profile", work.ProfileId);
			json.WriteString("branch", left);
		}));
		await SayOpenAsync();
	}
}
