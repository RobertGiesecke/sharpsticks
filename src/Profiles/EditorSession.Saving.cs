namespace SharpSticks.Profiles;

// Every edit is saved. While the profile doesn't run, each state without errors is the profile at once; a state
// with errors, and every edit while it runs, stays a draft next to it (editor design, "Saving, and Apply only while
// running"). The app decides that and not the page, because only the app knows for sure what runs.
public sealed partial class EditorSession
{
	/// <summary>The cause a page gives for a draft with changes from another branch.</summary>
	public const string TakeOverCause = "takeOver";

	/// <summary>The cause of <c>profile.changed</c> for edits that became the profile without an Apply.</summary>
	public const string SavedCause = "saved";

	/// <summary>In how many places the profile has to differ from its newest version before another one is made.</summary>
	private const int PlacesPerVersion = 10;

	private bool IsRunning(string profileId) =>
		store.List().Any(profile => profile.IsRunning && ProfileIds.Comparer.Equals(profile.Id, profileId));

	/// <summary>
	/// Whether edits of this branch go to the profile's file. Those of another branch stay a draft until the
	/// user makes it the one that runs.
	/// </summary>
	private bool IsSavedAtOnce(BranchState state) => state is { Running: null, IsLost: false } && !IsRunning(state.ProfileId);

	/// <summary>The profile's own file gets these edits, and the draft is gone. Under the gate.</summary>
	/// <param name="by">Doesn't get the event.</param>
	/// <param name="later">Edits made since then, which stay a draft.</param>
	/// <param name="madeOn">What <paramref name="later"/> was made on, see <see cref="HashOf"/>. Null for what is stored now.</param>
	/// <returns>What is stored now, and its serial.</returns>
	private (BranchState State, long Serial) Store(BranchState state, ProfileDocument document, string cause, EditorSession? by, (DateTime SavedAt, ProfileDocument Document)? later = null, string? madeOn = null)
	{
		var name = NameOf(state.ProfileId);
		var text = ProfileJson.Write(document) + "\n";
		var saved = state with { Text = text, Revision = store.Save(state.ProfileId, text) };
		RememberGiven(saved);
		if (later is { } draft)
		{
			KeepDraft(saved, draft.Document, draft.SavedAt, madeOn ?? HashOf(text));
		}
		else
		{
			store.DeleteDraft(state.ProfileId, state.Branch);
		}

		var serial = TellState(Sessions, store, saved, cause, by);
		Sessions.NoteFile(state.ProfileId);
		if (NameOf(state.ProfileId) != name)
		{
			TellList(Sessions, store, by, []);
		}

		return (saved, serial);
	}

	// ---- What had to wait ------------------------------------------------------------------------

	/// <summary>
	/// The draft becomes the profile if nothing keeps it from that anymore: the profile was stopped, or its code
	/// is built. Under the gate.
	/// </summary>
	/// <param name="built">What its own code says about a draft. Without it, a draft with custom code has to wait.</param>
	/// <returns>Whether it did.</returns>
	private bool Settle(string profileId, (string Json, Checked Result)? built = null)
	{
		if (Waiting(profileId) is not { } waiting)
		{
			return false;
		}

		var (state, document) = waiting;
		var result = WithCustomCode(document) is null ? Check(document)
			: built is { } known && known.Json == ProfileJson.Write(document) ? known.Result
			: (Checked?)null;
		if (result is not { HasErrors: false })
		{
			return false;
		}

		Store(state, document, SavedCause, null);
		return true;
	}

	/// <summary>The draft that would be the profile by now if it could. One of an older state waits for the user's answer.</summary>
	private (BranchState State, ProfileDocument Document)? Waiting(string profileId) =>
		StateOf(store, profileId, null) is { } state && IsSavedAtOnce(state)
		                                             && ReadDraft(store, state) is { } draft && draft.Base == HashOf(state.Text)
			? (state, draft.Document)
			: null;

