using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Changes that aren't in the profile, as the app keeps them. They were made on another state than the one stored now.</summary>
public sealed record OldDraft
{
	public required ProfileDocument Document { get; init; }
	public required DateTime SavedAt { get; init; }

	/// <summary>The file has changed just now, while the page showed the profile.</summary>
	public bool IsLive { get; init; }

	/// <summary>What the version is called that keeps the changes if the file is used.</summary>
	public string VersionName => VersionText.OfEdits(SavedAt.ToLocalTime(), DateTime.Now);
}

// Every change goes to the app a moment after the last one. The app decides what becomes of it: while the profile
// doesn't run, a state without errors is the profile from then on. With errors, or while it runs, it is a draft that
// waits next to it (library design, "Saving, and Apply only while running").
public partial class Editor
{
	private static readonly TimeSpan _DraftDelay = TimeSpan.FromSeconds(1);

	/// <summary>An edit waits no longer than this for the ones after it, except during a drag.</summary>
	private static readonly TimeSpan _LongestDelay = TimeSpan.FromSeconds(2);

	/// <summary>How long to wait before looking again whether something else is done.</summary>
	private static readonly TimeSpan _Turn = TimeSpan.FromMilliseconds(50);

	/// <summary>What the app and this page both know of a branch.</summary>
	/// <param name="Document">The app's draft, or the applied state if there is none.</param>
	/// <param name="Serial">Which state that is. The app refuses to replace a later one.</param>
	private readonly record struct SyncedState(ProfileDocument Document, long Serial);

	// By the key of the workspace.
	private readonly Dictionary<string, SyncedState> _Synced = new(ProfileIds.Comparer);
	private TypedNumber _TypedNumber = null!;
	private CancellationTokenSource? _DraftWait;

	/// <summary>Since when there is something to save.</summary>
	private long? _UnsavedSince;
	private bool _IsSaving;

	/// <summary>Another number says that there are other versions than before.</summary>
	private int _VersionStamp;

	/// <summary>
	/// Why the profile that Start runs isn't what is shown. Null if it is, or while the game runs it: then the
	/// Apply button says it.
	/// </summary>
	private string? Unsaved
	{
		get
		{
			if (_Work is not { Pending: > 0, CanStart: true } work || IsRunning || !ShowsRunning)
			{
				return null;
			}

			if (work.Errors > 0)
			{
				return $"Not saved to the profile: {work.Errors} to fix. {LastValid}";
			}

			// A moment later it is saved, which needs no words. Only the user's own code takes longer.
			return HasUnsavedDraft(work) || _IsSaving ? null
				: work.Custom?.Status switch
				{
					CustomBuildStatus.Building => "Saved to the profile when your code is built.",
					CustomBuildStatus.Failed => $"Not saved to the profile: your code doesn’t build. {LastValid}",
					_ => null,
				};
		}
	}

	private string LastValid => Word is null ? "Start runs the last valid state." : "It goes on with the last valid state.";

	/// <summary>Whether the page has more of a profile than the app: changes that wait, or the steps for undo.</summary>
	private static bool IsWorthKeeping(Workspace work) => work.NeedsDraft || work.CanUndo || work.CanRedo;

	/// <summary>Waits for an answer. Until then nothing can be edited, which would replace the draft.</summary>
	private OldDraft? _OldDraft;

	// A page can't be told in C# that it is being closed. The pointer leaves it on the way to the tab's close button.
	private EventCallback<MouseEventArgs> RootLeave => new(Quiet.Instance, (Func<MouseEventArgs, Task>)(_ => Task.WhenAll(SaveDraftAsync(), KeepPlaceAsync())));

	/// <summary>With the keyboard it goes without the pointer: a reload, or closing the tab if the browser tells the page of that key.</summary>
	private static bool IsLeaving(KeyboardEventArgs args) => args.Key == "F5" || ((args.CtrlKey || args.MetaKey) && args.Key is "r" or "R" or "w" or "W" or "F4");

	/// <summary>What the app gets just now. It hasn't answered yet.</summary>
	private (string Key, ProfileDocument Document)? _Sending;

	/// <summary>The same, but also while only the file of the device library is saved.</summary>
	private (Workspace Work, ProfileDocument Document)? _Underway;

	/// <summary>
	/// Whether the app doesn't have what the page shows: neither as what it was sent last, answered or not, nor in the file of
	/// the device library. What it had before a save that is under way doesn't count: undo leads back to exactly that.
	/// </summary>
	private bool HasUnsavedDraft(Workspace? work)
	{
		if (work is null)
		{
			return false;
		}

		var known = _Sending is { } sending && ProfileIds.Comparer.Equals(sending.Key, work.Key) ? sending.Document
			: _Synced.TryGetValue(work.Key, out var synced) ? synced.Document
			: null;
		return !ReferenceEquals(work.Document, known) || _Unanswered.ContainsKey(work.Key) || Shared.HasUnanswered(work) || Shared.ToSave(work) is not null;
	}

