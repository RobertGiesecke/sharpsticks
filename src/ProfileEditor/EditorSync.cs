using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A newer state of a branch, made by another window or program.</summary>
internal sealed record ForeignChange
{
	public required string ProfileId { get; init; }
	public required string Branch { get; init; }
	public required long Serial { get; init; }

	/// <summary>What is applied now. Null if only the draft has changed.</summary>
	public (int Revision, ProfileDocument Document)? Stored { get; init; }

	/// <summary>The changes that aren't applied. Null if there are none anymore.</summary>
	public ProfileDocument? Draft { get; init; }

	/// <summary>The draft was made on another state than the stored one.</summary>
	public bool IsOldDraft { get; init; }

	/// <summary>The profile runs with older devices than its shared device file has now. Only in the reply to profile.get.</summary>
	public bool HasDevicesPending { get; init; }

	public DateTime SavedAt { get; init; }
	public string? Cause { get; init; }

	/// <summary>Null if only this profile was changed.</summary>
	public JoinStep? Join { get; init; }

	public string Key => Editor.KeyOf(ProfileId, Branch);

	/// <param name="message">The event profile.changed or draft.changed, or the reply to profile.get.</param>
	/// <exception cref="ProfileException">It has something that this page doesn't understand.</exception>
	public static ForeignChange Read(JsonElement message)
	{
		var isDraft = message.GetProperty("type").GetString() == "draft.changed";
		var document = message.GetProperty("document");
		var result = new ForeignChange
		{
			ProfileId = message.GetProperty("profile").GetString()!,
			Branch = message.GetProperty("branch").GetString()!,
			Serial = message.GetProperty("serial").GetInt64(),
			Cause = message.TryGetProperty("cause", out var cause) ? cause.GetString() : null,
			Join = message.TryGetProperty("join", out var join) ? new(join.GetInt32(), false) : message.TryGetProperty("unjoin", out var unjoin) ? new(unjoin.GetInt32(), true) : null,
			Stored = isDraft ? null : (message.GetProperty("revision").GetInt32(), SharedDevices.Parse(document.GetRawText())),
			HasDevicesPending = message.TryGetProperty("devicesPending", out var pending) && pending.GetBoolean(),
		};
		if (isDraft)
		{
			return document.ValueKind == JsonValueKind.Null ? result : result.With(message);
		}

		return message.TryGetProperty("draft", out var draft) ? result.With(draft) : result;
	}

	private ForeignChange With(JsonElement draft) => this with
	{
		Draft = SharedDevices.Parse(draft.GetProperty("document").GetRawText()),
		IsOldDraft = draft.GetProperty("baseRevision").ValueKind == JsonValueKind.Null,
		SavedAt = draft.GetProperty("savedAt").GetDateTime(),
	};
}

// Other windows on the same app (library design, "Keeping several editors in step"). Two windows on one branch are
// two views of one draft: each saves its edits and takes over those of the other. If both have changed the same
// value, the one that saves second goes on with a branch of its own (EditorBranches.cs).
public partial class Editor
{
	private const string StaleCode = "draft.stale";
	private const string UnknownCode = "profile.unknown";
	private const string UnknownBranchCode = "branch.unknown";
	private const string Elsewhere = "Changed in another window";

	private readonly Queue<ForeignChange> _Foreign = [];
	private bool _IsFollowing;
	private bool _IsLoading;

	/// <summary>How many other windows show the open branch.</summary>
	private int _Others;

	// Nothing may change under the pointer or the text cursor.
	private bool _IsPressed;
	private bool _IsTyping;

	/// <summary>The value that is being edited here while another window has changed it.</summary>
	/// <param name="ElementId">Null if it isn't known which field it is.</param>
	private sealed record ContestedValue(string? ElementId, string Label);

	private ContestedValue? _Contested;

	private EventCallback<MouseEventArgs> RootUp => new(Quiet.Instance, (Action<MouseEventArgs>)(_ => { _IsPressed = false; }));

