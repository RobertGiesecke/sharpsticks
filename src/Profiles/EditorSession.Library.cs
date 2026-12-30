using System.Text.Json;

namespace SharpSticks.Profiles;

// One device library for all profiles of a PC (library design). A folder from before the library can have two device files that
// profiles follow. library.join makes one of them the library of all, and library.unjoin takes that back. The other file stays in
// the folder, because versions name it. What becomes of the devices is in LibraryMove.
public sealed partial class EditorSession
{
	/// <summary>What library.join has done. Belongs to <see cref="EditorSessions"/>.</summary>
	internal sealed record JoinedLibrary
	{
		/// <summary>Names it for library.unjoin.</summary>
		public required int Number { get; init; }

		/// <summary>The library before.</summary>
		public required string FileBefore { get; init; }

		/// <summary>The files that were joined before.</summary>
		public required ImmutableArray<string> JoinedBefore { get; init; }

		public required string File { get; init; }

		/// <summary>The text of <see cref="File"/> before.</summary>
		public required string Text { get; init; }

		/// <summary>And after.</summary>
		public required string TextAfter { get; init; }

		public required ImmutableArray<MovedBranch> Branches { get; init; }
	}

	/// <summary>A branch that library.join has changed.</summary>
	/// <param name="Text">What was stored on it.</param>
	/// <param name="Draft">The text of its draft. Null for none.</param>
	/// <param name="Document">What the user saw, and sees since.</param>
	internal sealed record MovedBranch(string ProfileId, string Branch, string Text, string? Draft, (ProfileDocument Before, string After) Document);

	/// <summary>A branch that is about to be changed.</summary>
	/// <param name="Stored">Null if what is stored on it stays as it is.</param>
	/// <param name="Draft">Null if it has none.</param>
	/// <param name="Seen">What the user sees of it. Null if that follows the library already.</param>
	private sealed record BranchMove(BranchState State, MovedProfile? Stored, (DateTime SavedAt, string Base, ProfileDocument Document)? Draft, MovedProfile? Seen);

	private sealed record LibraryPlan
	{
		public required string File { get; init; }
		public required DeviceFileDocument Document { get; init; }
		public required ImmutableSortedDictionary<string, DeviceDto> Library { get; init; }

		/// <summary>The files that the library takes the place of.</summary>
		public required ImmutableArray<string> Joined { get; init; }

		/// <summary>The files that can be the library, and how many profiles follow each of them.</summary>
		public required ImmutableArray<(string Name, int Profiles)> Files { get; init; }

		/// <summary>Files that profiles follow and that can't be read. They stay as they are, and so do the profiles.</summary>
		public required ImmutableArray<string> Unreadable { get; init; }

		/// <summary>How many devices the library gets.</summary>
		public required int Added { get; init; }

		public required ImmutableArray<BranchMove> Branches { get; init; }

		/// <summary>What the profiles that follow the library already get from the other files, by id.</summary>
		public required ImmutableSortedDictionary<string, ImmutableArray<string>> Gains { get; init; }
	}

