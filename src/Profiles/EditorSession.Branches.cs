using System.Text.Json;

namespace SharpSticks.Profiles;

// Branches of a profile (library design, section 6c). Each window shows one of them, which doesn't have to be the
// one that runs. What it shows is named in its requests.
public sealed partial class EditorSession
{
	/// <summary>What is stored on a branch, without its draft.</summary>
	/// <param name="Text">As it is in the file. A draft is compared with it.</param>
	/// <param name="Running">The profile as it runs, if that is another branch.</param>
	private sealed record BranchState(string ProfileId, string Branch, string Text, int Revision, ProfileDocument? Running)
	{
		/// <summary>The file of the profile can't be read right now. This is what it was before, and nothing but a draft can be stored.</summary>
		public bool IsLost { get; init; }

		/// <summary>Names the branch among those of all profiles.</summary>
		public string Key => KeyOf(ProfileId, Branch);

		public ProfileDocument Read() => Running is null ? ProfileJson.Parse(Text) : WithOwn(ProfileJson.Parse(Text));

		/// <summary>
		/// Name and programs belong to the profile and not to a branch: opening one must not change which
		/// game starts the profile. A name that was changed on the branch itself stays.
		/// </summary>
		public ProfileDocument WithOwn(ProfileDocument document) => Running is null ? document : document with
		{
			Name = document.Name == ProfileJson.Parse(Text).Name ? Running.Name : document.Name,
			Activation = Running.Activation,
		};

		/// <summary>The other way round: a name that is only the profile's is not stored as one of the branch.</summary>
		public ProfileDocument WithoutOwn(ProfileDocument document) =>
			Running is not null && document.Name == Running.Name ? document with { Name = ProfileJson.Parse(Text).Name } : document;
	}

	private static string KeyOf(string profileId, string branch) => $"{profileId}/{branch}";

	/// <param name="branch">Null for the branch that runs.</param>
	/// <param name="orLast">What it was before its file was broken will do, see <see cref="BranchState.IsLost"/>.</param>
	/// <returns>Null if there is no such profile.</returns>
	/// <exception cref="ProfileException">There is no such branch, or it can't be read.</exception>
	private static BranchState? StateOf(IProfileStore store, string profileId, string? branch, bool orLast = false)
	{
		var isLost = false;
		if (store.Read(profileId) is not { } running)
		{
			if (!orLast || store.ReadLast(profileId) is not { } last)
			{
				return null;
			}

			(running, isLost) = (last, true);
		}

		var list = store.Branches(profileId);
		if (branch is null || branch == list.Open)
		{
			return new(profileId, list.Open, running, store.Revision(profileId), null) { IsLost = isLost };
		}

		// Nothing can be applied on it without making it the one that runs, so its revision never changes.
		return store.ReadBranch(profileId, branch) is { } text
			? new(profileId, branch, text, 0, ProfileJson.Parse(running)) { IsLost = isLost }
			: throw BranchList.Error("branch.unknown", "This branch was removed.");
	}