	/// <summary>As <see cref="Settle"/>, but waits for the build of custom code. For <see cref="ProfileSaver"/>.</summary>
	internal async Task SettleAsync(string profileId, CancellationToken cancellation)
	{
		LoadedProfile custom;
		ProfileDocument document;
		string json, before;
		lock (Sessions.Gate)
		{
			if (Settle(profileId) || Waiting(profileId) is not { } waiting || WithCustomCode(waiting.Document) is not { } profile)
			{
				return;
			}

			(custom, document, json, before) = (profile, waiting.Document, ProfileJson.Write(waiting.Document), waiting.State.Text);
		}

		await Services.Builds!.BuildAsync(custom, cancellation).ConfigureAwait(false);
		var result = await CheckWithCodeAsync(custom, cancellation).ConfigureAwait(false);
		lock (Sessions.Gate)
		{
			// Somebody who goes on editing is faster than a slow check, so what was checked doesn't have to be the newest.
			if (!Settle(profileId, (json, result)) && !result.HasErrors && Waiting(profileId) is { } waiting && waiting.State.Text == before
			    && ProfileJson.Write(waiting.Document) != json && ReadDraft(store, waiting.State) is { } draft)
			{
				Store(waiting.State, document, SavedCause, null, (draft.SavedAt, draft.Document));
			}
		}
	}

	// ---- Automatic versions ----------------------------------------------------------------------

	/// <summary>
	/// Keeps a version of what the branch is before it changes, if enough was changed since the last one. So a
	/// version is never the middle of what the user is doing. Under the gate.
	/// </summary>
	/// <param name="always">Even if only one place is different.</param>
	private StoredVersion? KeepBefore(BranchState state, bool always)
	{
		// Whatever was there when the app was started or came from outside is kept before the first edit replaces it.
		always |= Sessions.TakeNews(state.Key);
		return KeepVersion(state, always ? 1 : PlacesPerVersion);
	}

	/// <summary>The user has paused. For <see cref="ProfileSaver"/>.</summary>
	internal void KeepIdle(string profileId, string branch)
	{
		lock (Sessions.Gate)
		{
			if (StateOf(store, profileId, branch) is { } state && KeepVersion(state, 1) is not null)
			{
				TellVersions(profileId, null);
			}
		}
	}

	/// <summary>A profile was started, by whoever. For <see cref="ProfileSaver"/>.</summary>
	internal void NoteStart(string profileId)
	{
		lock (Sessions.Gate)
		{
			store.NoteStart(profileId);
			TellVersions(profileId, null);
		}
	}

	/// <param name="places">Nothing is kept if fewer places are different from the newest version.</param>
	/// <returns>Null if nothing was kept.</returns>
	private StoredVersion? KeepVersion(BranchState state, int places, string? name = null)
	{
		try
		{
			// If the draft is of an older state, the user has chosen it over what is stored now. That is then what would be lost.
			var text = ReadDraft(store, state) is { } draft && draft.Base == HashOf(state.Text)
				? ProfileJson.Write(state.WithoutOwn(draft.Document)) + "\n"
				: state.Text;
			return NewestVersion(state) is { } newest && PlacesBetween(newest.Text, text) < places
				? null
				: store.KeepVersion(state.ProfileId, state.Branch, text, name);
		}
		catch (ProfileException) when (name is null)
		{
			// Nobody has asked for this version, and an edit that can be saved must not fail because of it.
			return null;
		}
	}

	/// <summary>The newest version of the branch, or the one it starts from.</summary>
	private (StoredVersion Version, string Text)? NewestVersion(BranchState state) =>
		store.Branches(state.ProfileId).Newest(state.Branch, store.Versions(state.ProfileId).Select(static version => version.Version)) is { } newest
		&& StoredVersion.Parse(newest) is { } version && store.ReadVersion(state.ProfileId, version) is { } text
			? (version, text)
			: null;

	private static int PlacesBetween(string before, string after)
	{
		if (before == after)
		{
			return 0;
		}

		try
		{
			return ProfileDiff.Compare(ProfileJson.Parse(before), ProfileJson.Parse(after)).Length;
		}
		catch (ProfileException)
		{
			// One of them was broken by hand, so it is certainly something else.
			return int.MaxValue;
		}
	}

	/// <summary>The event <c>versions.changed</c>: the list has to be asked for again.</summary>
	private void TellVersions(string profileId, EditorSession? by)
	{
		var message = Message("versions.changed", null, json =>
		{
			WriteBy(json, by);
			json.WriteString("profile", profileId);
		});
		foreach (var session in Sessions.Others(by))
		{
			session.Push?.Invoke(message);
		}
	}
}
