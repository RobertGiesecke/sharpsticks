using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SharpSticks.Profiles;

// What the user edits. Only what can't be the profile yet is kept as a draft next to it (EditorSession.Saving.cs), so
// that it survives closing the page. There is one draft per branch: two pages that show it are two views of that
// draft (EditorSession.Sync.cs).
public sealed partial class EditorSession
{
	// The text each branch had when this page got it. Revisions can't tell what a draft was made on: they start
	// again with the app. Only used under the gate of the sessions, because other pages change it too.
	private readonly Dictionary<string, (int Revision, string Hash)> _Given = new(ProfileIds.Comparer);

	private void RememberGiven(BranchState state) => _Given[state.Key] = (state.Revision, HashOf(state.Text));

	private static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

	private string SaveDraft(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (!root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object
		    || !root.TryGetProperty("baseRevision", out var baseRevision) || !baseRevision.TryGetInt32(out var based))
		{
			return Error(id, "request.invalid", "draft.save needs a document and the revision it is based on.");
		}

		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (StateOf(store, profileId, Text(root, "branch"), orLast: true) is not { } state)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			if (IsBehind(root, state))
			{
				return Behind(id);
			}

			// It has to be readable, but may have errors: it is only a draft then.
			var document = ProfileJson.Parse(element.GetRawText());
			if (!ProfileIds.Comparer.Equals(document.Id, profileId))
			{
				return Error(id, "profile.id", "The document is another profile than the one named.");
			}

			document = WithOwnStart(document);
			var json = ProfileJson.Write(document);
			var cause = Text(root, "cause");
			StoredVersion? kept = null;
			// While the file is broken, the store keeps the last good state by itself.
			if (!state.IsLost && !EditorMemory.IsAllThatChanged(ReadDraft(store, state)?.Document ?? state.Read(), document))
			{
				kept = KeepBefore(state, always: cause is VersionCause or TakeOverCause);
				if (kept is not null)
				{
					TellVersions(profileId, this);
				}

				Sessions.Saver?.NoteEdit(profileId, state.Branch);
			}

			if (json == Normalized(state))
			{
				// Edited back by hand, or applied in the meantime.
				var stays = DeleteDraft(state);
				return Reply(id, reply =>
				{
					reply.WriteNumber("serial", stays);
					WriteStored(reply, state, kept);
				});
			}

			var madeOn = _Given.TryGetValue(state.Key, out var given) && given.Revision == based ? given.Hash : string.Empty;
			var hasCode = WithCustomCode(document) is not null;
			if (madeOn == HashOf(state.Text) && IsSavedAtOnce(state) && !hasCode && !Check(document).HasErrors)
			{
				var (saved, now) = Store(state, document, cause == VersionCause ? VersionCause : SavedCause, this);
				return Reply(id, reply =>
				{
					reply.WriteNumber("serial", now);
					WriteStored(reply, saved, kept);
				});
			}

			// Another page may have applied since. That doesn't stop the draft: it is then one of an older state.
			var savedAt = DateTime.UtcNow;
			KeepDraft(state, document, savedAt, madeOn);
			var serial = TellDraft(state, json, savedAt, cause == VersionCause ? VersionCause : null);
			if (hasCode)
			{
				// Only its code can say whether it takes the settings, and that takes longer than a page should wait.
				Sessions.Saver?.SettleSoon(profileId);
			}

			return Reply(id, reply =>
			{
				reply.WriteString("savedAt", savedAt);
				reply.WriteNumber("serial", serial);
				WriteKept(reply, kept);
			});
		}
	}

	/// <summary>The edits are what is stored now, so they are based on that from now on.</summary>
	private static void WriteStored(Utf8JsonWriter json, BranchState state, StoredVersion? kept)
	{
		json.WriteBoolean("stored", true);
		json.WriteNumber("revision", state.Revision);
		WriteKept(json, kept);
	}

	/// <summary>The other pages hear of a new version with an event.</summary>
	private static void WriteKept(Utf8JsonWriter json, StoredVersion? kept)
	{
		if (kept is not null)
		{
			json.WriteString("version", kept.Version);
		}
	}

	/// <param name="hash">Of the text the draft was made on.</param>
	private void KeepDraft(BranchState state, ProfileDocument document, DateTime savedAt, string hash)
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			writer.WriteString("savedAt", savedAt);
			writer.WriteString("base", hash);
			writer.WritePropertyName("document");
			writer.WriteRawValue(ProfileJson.Write(state.WithoutOwn(document)));
			writer.WriteEndObject();
		}

		store.WriteDraft(state.ProfileId, state.Branch, Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n");
	}

	/// <remarks>
	/// With a <c>document</c> and a <c>name</c>, the edits are kept as a version first. A page sends them if undo won't have
	/// them afterwards. What it shows can be newer than the draft.
	/// </remarks>
	private string DiscardDraft(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		lock (Sessions.Gate)
		{
			if (StateOf(store, profileId, Text(root, "branch"), orLast: true) is not { } state)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			if (IsBehind(root, state))
			{
				return Behind(id);
			}

			StoredVersion? kept = null;
			if (root.TryGetProperty("document", out var element) && element.ValueKind == JsonValueKind.Object)
			{
				var edits = ProfileJson.Parse(element.GetRawText());
				var name = VersionName(root) ?? throw Invalid("The version needs a name.");
				if (!ProfileIds.Comparer.Equals(edits.Id, profileId))
				{
					return Error(id, "profile.id", "The document is another profile than the one named.");
				}

				if (ProfileJson.Write(edits) != Normalized(state))
				{
					// If that fails, the draft stays.
					kept = store.KeepVersion(profileId, state.Branch, ProfileJson.Write(state.WithoutOwn(edits)) + "\n", name);
					TellVersions(profileId, this);
				}
			}

			var serial = DeleteDraft(state);
			return Reply(id, reply =>
			{
				reply.WriteNumber("serial", serial);
				WriteKept(reply, kept);
			});
		}
	}

	/// <returns>The serial, which only changes if there was a draft.</returns>
	private long DeleteDraft(BranchState state)
	{
		if (store.ReadDraft(state.ProfileId, state.Branch) is null)
		{
			return Sessions.Serial(state.Key);
		}

		store.DeleteDraft(state.ProfileId, state.Branch);
		return TellDraft(state, null, default, null);
	}

	/// <summary>
	/// <c>draft</c> in the answer to profile.get. Its <c>baseRevision</c> is the current one, or null if
	/// the draft was made on another state than the one that is stored now.
	/// </summary>
	private static void WriteDraft(Utf8JsonWriter json, IProfileStore store, BranchState state)
	{
		if (ReadDraft(store, state) is not { } draft)
		{
			return;
		}

		json.WriteStartObject("draft");
		if (draft.Base == HashOf(state.Text))
		{
			json.WriteNumber("baseRevision", state.Revision);
		}
		else
		{
			json.WriteNull("baseRevision");
		}

		json.WriteString("savedAt", draft.SavedAt);
		json.WritePropertyName("document");
		json.WriteRawValue(ProfileJson.Write(draft.Document));
		json.WriteEndObject();
	}

	// A draft that can't be read must not keep the profile from opening. The store keeps it aside when the next one is saved.
	private static (DateTime SavedAt, string Base, ProfileDocument Document)? ReadDraft(IProfileStore store, BranchState state)
	{
		try
		{
			return store.ReadDraft(state.ProfileId, state.Branch) is { } text && ParseDraft(text, state.ProfileId) is { } draft ? draft with { Document = state.WithOwn(draft.Document) } : null;
		}
		catch (ProfileException)
		{
			return null;
		}
	}

	/// <returns>Null if it is damaged, or not one of this profile.</returns>
	internal static (DateTime SavedAt, string Base, ProfileDocument Document)? ParseDraft(string text, string profileId)
	{
		try
		{
			using var draft = JsonDocument.Parse(text);
			var root = draft.RootElement;
			if (root.ValueKind != JsonValueKind.Object
			    || !root.TryGetProperty("savedAt", out var savedAt) || savedAt.ValueKind != JsonValueKind.String || !savedAt.TryGetDateTime(out var time)
			    || !root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object)
			{
				return null;
			}

			var document = ProfileJson.Parse(element.GetRawText());
			return ProfileIds.Comparer.Equals(document.Id, profileId) ? (time, Text(root, "base") ?? string.Empty, document) : null;
		}
		catch (Exception exception) when (exception is ProfileException or JsonException)
		{
			return null;
		}
	}

	private static string? Normalized(BranchState state)
	{
		try
		{
			return ProfileJson.Write(state.Read());
		}
		catch (ProfileException)
		{
			// Broken by hand since the page got it. The draft may be the last good state.
			return null;
		}
	}
}
