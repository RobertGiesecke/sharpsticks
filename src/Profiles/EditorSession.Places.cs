using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>Where the user was in a profile when they worked on it last.</summary>
/// <param name="Place">As the editor's page writes it into its address: the tab, the mode, the selection, and the branch if it isn't the one that runs.</param>
public sealed record LastPlace(string ProfileId, string Place)
{
	/// <summary>A place has a few ids in it. Longer texts are nothing the page would write.</summary>
	public const int MaxLength = 2000;

	/// <summary>So many profiles are remembered, in case the newer ones are deleted.</summary>
	public const int MaxCount = 20;

	/// <summary>The list with this one first, and only once for each profile.</summary>
	public ImmutableArray<LastPlace> Before(ImmutableArray<LastPlace> others) =>
		[this, ..others.Where(other => !ProfileIds.Comparer.Equals(other.ProfileId, ProfileId)).Take(MaxCount - 1)];

	public static string Write(ImmutableArray<LastPlace> places)
	{
		using var stream = new MemoryStream();
		using (var json = new Utf8JsonWriter(stream))
		{
			json.WriteStartObject();
			Write(json, places);
			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}

	internal static void Write(Utf8JsonWriter json, IEnumerable<LastPlace> places)
	{
		json.WriteStartArray("last");
		foreach (var place in places)
		{
			json.WriteStartObject();
			json.WriteString("profile", place.ProfileId);
			json.WriteString("place", place.Place);
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	/// <summary>Newest first. Empty if the text is not from <see cref="Write(ImmutableArray{LastPlace})"/>: this is not worth an error.</summary>
	public static ImmutableArray<LastPlace> Read(string text)
	{
		try
		{
			using var document = JsonDocument.Parse(text);
			return Read(document.RootElement);
		}
		catch (JsonException)
		{
			return [];
		}
	}

	/// <summary>Newest first, from the answer to hello or profiles.get.</summary>
	public static ImmutableArray<LastPlace> Read(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("last", out var list) || list.ValueKind != JsonValueKind.Array)
		{
			return [];
		}

		return
		[
			..list.EnumerateArray().Select(static entry => TextOf(entry, "profile") is { } profile && TextOf(entry, "place") is { } place ? new LastPlace(profile, place) : null)
				.OfType<LastPlace>(),
		];

		static string? TextOf(JsonElement entry, string name) =>
			entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
	}
}

// Where the user was last. The app keeps it, so that it holds in every browser.
public sealed partial class EditorSession
{
	private string? Places(string type, JsonElement root, long? id)
	{
		if (type != "place.save")
		{
			return null;
		}

		var profileId = ProfileId(root);
		if (Text(root, "place") is not { Length: <= LastPlace.MaxLength } place)
		{
			return Error(id, "request.invalid", "A place is a short text.");
		}

		if (!store.List().Any(profile => ProfileIds.Comparer.Equals(profile.Id, profileId)))
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		store.KeepPlace(new(profileId, place));
		return Reply(id, static _ => { });
	}

	/// <summary>Only of profiles that still exist, so the first one is where to go on. One that can't be opened exists too.</summary>
	private static void WriteLastPlaces(Utf8JsonWriter json, IProfileStore store, ImmutableArray<StoredProfile> profiles)
	{
		var known = profiles.Select(static profile => profile.Id).Concat(store.Unreadable().Select(static file => file.Id)).ToHashSet(ProfileIds.Comparer);
		LastPlace.Write(json, store.LastPlaces().Where(place => known.Contains(place.ProfileId)));
	}
}