	// The button can be let go outside of the window, which nobody tells.
	private EventCallback<MouseEventArgs> RootEnter => new(Quiet.Instance, (Action<MouseEventArgs>)(args => { _IsPressed &= args.Buttons != 0; }));
	private EventCallback<ChangeEventArgs> RootInput => new(Quiet.Instance, (Action<ChangeEventArgs>)(_ =>
	{
		_IsTyping = true;
		FieldText.Hear(_Work, isDone: false);
		_Cards.Type();
	}));
	private EventCallback<ChangeEventArgs> RootChange => new(Quiet.Instance, (Action<ChangeEventArgs>)(_ =>
	{
		_IsTyping = false;
		FieldText.Hear(_Work, isDone: true);
	}));
	private EventCallback<FocusEventArgs> RootFocusOut => new(Quiet.Instance, (Action<FocusEventArgs>)(_ =>
	{
		_IsTyping = false;
		FieldText.Forget();
		_Tips?.Leave();
	}));

	private UnsavedText FieldText => field ??= new(Js);

	private TipBox? _Tips;
	private EventCallback<FocusEventArgs> RootFocusIn => new(Quiet.Instance, (Action<FocusEventArgs>)(_ =>
	{
		FieldText.Forget();
		FieldText.Look(_Work);
		_Tips?.Focus();
	}));
	private EventCallback<MouseEventArgs> RootOver => new(Quiet.Instance, (Action<MouseEventArgs>)(args => _Tips?.Point(args)));

	// A field that was taken away while typing doesn't say that it has lost the focus.
	private bool IsHolding => _IsPressed || _IsTyping && IsFocused("input, textarea, select");

	/// <summary>Something waits for the app, and would be confused by another state of the profile.</summary>
	private bool IsBusy => _IsLoading || _IsSaving || _Applying || _IsBranching;

	private void ListenToOthers(HostConnection host)
	{
		host.On("profiles.changed", OnProfilesChanged);
		host.On("profile.changed", OnForeignChange);
		host.On("draft.changed", OnForeignChange);
		host.On("profile.editors", message =>
		{
			if (KeyOf(message.GetProperty("profile").GetString()!, message.GetProperty("branch").GetString()!) == KeyOf(_Work))
			{
				_Others = message.GetProperty("others").GetInt32();
				StateHasChanged();
			}
		});
		host.On("versions.changed", message =>
		{
			if (ProfileIds.Comparer.Equals(message.GetProperty("profile").GetString(), _Work?.ProfileId))
			{
				_VersionStamp++;
				StateHasChanged();
			}
		});
		host.On("events.dropped", _ => InvokeAsync(CatchUpAsync));
	}

	private void OnForeignChange(JsonElement message)
	{
		try
		{
			TakeStartFromFile(message);
			Receive(ForeignChange.Read(message));
		}
		catch (ProfileException exception)
		{
			CommandFailure = exception.Reason;
			StateHasChanged();
		}
	}

	private void Receive(ForeignChange change)
	{
		_Foreign.Enqueue(change);
		_ = FollowAsync();
	}

	/// <summary>Takes over what other windows have done, as soon as nothing here is in the middle of something.</summary>
	private async Task FollowAsync()
	{
		if (_IsFollowing)
		{
			return;
		}

		_IsFollowing = true;
		try
		{
			while (_Foreign.TryPeek(out var change))
			{
				if (!IsBusy)
				{
					NoteOwn(change);
					if (TakeOwn(change))
					{
						_Foreign.Dequeue();
						continue;
					}
				}

				if (IsBusy || change.Key == KeyOf(_Work) && IsHolding && !FitsWhileTyping(change))
				{
					ShowContested(IsBusy ? null : _Foreign.Last(later => later.Key == change.Key));
					await Task.Delay(_Turn, Clock);
					continue;
				}

				_Foreign.Dequeue();

				// Of several drafts that have waited, only the last one counts, so that they are one step for undo.
				if (change.Stored is not null || change.Join is not null || !_Foreign.Any(later => later.Key == change.Key))
				{
					await FollowAsync(change);
				}
			}
		}
		catch (ProfileException exception)
		{
			// The two states don't fit together. The next save finds that out again, and keeps the edits made here until then.
			CommandFailure = exception.Reason;
			StateHasChanged();
		}
		finally
		{
			_IsFollowing = false;
			ShowContested(null);
		}
	}

