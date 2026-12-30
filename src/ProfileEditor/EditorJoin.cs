using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// Two device libraries became one (LibraryJoin.razor asks for it). That is one step of all profiles: the notice about it and
// Ctrl+Z in a profile that it has changed take back all of it, or nothing.
public partial class Editor
{
	internal const string JoinedNotice = "libraryJoined";

	private bool _IsUndoingJoin;

	private async Task ShowJoinedAsync(JoinedLibraries joined)
	{
		// The notice stays, so that it can still be undone. With several profiles, each click shows the next one.
		var choosers = joined.Waiting.Where(static profile => profile.Choices > 0).OrderByDescending(profile => ProfileIds.Comparer.Equals(profile.Id, _Work?.ProfileId)).ToList();
		var next = 0;
		NoticeAction[] show = choosers.Count == 0 ? []
			: [new("Show them", $"Open the list of problems of {LibraryText.Names([..choosers.Select(static profile => profile.Name)])}, where each of them leads to its place.",
				() => ShowProblemsAsync(choosers[next++ % choosers.Count].Id)) { Name = "Show what there is to choose" }];
		_Notices.Show(joined.Failed.IsEmpty ? NoticeKind.Ask : NoticeKind.Bad, joined.Text, JoinedNotice,
			[..show, new("Undo", "All profiles and the libraries become what they were.", () => UndoJoinAsync(joined.Number)) { Name = "Undo the one device library" }])
			.IsStillTrue = () => Shared.Joined == joined.Number && !joined.Waiting.Any(profile => Follows(profile.Id, joined.File));
		await FollowDevicesAsync();
	}

	/// <summary>Whether the profile itself follows this file, and not only its edits.</summary>
	private bool Follows(string profileId, string file) =>
		Shared.Find(file)?.UsedBy.Any(user => ProfileIds.Comparer.Equals(user.Id, profileId)) == true
		|| Workspaces.Any(work => ProfileIds.Comparer.Equals(work.ProfileId, profileId) && work.Branch == OpenBranch(profileId) && IsFile(work.Applied.DeviceFile, file));

	private string? OpenBranch(string profileId) => _Profiles?.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, profileId))?.Open;

	private void OnJoinUndone(int number) => _ = UndoJoinAsync(number);

	/// <param name="number">See <see cref="JoinedLibraries.Number"/>.</param>
	private async Task UndoJoinAsync(int number)
	{
		if (_IsUndoingJoin)
		{
			return;
		}

		_IsUndoingJoin = true;
		var work = _Work;
		try
		{
			// The app refuses it if something was edited since, so it has to know.
			await SaveAllAsync();
			if (await JoinedLibraries.TakeBackAsync(_Host!, number) is var (failure, isRefused))
			{
				var hasEarlier = isRefused && work?.GiveUpJoin(number) == true;
				_Notices.Show(NoticeKind.Bad, hasEarlier ? $"{failure} Earlier changes can’t be undone either." : failure, JoinedNotice);
				return;
			}

			_Notices.Dismiss(JoinedNotice);
			await FollowDevicesAsync();

			// Until the profiles are what they were, Undo would ask for the same again.
			while (_Foreign.Count > 0 && !_IsGone)
			{
				await Task.Delay(_Turn, Clock);
			}
		}
		finally
		{
			_IsUndoingJoin = false;
			StateHasChanged();
		}
	}

	/// <summary>Opens the list of problems of a profile, in the branch that runs.</summary>
	private async Task ShowProblemsAsync(string profileId) => await Try(async () =>
	{
		var open = OpenBranch(profileId);
		if (_Work is not { } work || !ProfileIds.Comparer.Equals(work.ProfileId, profileId) || open is not null && work.Branch != open)
		{
			await LoadAsync(profileId, open);
		}

		(_ShowSettings, _ShowProblems) = (false, true);
		StateHasChanged();
	});
}
