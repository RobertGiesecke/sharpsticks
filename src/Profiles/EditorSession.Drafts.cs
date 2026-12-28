using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SharpSticks.Profiles;

// Changes that aren't applied, kept so that they survive closing the page (library design, section 6c). There
// is one draft per profile: with two pages open, the last one that saves wins.
//TODO: one per branch, and the automatic versions that draft.save makes, once there are branches.
public sealed partial class EditorSession
{
	// The text each profile had when this page got it. Revisions can't tell what a draft was made on: they start
	// again with the app, and don't notice a file that was changed by hand.
	private readonly Dictionary<string, (int Revision, string Hash)> _Given = new(ProfileIds.Comparer);

	private void RememberGiven(string profileId, int revision, string text) => _Given[profileId] = (revision, HashOf(text));

	private static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

	private string SaveDraft(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (store.Read(profileId) is not { } stored)
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		if (!root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object
		    || !root.TryGetProperty("baseRevision", out var baseRevision) || !baseRevision.TryGetInt32(out var based))
		{
			return Error(id, "request.invalid", "draft.save needs a document and the revision it is based on.");
		}

		// It has to be readable, but may have errors: nothing runs a draft.
		var document = ProfileJson.Parse(element.GetRawText());
		if (!ProfileIds.Comparer.Equals(document.Id, profileId))
		{
			return Error(id, "profile.id", "The document is another profile than the one named.");
		}

		var json = ProfileJson.Write(document);
		if (json == Normalized(stored))
		{
			// Edited back by hand, or applied in the meantime.
			store.DeleteDraft(profileId);
			return Reply(id, static _ => { });
		}

		// Another page may have applied since. That doesn't stop the draft: it is then one of an older state.
		var hash = _Given.TryGetValue(profileId, out var given) && given.Revision == based ? given.Hash : string.Empty;
		var savedAt = DateTime.UtcNow;
		var buffer = new ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			writer.WriteString("savedAt", savedAt);
			writer.WriteString("base", hash);
			writer.WritePropertyName("document");
			writer.WriteRawValue(json);
			writer.WriteEndObject();
		}

		store.WriteDraft(profileId, Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n");
		return Reply(id, reply => reply.WriteString("savedAt", savedAt));
	}

	private string DiscardDraft(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (store.Read(profileId) is null)
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		store.DeleteDraft(profileId);
		return Reply(id, static _ => { });
	}

	/// <summary>
	/// <c>draft</c> in the answer to profile.get. Its <c>baseRevision</c> is the current one, or null if
	/// the draft was made on another state than the one that is stored now.
	/// </summary>
	private void WriteDraft(Utf8JsonWriter json, string profileId, int revision, string stored)
	{
		if (ReadDraft(profileId) is not { } draft)
		{
			return;
		}

		json.WriteStartObject("draft");
		if (draft.Base == HashOf(stored))
		{
			json.WriteNumber("baseRevision", revision);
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

	// A draft that can't be read must not keep the profile from opening. Its file stays until the next one is saved.
	private (DateTime SavedAt, string Base, ProfileDocument Document)? ReadDraft(string profileId)
	{
		try
		{
			if (store.ReadDraft(profileId) is not { } text)
			{
				return null;
			}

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

	private static string? Normalized(string stored)
	{
		try
		{
			return ProfileJson.Write(ProfileJson.Parse(stored));
		}
		catch (ProfileException)
		{
			// Broken by hand since the page got it. The draft may be the last good state.
			return null;
		}
	}
}