	/// <summary>
	/// The app has stored what this window sent, a moment later because it had to ask the user's own code first. Nothing
	/// in the page changes, so this doesn't wait until a field is left: the next save would wait with it.
	/// </summary>
	private bool TakeOwn(ForeignChange change)
	{
		if (change.IsOldDraft || change.Cause is not (null or EditorSession.SavedCause) || _OldDraft is not null
		    || !_Synced.TryGetValue(change.Key, out var synced) || change.Serial <= synced.Serial
		    || (change.Key == KeyOf(_Work) ? _Work : _Unapplied.GetValueOrDefault(change.Key)) is not { } work
		    || (change.Draft ?? change.Stored?.Document) is not { } theirs || ProfileJson.Write(theirs) != ProfileJson.Write(synced.Document))
		{
			return false;
		}

		if (change.Stored is { } stored)
		{
			// Without a draft, the same object: that is what "nothing to apply" means.
			work.MarkSaved(stored.Revision, change.Draft is null ? synced.Document : stored.Document);
		}

		_Synced[change.Key] = synced with { Serial = change.Serial };
		if (work == _Work)
		{
			SaveDraftSoon();
			StateHasChanged();
		}
		else if (HasUnsavedDraft(work))
		{
			_ = SaveDraftAsync(work);
		}

		return true;
	}

	/// <summary>The edits made here can't be saved before this is taken over, and it isn't about the value that is being typed.</summary>
	private bool FitsWhileTyping(ForeignChange change)
	{
		if (_IsPressed || _Contested is not null || _TypedNumber.IsHalf || _OldDraft is not null || change.IsOldDraft || change.Cause == "file"
		    || _Work is not { } work || !HasUnsavedDraft(work) || !_Synced.TryGetValue(change.Key, out var synced))
		{
			return false;
		}

		// Whether the value is being typed is only known once this was asked.
		ShowContested(_Foreign.Last(later => later.Key == change.Key));
		var theirs = change.Draft ?? change.Stored?.Document ?? work.Applied;
		return _Contested is null && !ProfileMerge.Compare(synced.Document, theirs, work.Document).Any(static other => other.IsConflict);
	}

	private async Task FollowAsync(ForeignChange change)
	{
		if (!_Synced.TryGetValue(change.Key, out var synced) || change.Serial <= synced.Serial)
		{
			return;
		}

		var isOpen = change.Key == KeyOf(_Work);
		if ((isOpen ? _Work : _Unapplied.GetValueOrDefault(change.Key)) is not { } work)
		{
			// Not open anymore. It is asked for when it is opened again.
			_Synced.Remove(change.Key);
			return;
		}

		var isAsking = isOpen && _OldDraft is not null;
		if (change.IsOldDraft || change.Cause == "file" && (work.Pending > 0 || isAsking))
		{
			if (!isOpen)
			{
				// Opening it asks, with the draft that the app has.
				_Unapplied.Remove(change.Key);
				_Synced.Remove(change.Key);
				return;
			}

			// What a window shows is newer than what the app has of it.
			_OldDraft ??= new()
			{
				Document = work.Pending > 0 ? work.Document : change.Draft!,
				SavedAt = change.Draft is null ? DateTime.UtcNow : change.SavedAt,
				IsLive = true,
			};
			var stored = change.Stored!.Value;
			work.Adopt(stored.Document, stored);
			_Synced[change.Key] = new(work.Document, change.Serial);
			(_Search, _ShowHistory, _ModesAt, _FocusNext) = (null, false, null, FocusList);
			StateHasChanged();
			return;
		}

		if (isAsking)
		{
			// Answered in another window.
			_OldDraft = null;
			_FocusNext = FocusList;
		}

		var theirs = change.Draft ?? change.Stored?.Document ?? work.Applied;
		var notice = change.Cause switch
		{
			// The game has it now, which nothing else here shows.
			"applied" when _Profiles?.Any(profile => profile.IsRunning && ProfileIds.Comparer.Equals(profile.Id, change.ProfileId)) == true => "Applied in another window",
			"branch" => $"{Elsewhere}: another branch runs now",
			"file" => "The file was changed outside of SharpSticks",
			EditorSession.VersionCause => $"{Elsewhere}: back to an older version",
			_ => theirs.Name == synced.Document.Name ? null : $"{Elsewhere}: renamed",
		};
		await CombineAsync(work, theirs, change.Stored, change.Serial, notice, change.Join);
	}

