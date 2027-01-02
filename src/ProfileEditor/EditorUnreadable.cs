using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// The files that can't be opened. The list, a link and the last visit all lead to a page that says why, in the place of the
// profile. It is a place like the others, and becomes the profile by itself once the file can be read.
public partial class Editor
{
	private ImmutableArray<UnreadableProfile> _Unreadable = [];

	/// <summary>The one that is shown. There is no open profile then.</summary>
	private UnreadableProfile? _Unread;

	/// <summary>Where its page is among the visited places, and what is shown when it can be read again.</summary>
	private Place _UnreadPlace = null!;

	private static ImmutableArray<UnreadableProfile> ReadUnreadable(JsonElement reply) => reply.TryGetProperty("unreadable", out var list)
		?
		[
			..list.EnumerateArray().Select(static file =>
			{
				var id = file.GetProperty("profile").GetString()!;
				var name = file.GetProperty("file").GetString()!;
				return new UnreadableProfile
				{
					File = name,
					Path = file.GetProperty("path").GetString()!,
					Name = file.GetProperty("name").GetString()!,
					Kind = Enum.TryParse<UnreadableKind>(file.GetProperty("why").GetString(), ignoreCase: true, out var kind) ? kind : UnreadableKind.Damaged,
					ProfileId = id == name ? null : id,
					Reason = file.TryGetProperty("reason", out var reason) ? reason.GetString() : null,
					Detail = file.TryGetProperty("detail", out var detail) ? detail.GetString() : null,
					Version = file.TryGetProperty("version", out var version) ? StoredVersion.Parse(version.GetString()!) : null,
					AsideFolder = file.TryGetProperty("aside", out var aside) ? aside.GetString() : null,
				};
			}),
		]
		: [];

	/// <summary>Null for a profile that can be opened, and for one that isn't there.</summary>
	private UnreadableProfile? FindUnread(string profileId) => _Unreadable.FirstOrDefault(file => ProfileIds.Comparer.Equals(file.Id, profileId));

	/// <summary>Its undo steps are of use, now or when its file can be read again.</summary>
	private bool IsStillThere(Workspace work) => IsListed(work) || FindUnread(work.ProfileId) is not null;

	/// <summary>There is something to show for it, if only why it can't be opened.</summary>
	private bool IsKnown(string profileId) => IsListed(profileId) || FindUnread(profileId) is not null;

	/// <summary>
	/// How long the page waits for the file of the open profile. A program that is just saving it leaves it unreadable for a
	/// moment. The app keeps the last good state as a version before that, for this page to offer.
	/// </summary>
	private static readonly TimeSpan _SavedSoon = TimeSpan.FromSeconds(3);

	/// <summary>The open profile, whose file can't be read since a moment ago. The page goes on showing it.</summary>
	private sealed class HeldProfile
	{
		public required Workspace Work { get; init; }

		/// <summary>The name of its file. If the app was started since, it may not know anymore which profile that was.</summary>
		public required string File { get; init; }

		/// <summary>The page has waited long enough.</summary>
		public bool IsOver { get; set; }
	}

	private HeldProfile? _Held;

	/// <summary>What the list says of the profile that is held. Null if its file is gone.</summary>
	private UnreadableProfile? UnreadOf(HeldProfile held) =>
		FindUnread(held.Work.ProfileId) ?? _Unreadable.FirstOrDefault(file => string.Equals(file.File, held.File, StringComparison.OrdinalIgnoreCase));

