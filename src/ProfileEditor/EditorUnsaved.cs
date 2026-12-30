using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// Whether the app has what is edited here, looked at from outside: whatever the reason is that it doesn't, the header says so
// after a while, the page tries again, and the browser asks before the page is closed. EditorDrafts.cs does the saving.
public partial class Editor
{
	/// <summary>An edit that the app has not confirmed after this time is "Not saved".</summary>
	private static readonly TimeSpan _SavedWithin = TimeSpan.FromSeconds(5);

	/// <summary>
	/// The app answers all of this page's requests one after the other, most of them at once. After this time an answer
	/// counts as lost, or a single one that never comes would hold up everything that is saved after it.
	/// </summary>
	private static readonly TimeSpan _AnswersWithin = TimeSpan.FromSeconds(10);

	private static readonly TimeSpan _LongestGap = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan _WatchTurn = TimeSpan.FromMilliseconds(250);

	private const string NotSavedNotice = "notSaved";
	private const string NotConfirmed = "SharpSticks has not confirmed the last changes.";
	private const string SavedWithApply = "Your changes are saved when Apply is done.";

	/// <summary>What a workspace has that the app has not confirmed.</summary>
	private sealed class SaveWait
	{
		/// <summary>How old the oldest of these edits is, without the time in which nothing can be saved, such as during a drag.</summary>
		public TimeSpan Age { get; set; }

		/// <summary>The same for those made after what is being saved now. They are the oldest once that is confirmed.</summary>
		public TimeSpan AgeOfNewer { get; set; }

		/// <summary>Why the app doesn't take them. Null if it has not said that.</summary>
		public string? Reason { get; set; }

		/// <summary>The last attempt has failed.</summary>
		public bool HasFailed { get; set; }

		/// <summary>How many attempts have failed, and how long it is until the next one.</summary>
		public int Tries { get; set; }
		public TimeSpan UntilNext { get; set; }

		public ProfileDocument? Seen { get; set; }

		public bool IsShown => Reason is not null || Age >= _SavedWithin;
	}

	// By the key of the workspace.
	private readonly Dictionary<string, SaveWait> _SaveWaits = new(ProfileIds.Comparer);
	private bool _IsWatchingSaves;
	private bool _IsGone;

	/// <summary>The browser asks before the page is closed.</summary>
	private bool _AsksBeforeLeaving;

	/// <summary>Why the last changes aren't saved. Null if they are, or while the header says already that the connection is lost.</summary>
	private string? NotSaved { get; set; }

	private string? WhyNotSaved()
	{
		if (IsLost)
		{
			return null;
		}

		foreach (var work in Workspaces)
		{
			if (_SaveWaits.TryGetValue(work.Key, out var wait) && wait.IsShown)
			{
				return work != _Work ? $"“{ProfilePicker.NameOf(work)}”: {wait.Reason ?? NotConfirmed}"
					: wait.Reason ?? (_Applying ? SavedWithApply : NotConfirmed);
			}
		}

		return null;
	}

	/// <summary>Asks the app something that saving waits for.</summary>
	/// <exception cref="HostException">Also if there is no answer in time. One that comes later counts for nothing.</exception>
	private async Task<JsonElement> AskInTimeAsync(string type, Action<Utf8JsonWriter>? write = null)
	{
		try
		{
			return await _Host!.AskAsync(type, write).WaitAsync(_AnswersWithin, Clock);
		}
		catch (TimeoutException)
		{
			throw new HostException(HostConnection.ClosedCode, "SharpSticks doesn’t answer.");
		}
	}

	private static bool IsWithoutAnswer(Exception exception) =>
		exception is HostException { Code: HostConnection.ClosedCode } or WebSocketException or OperationCanceledException or ObjectDisposedException;

	/// <summary>The app has everything that was sent. What was edited since may be left.</summary>
	private void NoteSaved(Workspace work)
	{
		if (_SaveWaits.TryGetValue(work.Key, out var wait))
		{
			(wait.Age, wait.AgeOfNewer, wait.Reason, wait.HasFailed, wait.Tries, wait.UntilNext) = (wait.AgeOfNewer, TimeSpan.Zero, null, false, 0, TimeSpan.Zero);
			ShowNotSaved();
		}
	}

	/// <summary>It is tried again later, with growing gaps: many reasons don't go away by waiting.</summary>
	/// <param name="reason">What the app says. Null if it hasn't said anything, which is shown only if it lasts.</param>
	private void NoteNotSaved(Workspace work, string? reason = null)
	{
		if (!_SaveWaits.TryGetValue(work.Key, out var wait))
		{
			_SaveWaits[work.Key] = wait = new();
		}

		wait.Reason = reason ?? wait.Reason;
		if (!wait.HasFailed || wait.UntilNext <= TimeSpan.Zero)
		{
			wait.HasFailed = true;
			wait.UntilNext = TimeSpan.FromSeconds(Math.Min(2 << Math.Min(wait.Tries++, 8), _LongestGap.TotalSeconds));
		}

		ShowNotSaved();
		WatchSaves();
	}

	private void WatchSaves()
	{
		if (!_IsWatchingSaves)
		{
			_IsWatchingSaves = true;
			_ = WatchAsync();
		}

		async Task WatchAsync()
		{
			try
			{
				var last = Clock.GetTimestamp();
				do
				{
					await Task.Delay(_WatchTurn, Clock);
					var now = Clock.GetTimestamp();

					// While the computer sleeps, nothing can be saved.
					var passed = Clock.GetElapsedTime(last, now);
					Watch(passed < TimeSpan.FromSeconds(1) ? passed : TimeSpan.FromSeconds(1));
					last = now;
				} while (_SaveWaits.Count > 0 && !_IsGone);
			}
			finally
			{
				_IsWatchingSaves = false;
			}
		}
	}