	/// <summary>The app has answered. Whatever was done here since is saved next, also if it was only taken back.</summary>
	private void SaveWhatIsLeft(Workspace work)
	{
		if (!HasUnsavedDraft(work))
		{
			return;
		}

		if (work == _Work)
		{
			SaveDraftSoon();
		}
		else
		{
			_ = SaveDraftAsync(work);
		}
	}

	/// <summary>Names the branch, and which state of it this page knows.</summary>
	private void WriteState(Utf8JsonWriter json, Workspace work)
	{
		WriteBranch(json, work);
		if (_Synced.TryGetValue(work.Key, out var synced))
		{
			json.WriteNumber("serial", synced.Serial);
		}
	}

	/// <summary>The branch as the app has it, with the changes that weren't applied when it was open last.</summary>
	/// <param name="branch">Null for the one that runs.</param>
	private async Task<(Workspace Work, OldDraft? Old)> FetchAsync(string profileId, string? branch)
	{
		var state = ForeignChange.Read(await _Host!.AskAsync("profile.get", json =>
		{
			json.WriteString("profile", profileId);
			if (branch is not null)
			{
				json.WriteString("branch", branch);
			}
		}));
		var (revision, document) = state.Stored!.Value;
		var work = new Workspace(profileId, revision, document, state.Branch);
		work.SetKnowsWindowInFront(_Automation?.FocusKnown ?? true);
		if (state.HasDevicesPending && Runs(work))
		{
			// The game goes on with the devices it was started with. Another object of the same profile is what Apply counts.
			work.MarkSaved(revision, document with { });
		}

		OldDraft? old = null;
		if (state.Draft is { } draft)
		{
			if (state.IsOldDraft)
			{
				old = new() { Document = draft, SavedAt = state.SavedAt };
			}
			else
			{
				work.Remember(draft);
				if (ProfileJson.Write(draft) != ProfileJson.Write(work.Document))
				{
					// One step, because the single changes are not kept. A branch that has just started has none.
					if (state.Join is { } join)
					{
						work.Adopt(draft, join: join);
					}
					else if (Shared.IsLibrary(draft.DeviceFile) && document.DeviceFile is { } former && !Shared.IsLibrary(former))
					{
						// Two libraries became one, and it was edited since. A step would lead back to the other library, for this profile alone.
						work.Restate(_ => draft, goesToLibrary: false);
					}
					else
					{
						work.Edit(_ => draft);
					}
				}
			}
		}

		_Synced[work.Key] = new(work.Document, state.Serial);
		_Unanswered.Remove(work.Key);
		Shared.Note(work);
		return (work, old);
	}

	/// <summary>Starts the wait again if there is something to save. Selecting something is not.</summary>
	private void SaveDraftSoon()
	{
		if (!HasUnsavedDraft(_Work))
		{
			_UnsavedSince = null;
			return;
		}

		WatchSaves();
		_UnsavedSince ??= Clock.GetTimestamp();
		var left = _LongestDelay - Clock.GetElapsedTime(_UnsavedSince.Value);
		var delay = _IsPressed || left > _DraftDelay ? _DraftDelay : left > TimeSpan.Zero ? left : TimeSpan.Zero;
		KeepPlaceSoon();
		_DraftWait?.Cancel();
		_DraftWait = new();
		_ = WaitAsync(_DraftWait.Token);

		async Task WaitAsync(CancellationToken cancellation)
		{
			try
			{
				await Task.Delay(delay, Clock, cancellation);

				while (_TypedNumber.IsHalf)
				{
					await Task.Delay(_Turn, Clock, cancellation);
				}
			}
			catch (OperationCanceledException)
			{
				return;
			}

			await SaveDraftAsync();
		}
	}

	private Task SaveDraftAsync()
	{
		_DraftWait?.Cancel();
		return SaveDraftAsync(_Work);
	}

	/// <summary>Whatever was edited in this page, also in profiles that aren't open anymore.</summary>
	/// <returns>False if the app doesn't have it all.</returns>
	private async Task<bool> SaveAllAsync()
	{
		_DraftWait?.Cancel();
		foreach (var work in Workspaces.ToList())
		{
			await SaveDraftAsync(work);
		}

		return !IsLost && !Workspaces.Any(HasUnsavedDraft);
	}