	/// <summary>
	/// Takes over a state of the app. Edits made here that the app doesn't have yet stay on top of it, unless
	/// they are of the same values.
	/// </summary>
	/// <param name="theirs">What the app has now, with its draft.</param>
	private async Task CombineAsync(Workspace work, ProfileDocument theirs, (int Revision, ProfileDocument Document)? stored, long serial, string? notice, JoinStep? join)
	{
		var next = theirs;
		if (HasUnsavedDraft(work))
		{
			var baseline = _Synced[work.Key].Document;
			var changes = ProfileMerge.Compare(baseline, theirs, work.Document);
			if (changes.Any(static change => change.IsConflict))
			{
				await BranchOffAsync(work, baseline, new() { Shared = work.Branch, Theirs = theirs, Changes = changes });
				return;
			}

			next = EditorMemory.Keep(ZoneLinks.Follow(work.Document, ProfileMerge.Combine(work.Document, changes), work.Kinds), theirs);
		}

		work.Adopt(next, stored, notice, join);
		_Synced[work.Key] = new(SharedDevices.IsSame(work.Document, theirs) ? work.Document : theirs, serial);
		if (work == _Work)
		{
			SaveDraftSoon();
			FollowPackages(work);
		}
		else
		{
			_ = SaveDraftAsync(work);
			if (!IsWorthKeeping(work))
			{
				_Unapplied.Remove(work.Key);
			}
		}
	}

	/// <summary>Other packages can have come from outside, and nobody has been asked yet whether they may run. If edits are still to be saved, that does the same.</summary>
	private void FollowPackages(Workspace work)
	{
		if (!HasUnsavedDraft(work) && work.Code is { } code)
		{
			_ = code.FollowPackagesAsync(work.Document);
		}
	}

	private (long Serial, ProfileDocument Document, string? ElementId)? _ContestedFor;

	/// <summary>Marks what is being edited if a change that has to wait is about the same value.</summary>
	/// <param name="change">Null if none waits.</param>
	private void ShowContested(ForeignChange? change)
	{
		// An answer about an older state can wait too, while the edits made here are saved.
		if (change is null || _Work is not { } work || !_Synced.TryGetValue(change.Key, out var synced) || change.Serial <= synced.Serial)
		{
			_ContestedFor = null;
			if (_Contested is not null)
			{
				SetContested(null);
			}

			return;
		}

		using var element = Focused();
		var id = _IsTyping ? element?.GetValue<string?>("id") : null;

		// Asked again and again while it waits.
		if (_ContestedFor is { } known && known.Serial == change.Serial && ReferenceEquals(known.Document, work.Document) && known.ElementId == id)
		{
			return;
		}

		_ContestedFor = (change.Serial, work.Document, id);
		var theirs = change.Draft ?? change.Stored?.Document ?? work.Applied;
		var typed = EditedValue.PathOf(work, id, PaneSelection.Of(work).ShowsPrecision, ShownModifier(work));
		var next = typed.IsEmpty ? null
			: ProfileDiff.Compare(synced.Document, theirs).FirstOrDefault(other => other.IsAt(typed.AsSpan()) || typed.AsSpan().StartsWith(other.Path.AsSpan()));

		// Fields that change the profile with every letter, and drags, already show in the comparison.
		next ??= ProfileMerge.Compare(synced.Document, theirs, work.Document).FirstOrDefault(static other => other.IsConflict)?.Theirs;
		var contested = next is null ? null : new ContestedValue(typed.IsEmpty ? null : id, ChangeText.Of(work.Document, theirs, next, work.Kinds).Label);
		if (contested != _Contested)
		{
			SetContested(contested);
		}
	}