	/// <summary>
	/// The file <c>keep</c> becomes the library of all profiles. With <c>preview</c> nothing is done, and the answer only says what
	/// would become of them. Otherwise it has the number for library.unjoin.
	/// </summary>
	private string JoinLibraries(JsonElement root, long? id)
	{
		var isPreview = root.TryGetProperty("preview", out var preview) && preview.ValueKind == JsonValueKind.True;
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			var keep = Text(root, "keep") ?? store.LibraryFile();
			if (Plan(keep) is not { } plan)
			{
				return Error(id, "deviceFile.unknown", $"{keep} is gone or can’t be read.");
			}

			if (isPreview)
			{
				return Reply(id, json => WritePlan(json, plan));
			}

			var (joined, failed) = Join(plan);
			return Reply(id, json =>
			{
				json.WriteNumber("join", joined.Number);
				json.WriteString("library", joined.File);
				json.WriteStartArray("failed");
				foreach (var name in failed)
				{
					json.WriteStringValue(name);
				}

				json.WriteEndArray();
				WriteFollowers(json, plan, failed);
			});
		}
	}

	/// <summary>
	/// Which profiles follow the library now, and which only do in their edits. The branch that runs speaks for the profile. Those that
	/// can't be read, that follow nothing and that <c>failed</c> names are in neither list.
	/// </summary>
	private void WriteFollowers(Utf8JsonWriter json, LibraryPlan plan, List<string> failed)
	{
		var following = new List<string>();
		var waiting = new List<(StoredProfile Profile, bool Runs, int Choices, bool HasErrors)>();
		foreach (var profile in store.List())
		{
			try
			{
				if (StateOf(store, profile.Id, store.Branches(profile.Id).Open) is not { } state || state.Read().DeviceFile is not { } file)
				{
					continue;
				}

				if (IsFile(file, plan.File))
				{
					following.Add(profile.Name);
				}
				else if (ReadDraft(store, state)?.Document is { } edits && IsFile(edits.DeviceFile, plan.File) && !failed.Contains(profile.Name))
				{
					var choices = plan.Branches.FirstOrDefault(branch => ProfileIds.Comparer.Equals(branch.State.ProfileId, profile.Id) && branch.State.Branch == state.Branch)?.Seen?.Choices ?? 0;
					waiting.Add((profile, IsRunning(profile.Id), choices, Check(edits).HasErrors));
				}
			}
			catch (ProfileException)
			{
				// Nobody can say what it follows.
			}
		}

		json.WriteStartArray("following");
		foreach (var name in following)
		{
			json.WriteStringValue(name);
		}

		json.WriteEndArray();
		json.WriteStartArray("waiting");
		foreach (var (profile, runs, choices, hasErrors) in waiting)
		{
			json.WriteStartObject();
			json.WriteString("profile", profile.Id);
			json.WriteString("name", profile.Name);
			json.WriteBoolean("runs", runs);
			json.WriteNumber("choices", choices);
			json.WriteBoolean("hasErrors", hasErrors);
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	/// <summary>Nothing is written here. Under the gate.</summary>
	/// <returns>Null if the file isn't there or can't be read.</returns>
	private LibraryPlan? Plan(string keep)
	{
		var branches = new List<(StoredProfile Profile, BranchState State, ProfileDocument Stored, (DateTime SavedAt, string Base, ProfileDocument Document)? Draft)>();
		foreach (var profile in store.List())
		{
			foreach (var branch in store.Branches(profile.Id).Branches)
			{
				try
				{
					if (StateOf(store, profile.Id, branch.Id) is { } state)
					{
						branches.Add((profile, state, state.Read(), ReadDraft(store, state)));
					}
				}
				catch (ProfileException)
				{
					// It stays as it is, and goes to the library when it can be read again.
				}
			}
		}

		var there = store.DeviceFiles();
		var followed = branches.SelectMany(static branch => new[] { branch.Stored.DeviceFile, branch.Draft?.Document.DeviceFile }.OfType<string>().Select(name => (Name: name, Id: branch.Profile.Id)))
			.GroupBy(static user => user.Name, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(static user => user.Key, static user => user.Select(static one => one.Id).Distinct(ProfileIds.Comparer).Count(), StringComparer.OrdinalIgnoreCase);
		var library = store.LibraryFile();
		var files = new Dictionary<string, DeviceFileDocument>(StringComparer.OrdinalIgnoreCase);
		var unreadable = ImmutableArray.CreateBuilder<string>();
		foreach (var name in there.Where(name => followed.ContainsKey(name) || IsFile(name, library)))
		{
			try
			{
				files.Add(name, store.ReadDeviceFile(name));
			}
			catch (ProfileException)
			{
				unreadable.Add(name);
			}
		}

		if (!files.TryGetValue(keep, out var document))
		{
			return null;
		}

		keep = files.Keys.First(name => IsFile(name, keep));
		var before = DevicesOf(document);
		var now = before;
		var added = 0;
		var followers = branches.SelectMany(static branch => new[] { branch.Stored, branch.Draft?.Document }).OfType<ProfileDocument>().Where(profile => IsFile(profile.DeviceFile, keep))
			.Select(profile => DeviceLibrary.WithEntries(profile, before)).ToList();
		var moves = new Dictionary<string, LibraryMove>(StringComparer.OrdinalIgnoreCase);
		foreach (var (name, other) in files.Where(file => !IsFile(file.Key, keep)).OrderBy(static file => file.Key, StringComparer.OrdinalIgnoreCase))
		{
			var move = LibraryMove.Joining(keep, now, DevicesOf(other), followers);
			added += move.Library.Count - now.Count;
			now = move.Library;
			moves.Add(name, move);
			followers.AddRange(branches.SelectMany(static branch => new[] { branch.Stored, branch.Draft?.Document }).OfType<ProfileDocument>().Where(profile => IsFile(profile.DeviceFile, name))
				.Select(profile => move.Apply(profile, KindsOf(profile)).Document));
		}

		return new()
		{
			File = keep,
			Document = document,
			Library = now,
			Joined = [..moves.Keys],
			Files = [..files.Keys.OrderByDescending(name => IsFile(name, library)).ThenBy(static name => name, StringComparer.OrdinalIgnoreCase).Select(name => (name, followed.GetValueOrDefault(name)))],
			Unreadable = [..unreadable.Where(followed.ContainsKey)],
			Added = added,
			Branches = [..branches.Select(Move).OfType<BranchMove>()],
			Gains = branches.Where(branch => IsFile((branch.Draft?.Document ?? branch.Stored).DeviceFile, keep)).DistinctBy(static branch => branch.Profile.Id, ProfileIds.Comparer)
				.ToImmutableSortedDictionary(static branch => branch.Profile.Id, branch => GainedBy(branch.Draft?.Document ?? branch.Stored)),
		};

		BranchMove? Move((StoredProfile Profile, BranchState State, ProfileDocument Stored, (DateTime SavedAt, string Base, ProfileDocument Document)? Draft) branch)
		{
			var stored = Moved(branch.State, branch.Stored);
			var edits = branch.Draft is { } draft ? Moved(branch.State, draft.Document) : null;
			return stored is null && edits is null ? null
				: new(branch.State, stored, branch.Draft is { } known ? known with { Document = edits?.Document ?? known.Document } : null, branch.Draft is null ? stored : edits);
		}

		// Null: it follows the library already, or none, or one that can't be read.
		MovedProfile? Moved(BranchState state, ProfileDocument profile)
		{
			if (profile.DeviceFile is not { } name || unreadable.Contains(name, StringComparer.OrdinalIgnoreCase))
			{
				return null;
			}

			if (IsFile(name, keep))
			{
				// One from before, which has all devices of the file, must not get those that come into it now.
				return profile.Devices is null && added > 0 ? new() { Document = DeviceLibrary.WithEntries(profile, before) } : null;
			}

			var move = moves.TryGetValue(name, out var known) ? known with { Library = now } : LibraryMove.To(keep, now, null, UsedDevices(state));
			return move.Apply(profile, KindsOf(profile));
		}

		ImmutableArray<string> GainedBy(ProfileDocument profile)
		{
			var own = DeviceLibrary.WithEntries(profile, before).Devices;
			var (was, wanted) = (DeviceLibrary.Whole(before, own), DeviceLibrary.Whole(now, own));
			return [..wanted.SelectMany(device => DeviceThings.Of(device.Value).Values.Keys.Except(was.TryGetValue(device.Key, out var old) ? DeviceThings.Of(old).Values.Keys : []))];
		}

		static ImmutableSortedDictionary<string, DeviceDto> DevicesOf(DeviceFileDocument file) => file.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;
	}

	private static bool IsFile(string? one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

	/// <summary>What the versions of a branch know of the devices that it has used from its file. Null if nothing.</summary>
	private ImmutableSortedDictionary<string, DeviceDto>? UsedDevices(BranchState state)
	{
		var list = store.Branches(state.ProfileId);
		var names = store.Versions(state.ProfileId).Select(static version => version.Version).ToList();
		return names.Where(name => list.BranchOf(name) == state.Branch).OrderDescending(StringComparer.Ordinal).Append(list.Newest(state.Branch, names)).OfType<string>()
			.Select(name => list.Versions.GetValueOrDefault(name)?.Devices).FirstOrDefault(static devices => devices is not null);
	}

	private void WritePlan(Utf8JsonWriter json, LibraryPlan plan)
	{
		json.WriteString("keep", plan.File);
		json.WriteStartArray("files");
		foreach (var (name, profiles) in plan.Files)
		{
			json.WriteStartObject();
			json.WriteString("name", name);
			json.WriteNumber("profiles", profiles);
			json.WriteEndObject();
		}

		json.WriteEndArray();
		json.WriteStartArray("unreadable");
		foreach (var name in plan.Unreadable)
		{
			json.WriteStringValue(name);
		}

		json.WriteEndArray();
		json.WriteNumber("added", plan.Added);
		json.WriteStartArray("profiles");
		foreach (var profile in store.List())
		{
			// The branch that runs speaks for the profile. Another one does only if that one follows the library already.
			var open = store.Branches(profile.Id).Open;
			var moved = plan.Branches.Where(branch => ProfileIds.Comparer.Equals(branch.State.ProfileId, profile.Id) && branch.Seen is not null)
				.OrderByDescending(branch => branch.State.Branch == open).FirstOrDefault()?.Seen;
			var gains = moved is null || moved.Gains.IsEmpty ? plan.Gains.GetValueOrDefault(profile.Id, []) : moved.Gains;
			if (moved is null && gains.IsEmpty)
			{
				continue;
			}

			json.WriteStartObject();
			json.WriteString("profile", profile.Id);
			json.WriteString("name", profile.Name);
			json.WriteStartArray("gains");
			foreach (var thing in gains)
			{
				json.WriteStringValue(thing);
			}

			json.WriteEndArray();
			json.WriteNumber("differs", moved?.Differs ?? 0);
			json.WriteNumber("routes", moved?.Routes ?? 0);
			json.WriteNumber("choices", moved?.Choices ?? 0);
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	/// <summary>Under the gate.</summary>
	/// <returns>What it did, and the names of the profiles that could not be written. Those still follow the other file, which is there.</returns>
	private (JoinedLibrary Joined, List<string> Failed) Join(LibraryPlan plan)
	{
		var (fileBefore, joinedBefore) = (store.LibraryFile(), store.JoinedLibraries());
		var text = ProfileJson.Write(plan.Document) + "\n";
		var after = ProfileJson.Write(plan.Document with { Devices = plan.Library }) + "\n";

		// The library first, so that no profile is without its devices in between.
		store.SetLibrary(plan.File, [..joinedBefore.Union(plan.Joined, StringComparer.OrdinalIgnoreCase).Where(name => !IsFile(name, plan.File))]);
		try
		{
			if (after != text)
			{
				store.WriteDeviceFile(plan.File, after);
			}
		}
		catch (ProfileException)
		{
			store.SetLibrary(fileBefore, joinedBefore);
			throw;
		}

		var joined = Sessions.Joined = new()
		{
			Number = Sessions.Joined is { } last ? last.Number + 1 : Sessions.FirstJoin, FileBefore = fileBefore, JoinedBefore = joinedBefore, File = plan.File, Text = text, TextAfter = after, Branches = [],
		};
		TellDeviceFile(Sessions, store, plan.File, this, tellsAll: true);
		var failed = new List<string>();
		foreach (var branch in plan.Branches)
		{
			var state = branch.State;
			var draft = store.ReadDraft(state.ProfileId, state.Branch);
			var seen = ReadDraft(store, state)?.Document ?? state.Read();
			try
			{
				KeepBefore(state, always: true);
				Sessions.Joining = (joined.Number, false);
				Move(branch);
			}
			catch (ProfileException)
			{
				failed.Add(NameOf(state.ProfileId) ?? state.ProfileId);
				continue;
			}
			finally
			{
				Sessions.Joining = null;
			}

			// At once, so that whatever comes in between, taking it back never leaves out one that was changed.
			var moved = new MovedBranch(state.ProfileId, state.Branch, state.Text, draft, (seen, SeenText(state.ProfileId, state.Branch) ?? string.Empty));
			Sessions.Joined = joined = joined with { Branches = joined.Branches.Add(moved) };
			TellVersions(state.ProfileId, null);
		}

		return (joined, [..failed.Distinct()]);
	}

	/// <summary>Whether the branch is still what library.join has made of it.</summary>
	private bool IsAsJoined(MovedBranch branch, BranchState state) =>
		ProfileIds.Comparer.Equals(branch.ProfileId, state.ProfileId) && branch.Branch == state.Branch && SeenText(branch.ProfileId, branch.Branch) == branch.Document.After;

	private void Move(BranchMove branch)
	{
		var (state, stored, draft, _) = branch;
		var hasCode = false;
		if (stored is not null && IsSavedAtOnce(state))
		{
			// What had errors before may have them now. Only its own code can say whether it takes the settings.
			hasCode = WithCustomCode(stored.Document) is not null;
			if (!hasCode && (!Check(stored.Document).HasErrors || Check(state.Read()).HasErrors))
			{
				Store(state, stored.Document, SavedCause, null, draft is { } edits ? (edits.SavedAt, edits.Document) : null, draft?.Base == HashOf(state.Text) ? null : draft?.Base);
				return;
			}
		}

		// It runs, or is a branch that doesn't, so it waits for Apply.
		var (savedAt, madeOn, document) = draft ?? (DateTime.UtcNow, HashOf(state.Text), stored!.Document);
		KeepDraft(state, document, savedAt, madeOn);
		TellDraft(state, ProfileJson.Write(document), savedAt, null, tellsAll: true);
		if (hasCode)
		{
			Sessions.Saver?.SettleSoon(state.ProfileId);
		}
	}

	/// <summary>What the user sees of a branch, as text. Null if that can't be said.</summary>
	private string? SeenText(string profileId, string branch)
	{
		try
		{
			return StateOf(store, profileId, branch) is { } state ? ProfileJson.Write(ReadDraft(store, state)?.Document ?? state.Read()) : null;
		}
		catch (ProfileException)
		{
			return null;
		}
	}

	/// <summary>Takes back the <c>join</c> with that number: every profile, the library, and which file it is. All of it, or nothing.</summary>
	private string UnjoinLibraries(JsonElement root, long? id)
	{
		if (!root.TryGetProperty("join", out var element) || !element.TryGetInt32(out var number))
		{
			return Error(id, "request.invalid", "library.unjoin needs the number that library.join has given.");
		}

		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (Sessions.Joined is null)
			{
				// Only this process knew what there was before.
				return Error(id, "library.changed", "Can’t be undone after a restart of SharpSticks.");
			}

			if (Sessions.Joined is not { } joined || joined.Number != number || !IsFile(store.LibraryFile(), joined.File) || Normalized(joined.File) != joined.TextAfter)
			{
				return Error(id, "library.changed", LibraryChangedSince);
			}

			if (joined.Branches.FirstOrDefault(branch => SeenText(branch.ProfileId, branch.Branch) != branch.Document.After) is { } changed)
			{
				return Error(id, "profile.changed", $"Can’t be undone, because {NameOf(changed.ProfileId) ?? changed.ProfileId} was changed since.");
			}

			// The profiles first, while the library still has what they follow.
			Sessions.Joining = (number, true);
			try
			{
				foreach (var branch in joined.Branches)
				{
					TakeBack(branch);
				}
			}
			finally
			{
				Sessions.Joining = null;
			}

			if (joined.TextAfter != joined.Text)
			{
				store.WriteDeviceFile(joined.File, joined.Text);
			}

			store.SetLibrary(joined.FileBefore, joined.JoinedBefore);
			Sessions.Joined = joined with { Number = number + 1, Branches = [], File = string.Empty };
			TellDeviceFile(Sessions, store, joined.File, this, tellsAll: true);
			return Reply(id, json => json.WriteString("library", joined.FileBefore));
		}
	}

	private void TakeBack(MovedBranch branch)
	{
		var state = StateOf(store, branch.ProfileId, branch.Branch)!;
		if (state.Text != branch.Text && IsSavedAtOnce(state))
		{
			var saved = state with { Text = branch.Text, Revision = store.Save(state.ProfileId, branch.Text) };
			PutDraft(saved);
			TellState(Sessions, store, saved, SavedCause, null);
			Sessions.NoteFile(state.ProfileId);
		}
		else if (state.Text == branch.Text)
		{
			PutDraft(state);
			var draft = ReadDraft(store, state);
			TellDraft(state, draft is null ? null : ProfileJson.Write(draft.Value.Document), draft?.SavedAt ?? default, null, tellsAll: true);
		}
		else
		{
			// It was started since. The game goes on with what it has, until Apply.
			var savedAt = DateTime.UtcNow;
			KeepDraft(state, branch.Document.Before, savedAt, HashOf(state.Text));
			TellDraft(state, ProfileJson.Write(branch.Document.Before), savedAt, null, tellsAll: true);
		}

		void PutDraft(BranchState now)
		{
			if (branch.Draft is null)
			{
				store.DeleteDraft(now.ProfileId, now.Branch);
			}
			else
			{
				store.WriteDraft(now.ProfileId, now.Branch, branch.Draft);
			}
		}
	}
}