	private async Task SaveDraftAsync(Workspace? work)
	{
		// One at a time: each names the state that the one before has made.
		while (_IsSaving || _IsBranching || _IsCatchingUp)
		{
			await Task.Delay(_Turn, Clock);
		}

		// Apply decides what is left to save. It comes back here.
		if (_Applying || !HasUnsavedDraft(work))
		{
			return;
		}

		if (!ShowsRunning && work!.Errors == 0)
		{
			// This save becomes the profile's file.
			DevicesView.Of(work).StoreDetails();
		}

		var document = work!.Document;
		var (isStored, isAnswered) = (false, false);
		string? refusal = null;

		// What the app may have or not, unless it says so.
		ProfileDocument? sent = null;
		_IsSaving = true;
		WatchSaves();
		try
		{
			if (!await SettleUnansweredAsync(work))
			{
				return;
			}

			// The devices of a shared file go to that file first. If nothing else was changed, that is all.
			(var isSaved, refusal) = await SaveDevicesAsync(work);
			if (!isSaved)
			{
				return;
			}

			if (!HasUnsavedDraft(work) || SettleDevicesOnly(work))
			{
				isAnswered = true;
				return;
			}

			document = work.Document;
			_Sending = (work.Key, document);
			_Underway = (work, document);
			sent = IsLost ? null : document;
			var reply = await AskInTimeAsync(work.NeedsDraft ? "draft.save" : "draft.discard", json =>
			{
				WriteState(json, work);
				if (work.NeedsDraft)
				{
					json.WriteNumber("baseRevision", work.Revision);
					if (work.Cause is { } cause)
					{
						json.WriteString("cause", cause);
					}

					json.WritePropertyName("document");
					json.WriteRawValue(SharedDevices.Text(document));
				}
			});
			var serial = reply.GetProperty("serial").GetInt64();
			isStored = reply.TryGetProperty("stored", out _);
			var revision = isStored ? reply.GetProperty("revision").GetInt32() : 0;
			sent = null;
			work.Cause = null;
			_Synced[work.Key] = new(document, serial);
			isAnswered = true;
			if (isStored)
			{
				work.MarkSaved(revision, document);
			}

			if (reply.TryGetProperty("version", out _))
			{
				_VersionStamp++;
			}

			StateHasChanged();
		}
		catch (HostException exception) when (exception.Code == StaleCode)
		{
			// Another window was faster. Its state comes together with the edits made here, and is saved then.
			sent = null;
			await RefetchAsync(work);
		}
		catch (HostException exception) when (exception.Code != HostConnection.ClosedCode)
		{
			sent = null;

			// If it was removed, the event about that says so.
			refusal = exception.Code is UnknownCode or UnknownBranchCode ? null : $"Your changes can’t be saved: {exception.Message}";
		}
		catch (Exception exception)
		{
			// Without an answer, the next attempt asks first what the app has. An answer that nobody understands is none.
			if (!IsWithoutAnswer(exception))
			{
				Console.Error.WriteLine(exception);
			}
		}
		finally
		{
			(_IsSaving, _Sending, _Underway, _UnsavedSince) = (false, null, null, null);
			if (sent is not null)
			{
				_Unanswered[work.Key] = sent;
			}

			if (isAnswered)
			{
				NoteSaved(work);
				SaveWhatIsLeft(work);
			}
			else
			{
				NoteNotSaved(work, refusal);
			}
		}

		if (_Merge is { IsDue: true })
		{
			await NoteMergeAsync();
		}

		if (ReferenceEquals(work, _Work) && _Synced.TryGetValue(work.Key, out var synced) && ReferenceEquals(synced.Document, document) && work.Code is { } code)
		{
			// Nobody waits for it, and it can ask to save the edits again.
			_ = code.FollowPackagesAsync(document);
		}

		if (isStored)
		{
			await TakeNameAsync(work, document);
		}
	}

	/// <summary>The app tells the other windows about a new name of a profile, but not the one that has given it.</summary>
	private async Task TakeNameAsync(Workspace work, ProfileDocument saved)
	{
		if (_Profiles?.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, work.ProfileId)) is not { } listed
		    || saved.Name is null || listed.Name == saved.Name)
		{
			return;
		}

		try
		{
			TakeProfiles(await _Host!.AskAsync("profiles.get"));
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The list has the old name until something else changes in it.
		}
	}

	private void KeepOldDraft()
	{
		var draft = _OldDraft!;
		_OldDraft = null;
		_FocusNext = FocusList;

		// Saved again, now as one of the current state: the user has seen the question.
		_Work!.Edit(_ => draft.Document);
	}

	private async Task DiscardOldDraftAsync() => await Try(async () =>
	{
		var (work, draft) = (_Work!, _OldDraft!);
		try
		{
			// No undo brings them back, so they become a version.
			var reply = await _Host!.AskAsync("draft.discard", json =>
			{
				WriteState(json, work);
				json.WriteString("name", draft.VersionName);
				json.WritePropertyName("document");
				json.WriteRawValue(SharedDevices.Text(draft.Document));
			});
			_Synced[work.Key] = new(work.Document, reply.GetProperty("serial").GetInt64());
			_VersionStamp++;
			_OldDraft = null;
			_FocusNext = FocusList;
			FollowPackages(work);
		}
		catch (HostException exception) when (exception.Code == StaleCode)
		{
			// Answered in another window just now.
			await RefetchAsync(work);
		}
	});
}