	private void SetContested(ContestedValue? contested)
	{
		// The field is deep in one of the panes, which needn't know of other windows for this.
		const string mark = "data-contested";
		if (_Contested?.ElementId is { } old)
		{
			ModeDom.SetAttribute(Js, old, mark, null);
		}

		if (contested?.ElementId is { } id)
		{
			ModeDom.SetAttribute(Js, id, mark, string.Empty);
		}

		_Contested = contested;
		StateHasChanged();
	}

	/// <summary>Asks for the current state of a branch that this page has missed.</summary>
	private async Task RefetchAsync(Workspace work)
	{
		try
		{
			Receive(ForeignChange.Read(await AskInTimeAsync("profile.get", json => WriteBranch(json, work))));
		}
		catch (Exception exception) when (IsWithoutAnswer(exception))
		{
			// The header says it if that leaves something unsaved.
		}
		catch (Exception exception) when (exception is HostException or ProfileException)
		{
			CommandFailure = exception.Message;
			StateHasChanged();
		}
	}

	/// <summary>
	/// The connection was lost, or is there again. The page stays usable in between: edits are kept here, and
	/// saved as soon as the app answers.
	/// </summary>
	private async Task OnLostChangedAsync()
	{
		if (_IsQuitting && _Host!.IsLost)
		{
			await OnEndedAsync();
			return;
		}

		_FocusTold = null;
		ShowNotSaved();
		StateHasChanged();
		if (_Host!.IsLost)
		{
			return;
		}

		await CatchUpAsync();
		if (_Host.IsOtherBuild)
		{
			_ = LoadAgainAsync();
		}

		// The app only tells a page that has asked since it is connected.
		_ = _App.Settings.ReloadProgramsAsync();
		_ = _Pc.LoadAsync();
		if (_Work is not { } work)
		{
			return;
		}

		foreach (var other in _Unapplied.Values.ToList())
		{
			await SaveDraftAsync(other);
		}

		SaveDraftSoon();
		if (work.Code is { } code)
		{
			// What was built or stopped meanwhile. The app has nothing open for this page anymore.
			_ = code.LoadAsync();
		}

		if (_Tab == EditorTab.Devices)
		{
			_ = DevicesView.Of(work).LoadAsync(_Host);
		}
	}

	/// <summary>
	/// The app was replaced by another version. A page from before would show problems that the new one doesn't have, and
	/// miss what is new. What was edited goes to the app first. If it doesn't take it, the page stays.
	/// </summary>
	private async Task LoadAgainAsync()
	{
		while (FieldText.IsThere || _IsPressed)
		{
			await Task.Delay(_Turn, Clock);
		}

		if (await SaveAllAsync())
		{
			await KeepPlaceAsync();
			((IJSInProcessRuntime)Js).InvokeVoid("location.reload");
		}
	}

	/// <summary>The app was started again and doesn't know this page, or it speaks another protocol now.</summary>
	private void OnRefused(HostException exception)
	{
		if (exception.Code == "hello.token")
		{
			OnOldToken();
		}
		else
		{
			_Failure = exception.Message;
		}

		StateHasChanged();
	}

	/// <summary>Nothing is saved until this page knows again what the app has, which may count its states anew by now.</summary>
	private bool _IsCatchingUp;

	/// <summary>The app has left out events because this page was too slow, or because it couldn't be reached.</summary>
	private async Task CatchUpAsync()
	{
		_IsCatchingUp = true;
		try
		{
			TakeProfiles(await AskInTimeAsync("profiles.get"));
			await LoadDeviceFilesAsync();
			_ = FollowDevicesAsync();
			_VersionStamp++;
			await SayOpenAsync();
			Workspace[] known = [.._Unapplied.Values, .._Work is { } open ? [open] : (Workspace[])[]];
			foreach (var work in known.Where(IsListed))
			{
				await RefetchAsync(work);
			}
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The connection is gone, which the page says by itself.
		}
		finally
		{
			_IsCatchingUp = false;
		}
	}

