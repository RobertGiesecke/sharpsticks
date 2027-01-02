using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>An exported profile that was read from a file.</summary>
public sealed record ProfileFile
{
	/// <summary>The profile alone, for <c>profile.import</c>. As it was given if it isn't JSON at all.</summary>
	public required string Text { get; init; }

	/// <summary>
	/// The pictures that came with it and that the profile names, by the name in the file. Nobody has checked yet that they are what
	/// their names say.
	/// </summary>
	public required ImmutableSortedDictionary<string, byte[]> Pictures { get; init; }
}

/// <summary>
/// A profile that goes to another PC, as one file: "A profile that leaves this PC takes its devices along in full"
/// (library design, section 4). Nothing in it says anything about this PC beyond the hardware that it is for.
/// </summary>
/// <remarks>
/// Without pictures, the file is a profile like any other, and an app from before can import it too. The pictures are in a property
/// that no profile has, at the end. So an app that doesn't know it refuses the file, and never stores megabytes in a profile.
/// </remarks>
public static class ProfileExport
{
	/// <summary>The property with the pictures: the bytes in Base64 by the name of the file, see <see cref="DevicePictures.IsFileName"/>.</summary>
	public const string PicturesKey = "pictures";

	/// <summary>A larger file isn't read. It has room for the pictures of many devices. The page says it as 64 MB.</summary>
	public const int MaxBytes = 64_000_000;

	/// <summary>The profile with all of its devices in full, and without what is only about this PC or this copy of it.</summary>
	/// <param name="profile">As it is stored, or as the editor has it.</param>
	/// <param name="library">The devices of its library. Null for a profile without one.</param>
	/// <param name="packages">The packages that it uses, in their versions, also those that all profiles have here.</param>
	public static ProfileDocument ForAnotherPc(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableArray<PackageDto> packages)
	{
		profile = FollowedDevices.Stored(profile);
		var devices = DeviceLibrary.Leave(profile, library).Devices ?? DeviceLibrary.NoDevices;
		if (library is not null)
		{
			// The library has lost it. What the profile knows of it goes along, so that its routes still have a device.
			foreach (var (alias, entry) in DeviceLibrary.Missing(library, profile.Devices))
			{
				devices = devices.SetItem(alias, entry with { Removed = null });
			}
		}

		return profile with
		{
			DeviceFile = null,
			Devices = devices.IsEmpty ? null : devices.ToImmutableSortedDictionary(static device => device.Key, static device => WithoutPlace(device.Value)),
			// Where it came from is over: a script that is imported there has nothing to do with this profile.
			Origin = null,
			Activation = profile.Activation is { Programs: { } programs } activation
				? activation with { Programs = [..programs.Select(static program => ProgramNames.IsValid(program) ? program : program[(program.LastIndexOfAny(['\\', '/']) + 1)..])] }
				: profile.Activation,
			Packages = packages.IsEmpty ? null : [..packages.Select(static package => package with { Follow = false, Global = false })],
			Ui = null,
		};
	}

	private static DeviceDto WithoutPlace(DeviceDto device) => device.Identities is not { } identities ? device : device with
	{
		Identities = identities.ToImmutableSortedDictionary(static identity => identity.Key, static identity => identity.Value with { EventPath = null, LastSeen = null }),
	};

	/// <summary>The files of all pictures that the devices of a profile have, each once.</summary>
	public static ImmutableArray<string> PicturesOf(ProfileDocument profile) =>
		[..(profile.Devices ?? DeviceLibrary.NoDevices).Values.SelectMany(static device => DevicePictures.Of(device)).Select(static picture => picture.File).Distinct(StringComparer.Ordinal)];

	/// <summary>How much a picture adds to the file.</summary>
	public static long SizeInFile(long bytes) => (bytes + 2) / 3 * 4;

	/// <summary>The whole file.</summary>
	/// <param name="text">The profile that <see cref="ForAnotherPc"/> gives.</param>
	/// <param name="pictures">By their names. Empty: the file is only the profile.</param>
	public static byte[] Write(string text, IReadOnlyDictionary<string, byte[]> pictures)
	{
		var profile = text.TrimEnd();
		if (pictures.Count == 0)
		{
			return Encoding.UTF8.GetBytes(profile + "\n");
		}

		using var file = new MemoryStream();
		file.Write(Encoding.UTF8.GetBytes(profile[..^1].TrimEnd()));
		file.Write(Encoding.UTF8.GetBytes($",\n  \"{PicturesKey}\": "));
		using (var json = new Utf8JsonWriter(file))
		{
			json.WriteStartObject();
			foreach (var (name, bytes) in pictures.OrderBy(static picture => picture.Key, StringComparer.Ordinal))
			{
				json.WriteBase64String(name, bytes);
			}

			json.WriteEndObject();
		}

		file.Write("\n}\n"u8);
		return file.ToArray();
	}

	/// <summary>
	/// Takes the pictures out of a file, which can come from anybody. What isn't a picture's name, or is too large for a picture, is
	/// left out, and so is one that the profile doesn't name.
	/// </summary>
	public static ProfileFile Read(ReadOnlyMemory<byte> file)
	{
		// Some editors put a mark at the start of a file, which is not JSON.
		if (file.Span.StartsWith(Encoding.UTF8.Preamble))
		{
			file = file[Encoding.UTF8.Preamble.Length..];
		}

		try
		{
			using var document = JsonDocument.Parse(file);
			if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(PicturesKey, out var given) && given.ValueKind == JsonValueKind.Object)
			{
				var text = Without(document.RootElement);
				var named = DevicePictures.FileNamesIn(text).ToHashSet(StringComparer.Ordinal);
				var pictures = ImmutableSortedDictionary.CreateBuilder<string, byte[]>(StringComparer.Ordinal);
				foreach (var picture in given.EnumerateObject())
				{
					if (named.Contains(picture.Name) && picture.Value.ValueKind == JsonValueKind.String && picture.Value.GetRawText().Length <= SizeInFile(DevicePictures.MaxBytes) + 2
					    && picture.Value.TryGetBytesFromBase64(out var bytes))
					{
						pictures[picture.Name] = bytes;
					}
				}

				return new() { Text = text, Pictures = pictures.ToImmutable() };
			}
		}
		catch (JsonException)
		{
			// The import says what is wrong.
		}

		// By its mark, it can also be UTF-16.
		using var reader = new StreamReader(new MemoryStream(file.ToArray()), Encoding.UTF8);
		return new() { Text = reader.ReadToEnd(), Pictures = ImmutableSortedDictionary<string, byte[]>.Empty };
	}

	private static string Without(JsonElement root)
	{
		using var text = new MemoryStream();
		using (var json = new Utf8JsonWriter(text, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
		{
			json.WriteStartObject();
			foreach (var property in root.EnumerateObject().Where(static property => property.Name != PicturesKey))
			{
				property.WriteTo(json);
			}

			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
	}
}