	private void Watch(TimeSpan passed)
	{
		var works = Workspaces.ToList();
		foreach (var key in _SaveWaits.Keys.Where(key => !works.Exists(work => ProfileIds.Comparer.Equals(work.Key, key))).ToList())
		{
			_SaveWaits.Remove(key);
		}

		foreach (var work in works)
		{
			if (!HasUnsavedDraft(work) && _Underway?.Work != work)
			{
				_SaveWaits.Remove(work.Key);
				continue;
			}

			if (!_SaveWaits.TryGetValue(work.Key, out var wait))
			{
				_SaveWaits[work.Key] = wait = new() { Seen = work.Document };
			}

			// Neither half a number nor each step of a drag is meant to be saved.
			var isHalf = work == _Work && (_TypedNumber.IsHalf || _IsPressed && !ReferenceEquals(wait.Seen, work.Document));
			wait.Seen = work.Document;
			if (IsLost || isHalf)
			{
				continue;
			}

			wait.Age += passed;
			wait.AgeOfNewer = _Underway is { } underway && underway.Work == work && !ReferenceEquals(underway.Document, work.Document) ? wait.AgeOfNewer + passed : TimeSpan.Zero;
			wait.UntilNext -= passed;
			if ((wait.HasFailed || wait.IsShown) && wait.UntilNext <= TimeSpan.Zero && !IsBusy && !_IsCatchingUp && _OldDraft is null)
			{
				_ = SaveDraftAsync(work);
			}
		}

		ShowNotSaved();
	}

	/// <summary>Says it in the header, and in the notice if that is open.</summary>
	private void ShowNotSaved()
	{
		// While the connection is lost, the page has the only copy of every edit.
		var asks = _SaveWaits.Values.Any(static wait => wait.IsShown) || IsLost && _SaveWaits.Count > 0;
		if (asks != _AsksBeforeLeaving)
		{
			_AsksBeforeLeaving = asks;
			((IJSInProcessRuntime)Js).InvokeVoid("sharpsticksAsksBeforeLeaving", asks);
		}

		var why = WhyNotSaved();
		if (why == NotSaved)
		{
			return;
		}

		NotSaved = why;
		if (_Notices.Items.Any(static notice => notice.About == NotSavedNotice))
		{
			SayWhyNotSaved();
		}

		StateHasChanged();
	}

	/// <summary>The reason, where all notices are. A second click on "Not saved" takes it away.</summary>
	private void ToggleWhyNotSaved()
	{
		if (_Notices.Items.Any(static notice => notice.About == NotSavedNotice))
		{
			_Notices.Dismiss(NotSavedNotice);
		}
		else
		{
			SayWhyNotSaved();
		}
	}

	private void SayWhyNotSaved()
	{
		if (NotSaved is not { } why)
		{
			_Notices.Dismiss(NotSavedNotice);
		}
		else if (why == SavedWithApply)
		{
			_Notices.Show(NoticeKind.Bad, why, NotSavedNotice);
		}
		else
		{
			_Notices.Show(NoticeKind.Bad, why, NotSavedNotice, new NoticeAction("Try again now", "Save the changes now. SharpSticks also tries again by itself.", SaveAllNowAsync) { Name = "Save the changes now" });
		}
	}

	private async Task SaveAllNowAsync()
	{
		if (IsBusy)
		{
			// It is being tried.
			return;
		}

		foreach (var work in Workspaces.ToList())
		{
			if (_SaveWaits.TryGetValue(work.Key, out var wait))
			{
				(wait.Tries, wait.UntilNext) = (0, TimeSpan.Zero);
				await SaveDraftAsync(work);
			}
		}
	}

	// ---- Without an answer -----------------------------------------------------------------------

	/// <summary>
	/// What the app was sent without an answer, by the key of the workspace. Nobody knows whether it was saved, until the app is
	/// asked for its state. If it was, that is not something that another window has done.
	/// </summary>
	private readonly Dictionary<string, ProfileDocument> _Unanswered = new(ProfileIds.Comparer);

	/// <summary>Finds out what has become of a save without an answer, before anything else is sent.</summary>
	/// <returns>False if the app has a newer state, which has to be taken over first.</returns>
	private async Task<bool> SettleUnansweredAsync(Workspace work)
	{
		if (!_Unanswered.ContainsKey(work.Key))
		{
			return true;
		}

		var change = ForeignChange.Read(await AskInTimeAsync("profile.get", json => WriteBranch(json, work)));
		NoteOwn(change);
		if (!_Synced.TryGetValue(work.Key, out var synced) || change.Serial <= synced.Serial || TakeOwn(change))
		{
			return true;
		}

		Receive(change);
		return false;
	}

	/// <summary>
	/// The app has told its state. What it has of a save without an answer is known to both sides from now on. Anything else
	/// in that state comes from another window.
	/// </summary>
	private void NoteOwn(ForeignChange change)
	{
		if (!_Synced.TryGetValue(change.Key, out var synced) || change.Serial < synced.Serial
		    || (change.Key == KeyOf(_Work) ? _Work : _Unapplied.GetValueOrDefault(change.Key)) is not { } work || !_Unanswered.Remove(change.Key, out var sent)
		    || change.Serial == synced.Serial)
		{
			return;
		}

		var theirs = change.Draft ?? change.Stored?.Document ?? work.Applied;
		_Synced[change.Key] = synced with
		{
			Document = SharedDevices.Text(theirs) == SharedDevices.Text(sent) ? sent
				: ProfileDiff.Apply(synced.Document, ProfileDiff.Compare(synced.Document, sent).Where(own => ProfileMerge.IsIn(theirs, own))),
		};
	}
}