	private void TakeProfiles(JsonElement message)
	{
		_Profiles = ReadProfiles(message);
		foreach (var (key, work) in _Unapplied.ToList())
		{
			if (!IsStillThere(work))
			{
				_Unapplied.Remove(key);
				_Synced.Remove(key);
			}
		}

		if (_Work is { } open && !IsListed(open))
		{
			if (_Profiles.Value.Any(profile => ProfileIds.Comparer.Equals(profile.Id, open.ProfileId)))
			{
				_ = LeaveBranchAsync(open);
			}
			else if (_Held is { } held && held.Work == open && UnreadOf(held) is not null)
			{
				_ = GoUnreadAsync(held);
			}
			else
			{
				Leave(open);
			}
		}

		FollowUnread();
		AskAboutTwins();
		StateHasChanged();
	}

	private const string TwinsNotice = "twins";

	/// <summary>The files that were asked about. The list comes again and again, and a closed question stays closed.</summary>
	private string? _AskedTwins;

	/// <summary>Several files have the id of the open profile. It can't start until one of them has another.</summary>
	private void AskAboutTwins()
	{
		if (OpenProfile is not { Twins.IsEmpty: false } profile)
		{
			_AskedTwins = null;
			_Notices.Dismiss(TwinsNotice);
			return;
		}

		ImmutableArray<string> files = [profile.File, ..profile.Twins];
		var asked = string.Join('/', files);
		if (asked == _AskedTwins)
		{
			return;
		}

		_AskedTwins = asked;
		_Notices.Show(NoticeKind.Ask, $"{string.Join(" and ", files)} have the same id, so none of them can start. Which one gets a new id? The versions kept so far stay with the other.", TwinsNotice,
			[..files.Select(file => new NoticeAction(file, $"Give {file} a new id.", () => Try(async () =>
				TakeProfiles(await _Host!.AskAsync("profile.newId", json => json.WriteString("file", file))))) { Name = $"Give {file} a new id" })]);
	}

	private bool IsListed(Workspace work) =>
		_Profiles!.Value.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, work.ProfileId)) is { } profile
		&& (work.Branch == profile.Open || profile.Branches.Any(branch => branch.Id == work.Branch));

	private void OnProfilesChanged(JsonElement message)
	{
		foreach (var element in message.GetProperty("removed").EnumerateArray())
		{
			// Another profile can have taken the place of one with the same id, which the list alone doesn't show.
			var profileId = element.GetString()!;
			foreach (var key in _Synced.Keys.Where(key => key.StartsWith(profileId + "/", StringComparison.OrdinalIgnoreCase)).ToList())
			{
				_Unapplied.Remove(key);
				_Synced.Remove(key);
			}
		}

		TakeProfiles(message);
	}

	/// <summary>The open profile is gone, so another one has to be chosen.</summary>
	private void Leave(Workspace work)
	{
		_DraftWait?.Cancel();
		StopWatching(work);
		CommandFailure = $"“{ProfilePicker.NameOf(work)}” was removed.";
		(_Work, _OldDraft, _Search, _ShowHistory, _ModesAt, _Others) = (null, null, null, false, null, 0);
		_ = SayOpenAsync();
		_FocusNext = () => _Picker?.ShowProfiles();
	}

	/// <summary>Tells the app which branch this window shows, and learns how many others do.</summary>
	private async Task SayOpenAsync()
	{
		var work = _Work;
		var key = KeyOf(work);
		try
		{
			var reply = await AskInTimeAsync("profile.open", json =>
			{
				if (work is not null)
				{
					WriteBranch(json, work);
				}
			});
			if (key == KeyOf(_Work))
			{
				_Others = reply.GetProperty("others").GetInt32();
				StateHasChanged();
			}
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// Then the header just doesn't say it.
		}
	}
}