	/// <summary>The open profile stays in the list for a while if its file has just been broken.</summary>
	/// <param name="list">As the app gives it. What it was before is still in <see cref="_Profiles"/>.</param>
	private ImmutableArray<StoredProfile> HoldOpenProfile(ImmutableArray<StoredProfile> list)
	{
		if (_Work is not { } open || list.Any(profile => ProfileIds.Comparer.Equals(profile.Id, open.ProfileId)))
		{
			_Held = null;
			return list;
		}

		if (_Profiles is not { } before || before.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, open.ProfileId)) is not { } listed)
		{
			return list;
		}

		var held = _Held?.Work == open ? _Held : new() { Work = open, File = listed.File };
		if (held.IsOver || UnreadOf(held) is not { } file)
		{
			return list;
		}

		if (_Held != held)
		{
			_Held = held;
			_ = LookAgainAsync(held);
		}

		_Unreadable = _Unreadable.Remove(file);
		return list.Insert(Math.Min(before.IndexOf(listed), list.Length), listed);
	}

	private async Task LookAgainAsync(HeldProfile held)
	{
		await Task.Delay(_SavedSoon, Clock);
		if (_Held != held)
		{
			return;
		}

		held.IsOver = true;
		try
		{
			TakeProfiles(await AskInTimeAsync("profiles.get"));
		}
		catch (Exception exception) when (exception is HostException || IsWithoutAnswer(exception))
		{
			// The list comes again with the connection.
		}
	}

	private bool _IsGoingUnread;

	/// <summary>The file of the open profile stays broken. What is edited is a draft by then, and all is there again when the file is.</summary>
	private async Task GoUnreadAsync(HeldProfile held)
	{
		// The list can come again meanwhile.
		if (_IsGoingUnread)
		{
			return;
		}

		_IsGoingUnread = true;
		var open = held.Work;
		try
		{
			await SaveDraftAsync();
			await NoteMergeAsync();
			if (_Work != open || IsListed(open))
			{
				return;
			}

			if (UnreadOf(held) is { } file)
			{
				_IsArriving = true;
				await ShowUnreadAsync(file, PlaceOf(open, _Tab));
			}
			else
			{
				Leave(open);
			}
		}
		finally
		{
			_IsGoingUnread = false;
		}
	}

	/// <param name="file">Can't be opened.</param>
	/// <param name="place">Where somebody wanted to go in it. Null for no place in particular.</param>
	private async Task ShowUnreadAsync(UnreadableProfile file, Place? place)
	{
		await SaveDraftAsync();
		await NoteMergeAsync();
		if (_Work is { } open)
		{
			StopWatching(open);
			if (IsWorthKeeping(open) && IsStillThere(open))
			{
				_Unapplied[open.Key] = open;
			}
		}

		(_Work, _OldDraft, _Search, _ShowHistory, _ModesAt, _ShowSettings, _ShowProblems, _AsksToRun, _Others) = (null, null, null, false, null, false, false, false, 0);
		CommandFailure = null;
		(_Unread, _UnreadPlace) = (file, (place ?? new() { Profile = file.Id }) with { Profile = file.Id });
		_FocusNext = FocusUnread;
		_ = SayOpenAsync();
		StateHasChanged();
	}

	private void FocusUnread() => ModeDom.Focus(Js, "unread");

	/// <summary>The list is another one. The file that is shown may be in order now, or wrong in another way, or gone.</summary>
	private void FollowUnread()
	{
		// Another profile is being opened in its place.
		if (_Unread is not { } shown || _IsLoading)
		{
			return;
		}

		if (_Unreadable.FirstOrDefault(file => file.File == shown.File) is { } now)
		{
			_Unread = now;
			if (now.Id != shown.Id)
			{
				// The same page under another name.
				(_UnreadPlace, _IsArriving) = (_UnreadPlace with { Profile = now.Id }, true);
			}
		}
		else if (_Profiles!.Value.FirstOrDefault(profile => profile.File == shown.File || profile.Twins.Contains(shown.File) || ProfileIds.Comparer.Equals(profile.Id, shown.Id)) is { } profile)
		{
			_IsArriving = true;
			_ = Try(() => ShowAsync(_UnreadPlace with { Profile = profile.Id }));
		}
		else
		{
			_Unread = null;
			CommandFailure = $"“{shown.Name}” was removed.";
			_FocusNext = () => _Picker?.ShowProfiles();
		}
	}

	/// <summary>The profile opens when the new list comes, as after any other repair.</summary>
	private Task UseVersionAsync(StoredVersion version) => Try(async () =>
	{
		var profileId = _Unread!.Id;
		var reply = await _Host!.AskAsync("profile.renew", json =>
		{
			json.WriteString("profile", profileId);
			json.WriteString("version", version.Version);
		});
		var kept = reply.GetProperty("kept").GetString()!;
		_Notices.Show(NoticeKind.Done, UnreadableText.Back(reply.GetProperty("name").GetString()!, version.SavedAt.LocalDateTime, DateTime.Now), "renewed",
			new NoticeAction("Show in folder", "Shows the damaged file in its folder. It isn’t opened.", () => Try(async () => await _Host!.AskAsync("profile.showFile", json =>
			{
				json.WriteString("profile", profileId);
				json.WriteString("kept", kept);
			}))));
	});

	/// <summary>Nothing opens the file, and the app knows itself where it is.</summary>
	private Task ShowUnreadFileAsync() => Try(async () => await _Host!.AskAsync("profile.showFile", json => json.WriteString("profile", _Unread!.Id)));
}