	private static void WriteBranches(Utf8JsonWriter json, BranchList list)
	{
		// The page knows the first one by itself, as long as nobody has given it a name.
		if (list.Branches is [var only] && only.Name == BranchList.Default.Branches[0].Name)
		{
			return;
		}

		json.WriteString("open", list.Open);
		json.WriteStartArray("branches");
		foreach (var branch in list.Branches)
		{
			json.WriteStartObject();
			json.WriteString("branch", branch.Id);
			json.WriteString("name", branch.Name);
			if (branch.From is { } from && StoredVersion.Parse(from) is { } start)
			{
				json.WriteString("from", from);
				json.WriteString("savedAt", start.SavedAt.UtcDateTime);
			}

			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	private string? BranchRequest(string type, JsonElement root, long? id) => type switch
	{
		"branch.create" => CreateBranch(root, id),
		"branch.rename" => RenameBranch(root, id),
		"branch.delete" => DeleteBranch(root, id),
		"branch.compare" => CompareBranch(root, id),
		"branch.merged" => NoteMerge(root, id),
		_ => null,
	};

	/// <remarks>
	/// It starts with a <c>version</c>, or with a state that the page has: <c>start</c> and, with its edits, <c>document</c>. A
	/// page that got no answer asks again with the same <c>key</c>, and is told of the branch that was made then.
	/// </remarks>
	private string CreateBranch(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		var name = BranchName(root);
		var branch = NewBranchId(root);
		if (root.TryGetProperty("version", out _))
		{
			return CreateBranchFromVersion(root, id, profileId, name, branch);
		}

		var start = Document(root, "start", profileId);
		var document = Document(root, "document", profileId);
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (StateOf(store, profileId, Text(root, "branch")) is not { } source)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			return HasBranch(profileId, branch) ? Created(id, profileId, branch!, document, isRepeat: true)
				: Created(id, profileId, store.CreateBranch(profileId, source.Branch, name, ProfileJson.Write(source.WithoutOwn(start)) + "\n", branch), document);
		}
	}

	private bool HasBranch(string profileId, string? branch) => branch is not null && store.Branches(profileId).Find(branch) is not null;

	/// <returns>Null if the page has sent no key. Then the store thinks of an id.</returns>
	private static string? NewBranchId(JsonElement root) => !root.TryGetProperty("key", out _) ? null
		: Text(root, "key") is { Length: 12 } key && key.All(char.IsAsciiHexDigitLower) ? $"b-{key}"
		: throw Invalid("The key of a new branch has 12 hexadecimal digits.");

	private string CreateBranchFromVersion(JsonElement root, long? id, string profileId, string name, string? branch)
	{
		// The name becomes part of a path, so nothing but the names the host makes itself gets through.
		if (Text(root, "version") is not { } text || StoredVersion.Parse(text) is not { } version)
		{
			return Error(id, "request.invalid", "The request needs the name of a version, as versions.list gives it.");
		}

		if (store.Read(profileId) is null)
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		if (store.ReadVersion(profileId, version) is not { } kept)
		{
			return Error(id, "version.unknown", $"There is no version '{version.Version}' of this profile.");
		}

		// It may have been used with other packages for all profiles, or with a device file that isn't used anymore. Naming the ones of
		// now is an edit, the first one on the branch.
		var before = ProfileJson.Parse(kept);
		var info = store.Branches(profileId).Versions.GetValueOrDefault(version.Version);
		var restored = Restored(profileId, LibraryMove.Now(store, before, info?.Devices, KindsOf).Document, info?.Globals);
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);

			// What the editor remembers on the branch that is left, as when somebody goes back to the version there.
			if (StateOf(store, profileId, Text(root, "branch")) is { } shown)
			{
				restored = EditorMemory.Keep(restored, ReadDraft(store, shown)?.Document ?? shown.Read());
			}

			var isRepeat = HasBranch(profileId, branch);
			return Created(id, profileId, isRepeat ? branch! : store.CreateBranch(profileId, version, name, branch),
				ProfileJson.Write(restored) == ProfileJson.Write(before) ? null : restored, isRepeat);
		}
	}

	/// <param name="draft">The edits on it. Null if there are none.</param>
	/// <param name="isRepeat">
	/// It was made before, and the answer didn't arrive. It may have been edited since, which <c>existed</c> says. If it has
	/// nothing but its start, the app ended before it had kept the edits.
	/// </param>
	private string Created(long? id, string profileId, string branch, ProfileDocument? draft, bool isRepeat = false)
	{
		var state = StateOf(store, profileId, branch)!;
		RememberGiven(state);
		var existed = isRepeat && (ReadDraft(store, state) is not null || store.Branches(profileId).Find(branch) is var known && known!.State != known.From);
		if (draft is not null && !existed)
		{
			KeepDraft(state, draft, DateTime.UtcNow, HashOf(state.Text));
		}

		var serial = existed ? Sessions.Serial(state.Key) : Sessions.Count(state.Key);
		if (!existed)
		{
			TellList(Sessions, store, this, []);
		}

		return Reply(id, json =>
		{
			json.WriteString("branch", branch);
			json.WriteBoolean("existed", existed);
			json.WriteNumber("serial", serial);
			WriteProfiles(json);
		});
	}

	private string RenameBranch(JsonElement root, long? id)
	{
		var name = BranchName(root);
		return ChangeBranch(root, id, (profileId, branch) => store.RenameBranch(profileId, branch, name));
	}

	private string DeleteBranch(JsonElement root, long? id) => ChangeBranch(root, id, store.DeleteBranch);

	private string ChangeBranch(JsonElement root, long? id, Action<string, string> change)
	{
		var profileId = ProfileId(root);
		var branch = Text(root, "branch") ?? throw Invalid("The request needs the id of a branch.");
		lock (Sessions.Gate)
		{
			change(profileId, branch);
			TellList(Sessions, store, this, []);
			return Reply(id, WriteProfiles);
		}
	}

	/// <summary>What was done on a branch since it and another one were the same.</summary>
	private string CompareBranch(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		var branch = Text(root, "branch") ?? throw Invalid("The request needs the id of a branch.");
		var other = Text(root, "with") ?? throw Invalid("The request needs the branch to compare with.");
		lock (Sessions.Gate)
		{
			if (StateOf(store, profileId, branch) is not { } state)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			if (store.Branches(profileId).CommonVersion(branch, other, [..store.Versions(profileId).Select(static version => version.Version)]) is not { } common
			    || store.ReadVersion(profileId, StoredVersion.Parse(common)!) is not { } text)
			{
				return Error(id, "branch.unrelated", "The two branches have no state in common.");
			}

			// With the same library, or every device would be another one.
			var draft = ReadDraft(store, state)?.Document is { } edits ? Now(edits) : null;
			var applied = Now(state.Read());
			var theirs = draft ?? applied;
			var start = LibraryMove.Now(store, ProfileJson.Parse(text), store.Branches(profileId).Versions.GetValueOrDefault(common)?.Devices, KindsOf).Document with { Id = profileId };
			return Reply(id, json =>
			{
				json.WritePropertyName("base");
				json.WriteRawValue(ProfileJson.Write(start));
				json.WriteString("common", common);
				json.WritePropertyName("theirs");
				json.WriteRawValue(ProfileJson.Write(theirs));
				if (draft is not null)
				{
					// What the branch has without its edits, so that the page can say how much of it isn't applied.
					json.WritePropertyName("applied");
					json.WriteRawValue(ProfileJson.Write(applied));
				}

				json.WriteNumber("serial", Sessions.Serial(state.Key));
			});

			ProfileDocument Now(ProfileDocument document) => LibraryMove.Now(store, document, UsedDevices(state), KindsOf).Document;
		}
	}

	/// <summary>
	/// The user has decided about everything that <c>from</c> has, so the next comparison of the two starts here. The page
	/// says with <c>serial</c> what it had shown: what came later was never decided about.
	/// </summary>
	private string NoteMerge(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		var branch = Text(root, "branch") ?? throw Invalid("The request needs the id of a branch.");
		var other = Text(root, "from") ?? throw Invalid("The request needs the branch that was merged.");
		var serial = SerialOf(root) ?? throw Invalid("The request needs the serial that branch.compare gave.");
		if (branch == other)
		{
			throw Invalid("A branch can't be merged into itself.");
		}

		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (StateOf(store, profileId, branch) is not { } ours || StateOf(store, profileId, other) is not { } theirs)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			if (serial != Sessions.Serial(theirs.Key))
			{
				return Error(id, "branch.changed", "The other branch was changed just now. Look at it again.");
			}

			var from = KeepNow(theirs, static _ => true);
			var list = store.Branches(profileId);
			string[] versions = [..store.Versions(profileId).Select(static version => version.Version)];
			if (list.Tip(branch, versions) is { } tip && list.ComesFrom(tip, from.Version, versions))
			{
				// Nothing was done there since the last time.
				return Reply(id, static _ => { });
			}

			// Not a version that the other branch comes from, or each would come from the other. And one can only name one merge.
			var into = KeepNow(ours, version => list.BranchOf(version) == branch && list.Versions.GetValueOrDefault(version)?.MergedFrom is null
				&& !list.ComesFrom(from.Version, version, versions));
			store.NoteMerge(profileId, into, from);
			TellVersions(profileId, this);
			return Reply(id, static _ => { });
		}
	}

	/// <summary>The version that has what a branch is now, with its edits. It is made if there is none.</summary>
	/// <param name="fits">Whether the newest one can be it, if it has the same content.</param>
	private StoredVersion KeepNow(BranchState state, Func<string, bool> fits)
	{
		// As branch.compare shows it.
		var text = ReadDraft(store, state) is { } draft ? ProfileJson.Write(state.WithoutOwn(draft.Document)) + "\n" : state.Text;
		return NewestVersion(state) is { } newest && PlacesBetween(newest.Text, text) == 0 && fits(newest.Version.Version)
			? newest.Version
			: store.KeepVersion(state.ProfileId, state.Branch, text, null) ?? throw new NotSupportedException();
	}

	private static string BranchName(JsonElement root) =>
		Text(root, "name")?.Trim() is { Length: > 0 and <= MaxNameLength } name ? name : throw Invalid($"A branch needs a name of up to {MaxNameLength} characters.");

	private static ProfileDocument Document(JsonElement root, string property, string profileId) =>
		root.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.Object
			? ProfileJson.Parse(element.GetRawText()) with { Id = profileId }
			: throw Invalid($"The request needs a profile as {property}.");
}
