using System.Text.Json;

namespace SharpSticks.Profiles;

// Branches of a profile (library design, section 6c). Each window shows one of them, which doesn't have to be the
// one that runs. What it shows is named in its requests.
//TODO: branch.create from a version, mergedFrom, and named versions.
public sealed partial class EditorSession
{
	/// <summary>What is stored on a branch, without its draft.</summary>
	/// <param name="Text">As it is in the file. A draft is compared with it.</param>
	/// <param name="Running">The profile as it runs, if that is another branch.</param>
	private sealed record BranchState(string ProfileId, string Branch, string Text, int Revision, ProfileDocument? Running)
	{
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
	/// <returns>Null if there is no such profile.</returns>
	/// <exception cref="ProfileException">There is no such branch, or it can't be read.</exception>
	private static BranchState? StateOf(IProfileStore store, string profileId, string? branch)
	{
		if (store.Read(profileId) is not { } running)
		{
			return null;
		}

		var list = store.Branches(profileId);
		if (branch is null || branch == list.Open)
		{
			return new(profileId, list.Open, running, store.Revision(profileId), null);
		}

		// Nothing can be applied on it without making it the one that runs, so its revision never changes.
		return store.ReadBranch(profileId, branch) is { } text
			? new(profileId, branch, text, 0, ProfileJson.Parse(running))
			: throw BranchList.Error("branch.unknown", "This branch was removed.");
	}

	private static void WriteBranches(Utf8JsonWriter json, BranchList list)
	{
		if (list.Branches.Length < 2)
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
		_ => null,
	};

	private string CreateBranch(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		var name = BranchName(root);
		var start = Document(root, "start", profileId);
		var document = Document(root, "document", profileId);
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (StateOf(store, profileId, Text(root, "branch")) is not { } source)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			var branch = store.CreateBranch(profileId, source.Branch, name, ProfileJson.Write(source.WithoutOwn(start)) + "\n");
			var state = StateOf(store, profileId, branch)!;
			RememberGiven(state);
			KeepDraft(state, document, DateTime.UtcNow, HashOf(state.Text));
			var serial = Sessions.Count(state.Key);
			TellList(Sessions, store, this, []);
			return Reply(id, json =>
			{
				json.WriteString("branch", branch);
				json.WriteNumber("serial", serial);
				WriteProfiles(json);
			});
		}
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

			var theirs = ReadDraft(store, state)?.Document ?? state.Read();
			var start = ProfileJson.Parse(text) with { Id = profileId };
			return Reply(id, json =>
			{
				json.WritePropertyName("base");
				json.WriteRawValue(ProfileJson.Write(start));
				json.WritePropertyName("theirs");
				json.WriteRawValue(ProfileJson.Write(theirs));
			});
		}
	}

	private static string BranchName(JsonElement root) =>
		Text(root, "name")?.Trim() is { Length: > 0 and <= MaxNameLength } name ? name : throw Invalid($"A branch needs a name of up to {MaxNameLength} characters.");

	private static ProfileDocument Document(JsonElement root, string property, string profileId) =>
		root.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.Object
			? ProfileJson.Parse(element.GetRawText()) with { Id = profileId }
			: throw Invalid($"The request needs a profile as {property}.");
}
