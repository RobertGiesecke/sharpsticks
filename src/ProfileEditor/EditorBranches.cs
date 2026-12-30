using System.Collections.Immutable;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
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

	/// <summary>
	/// The app was asked for a new branch and has not answered yet, or never did. It may have made the branch all the same, so
	/// the same one is asked for with the same key.
	/// </summary>
	/// <param name="Source">The branch it comes from.</param>
	/// <param name="Start">Null if it starts from a version.</param>
	/// <param name="Document">With its edits.</param>
	private sealed record AskedBranch(string Source, string Name, string? Version, ProfileDocument? Start, ProfileDocument? Document)
	{
		private readonly string _Key = Guid.NewGuid().ToString("n")[..12];

		public void Write(Utf8JsonWriter json)
		{
			json.WriteString("key", _Key);
			json.WriteString("name", Name);
			if (Version is not null)
			{
				json.WriteString("version", Version);
				return;
			}

			json.WritePropertyName("start");
			json.WriteRawValue(SharedDevices.Text(Start!));
			json.WritePropertyName("document");
			json.WriteRawValue(SharedDevices.Text(Document!));
		}
	}

	private AskedBranch? _AskedBranch;

	/// <summary>Those that this page asks for itself, by the branch they come from.</summary>
	private readonly Dictionary<string, AskedBranch> _AskedOff = new(ProfileIds.Comparer);

	/// <summary>
	/// A new branch starts from what is shown now, and this window shows it from then on. The one it comes from keeps its
	/// changes, the ones that aren't applied too.
	/// </summary>
	/// <param name="name">What it is called.</param>
	/// <param name="from">Another state than now that it starts as.</param>
	private Task StartBranchAsync(string name, BranchStart? from) => Try(async () =>
	{
		await SaveDraftAsync();
		var source = _Work!;
		var start = from?.Version is null ? from?.Document ?? source.Document : null;
		if (_AskedBranch is not { } asked || asked.Source != source.Key || asked.Name != name || asked.Version != from?.Version || !ReferenceEquals(asked.Start, start))
		{
			_AskedBranch = asked = new(source.Key, name, from?.Version, start, start);
		}

		var reply = await _Host!.AskAsync("branch.create", json =>
		{
			WriteBranch(json, source);
			asked.Write(json);
		});
		_AskedBranch = null;
		_VersionStamp++;
		TakeProfiles(reply);
		await OpenBranchAsync(reply.GetProperty("branch").GetString()!);
	});

	private BranchCommands NewBranchCommands() => new()
	{
		Open = EventCallback.Factory.Create<string>(this, OpenBranchAsync),
		Ask = EventCallback.Factory.Create<BranchStart?>(this, from => _Branches?.AskNew(from)),
		Start = EventCallback.Factory.Create<(string Name, BranchStart? From)>(this, start => StartBranchAsync(start.Name, start.From)),
		Rename = EventCallback.Factory.Create<(string Branch, string Name)>(this, renamed => RenameBranchAsync(renamed.Branch, renamed.Name)),
		Remove = EventCallback.Factory.Create<string>(this, RemoveBranchAsync),
		Merge = EventCallback.Factory.Create<string>(this, ShowMerge),
		MergeInto = EventCallback.Factory.Create<string>(this, MergeIntoAsync),
		Taken = EventCallback.Factory.Create<(string Branch, BranchState State)>(this, StartMerge),
		KeepRest = EventCallback.Factory.Create<(string Branch, BranchState State)>(this, KeepRestAsync),
		AskForProfile = EventCallback.Factory.Create<BranchStart>(this, AskForProfile),
		ExportProfile = EventCallback.Factory.Create<ProfileDocument>(this, ExportProfileAsync),
		Export = EventCallback.Factory.Create<ProfileDocument>(this, ExportScriptAsync),
	};

	/// <summary>What the other branch has is beside the list of versions.</summary>
	private void ShowMerge(string branch)
	{
		Show(EditorTab.Profile);
		PaneSelection.Of(_Work!).SelectVersion(VersionsView.KeyOf(branch));
		_FocusNext = FocusList;
	}

	private async Task MergeIntoAsync(string branch)
	{
		var from = _Work!.Branch;
		await OpenBranchAsync(branch);

		// Otherwise the page says why it couldn't be opened.
		if (_Work!.Branch == branch)
		{
			ShowMerge(from);
		}
	}

	private void AskForProfile(BranchStart from) => _Asker.Open(new()
	{
		Title = "Name of the new profile",
		Note = $"It starts as “{from.Label}”. This profile stays as it is.",
		IsText = true,
		Start = $"{_Work!.Document.Name} copy",
		Create = typed => typed.Length == 0 ? [] :
		[
			new()
			{
				Text = $"Create “{typed}”", IsNew = true,
				Choose = () =>
				{
					_ = CreateProfileAsync(typed, from);
					return null;
				},
			},
		],
	});

	private async Task CreateProfileAsync(string name, BranchStart from)
	{
		await Try(async () =>
		{
			var reply = await _Host!.AskAsync("profile.create", json =>
			{
				json.WriteString("name", name);
				json.WriteString("copyOf", _Work!.ProfileId);
				json.WritePropertyName("document");
				json.WriteRawValue(SharedDevices.Text(from.Document));
			});
			await OpenProfileAsync(new() { Id = reply.GetProperty("profile").GetString()! });
		});
		StateHasChanged();
	}

	/// <summary>The branch that this window shows was removed.</summary>
	private async Task LeaveBranchAsync(Workspace work)
	{
		_DraftWait?.Cancel();
		_Synced.Remove(work.Key);
		await Try(() => LoadAsync(work.ProfileId, OpenProfile!.Open));
		CommandFailure ??= "The branch was removed in another window.";
		StateHasChanged();
	}

	private Task RenameBranchAsync(string branch, string name) => Try(async () => TakeProfiles(await _Host!.AskAsync("branch.rename", json =>
	{
		json.WriteString("profile", _Work!.ProfileId);
		json.WriteString("branch", branch);
		json.WriteString("name", name);
	})));

	private Task RemoveBranchAsync(string branch) => Try(async () =>
	{
		var profile = _Work!.ProfileId;
		if (_Work.Branch == branch)
		{
			await LoadAsync(profile, OpenProfile!.Open);
		}

		TakeProfiles(await _Host!.AskAsync("branch.delete", json =>
		{
			json.WriteString("profile", profile);
			json.WriteString("branch", branch);
		}));
		_VersionStamp++;
		_FocusNext = FocusList;
	});

	/// <summary>A merge that the app doesn't know of yet, see <see cref="NoteMergeAsync"/>.</summary>
	private sealed record OpenMerge
	{
		public required Workspace Work { get; init; }
		public required string Branch { get; init; }
		public required BranchState State { get; init; }

		/// <summary>The state in which everything of the other branch was here. Null while something is left.</summary>
		public ProfileDocument? Done { get; init; }

		/// <summary>What was shown last.</summary>
		public required ProfileDocument Last { get; init; }

		/// <summary>It was edited further, so it isn't undone anymore.</summary>
		public bool IsDue { get; init; }
	}

	private OpenMerge? _Merge;

	private void StartMerge((string Branch, BranchState State) taken)
	{
		var now = _Work!.Document;
		_Merge = new() { Work = _Work, Branch = taken.Branch, State = taken.State, Last = now, Done = BranchMerge.IsDone(now, taken.State, _Work.Kinds) ? now : null };
	}

	/// <summary>
	/// Until the next edit, undo takes the merge back, and then the changes are to be offered again. So the app is told of it
	/// with that edit, with Apply, or when this window shows something else.
	/// </summary>
	private void FollowMerge(Workspace work)
	{
		if (_Merge is { IsDue: false } merge && merge.Work == work && !ReferenceEquals(merge.Last, work.Document))
		{
			_Merge = merge with { Last = work.Document, IsDue = merge.Done is not null && ReferenceEquals(merge.Last, merge.Done) && !work.CanRedo };
		}
	}

	/// <summary>
	/// Tells the app that everything of the other branch was dealt with. The next comparison starts there, so that a merged
	/// item that is changed here later doesn't come up again.
	/// </summary>
	private async Task NoteMergeAsync()
	{
		if (_Merge is not { } merge || !merge.IsDue && !ReferenceEquals(merge.Work.Document, merge.Done))
		{
			return;
		}

		_Merge = null;
		try
		{
			await TellMergedAsync(merge.Work, merge.Branch, merge.State);
			StateHasChanged();
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// One of the branches was changed or removed in another window meanwhile. The next comparison starts where this one did.
		}
	}

	private async Task TellMergedAsync(Workspace work, string branch, BranchState state)
	{
		await _Host!.AskAsync("branch.merged", json =>
		{
			WriteBranch(json, work);
			json.WriteString("from", branch);
			json.WriteNumber("serial", state.Serial);
		});
		_VersionStamp++;
	}

	private Task KeepRestAsync((string Branch, BranchState State) merged) => Try(async () =>
	{
		// What was taken over before belongs to the merge.
		await SaveDraftAsync();
		_Merge = null;
		await TellMergedAsync(_Work!, merged.Branch, merged.State);
		_FocusNext = FocusList;
	});

	/// <summary>Asks for a name and keeps the branch as it is now, from any tab.</summary>
	private void AskForVersion()
	{
		_Cards.Close();
		var view = VersionsView.Of(_Work!);
		_Asker.Open(new()
		{
			Title = "Name of this version",
			IsText = true,
			Start = $"Version {view.All.Count(static version => version.Name is not null) + 1}",
			Create = typed => typed.Length == 0 ? [] :
			[
				new()
				{
					Text = $"Save “{typed}”", IsNew = true,
					Choose = () =>
					{
						_ = SaveVersionAsync(typed);
						return null;
					},
				},
			],
		});
	}

	private async Task SaveVersionAsync(string name)
	{
		// It is kept as the app has it.
		await SaveDraftAsync();
		await VersionsView.Of(_Work!).KeepAsync(_Host!, name);
		Show(EditorTab.Profile);
		_FocusNext = FocusList;
		StateHasChanged();
	}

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
			var next = SharedDevices.Current.Settle(_Work!.Document, ProfileDiff.Apply(_Work.Document, changes));
			var text = RouteReading.DescribeDevices(_Work.Document, next, out var asks);
			_Work.Edit(_ => next, null, (_, _) => text, asks, canUndo: true);
		}
		catch (ProfileException exception)
		{
			CommandFailure = exception.Reason;
		}
	}

	/// <summary>
	/// The edits made here contradict those of another window, which has saved first. They go to a new branch that
	/// starts where both were the same. The shared branch stays as the other window has made it.
	/// </summary>
	private async Task BranchOffAsync(Workspace work, ProfileDocument start, BranchConflict conflict)
	{
		_IsBranching = true;
		var hasChanged = false;
		try
		{
			// What was edited since the first try is saved afterwards, as always.
			var source = work.Key;
			if (!_AskedOff.TryGetValue(source, out var asked) || !ReferenceEquals(asked.Start, start))
			{
				_AskedOff[source] = asked = new(source, $"From another window, {DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture)}", null, start, work.Document);
			}

			var reply = await _Host!.AskAsync("branch.create", json =>
			{
				WriteBranch(json, work);
				asked.Write(json);
			});
			_AskedOff.Remove(source);
			hasChanged = reply.GetProperty("existed").GetBoolean();
			Move(work, () => work.BranchOff(reply.GetProperty("branch").GetString()!, start, conflict));

			// One that was there already may have been edited in another window since, so it is asked for below.
			_Synced[work.Key] = new(asked.Document!, hasChanged ? 0 : reply.GetProperty("serial").GetInt64());
			TakeProfiles(reply);
		}
		catch (Exception exception) when (IsWithoutAnswer(exception))
		{
			NoteNotSaved(work);
		}
		catch (HostException exception)
		{
			NoteNotSaved(work, $"Your changes can’t be saved as a new branch: {exception.Message}");
		}
		finally
		{
			_IsBranching = false;
		}

		if (hasChanged)
		{
			await RefetchAsync(work);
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
		_Unanswered.Remove(work.Key);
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
				await Task.Delay(_Turn, Clock);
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
			CommandFailure = exception.Message;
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

		next = ZoneLinks.Follow(work.Document, next, work.Kinds);
		var left = work.Branch;
		Move(work, () => work.GoBackTo(conflict.Shared, stored, next));
		_Synced[work.Key] = new(SharedDevices.IsSame(work.Document, theirs) ? work.Document : theirs, state.Serial);
		TakeProfiles(await _Host!.AskAsync("branch.delete", json =>
		{
			json.WriteString("profile", work.ProfileId);
			json.WriteString("branch", left);
		}));
		await SayOpenAsync();
	}
}
