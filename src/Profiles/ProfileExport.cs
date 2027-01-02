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

	/// <summary>The same for the sounds that its steps play, see <see cref="ProfileSounds"/>.</summary>
	public ImmutableSortedDictionary<string, byte[]> Sounds { get; init; } = ImmutableSortedDictionary<string, byte[]>.Empty;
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

	/// <summary>The property with the sounds, in the same way.</summary>
	public const string SoundsKey = "sounds";

	/// <summary>A larger file isn't read. It has room for the pictures of many devices. The page says it as 64 MB.</summary>
	public const int MaxBytes = 64_000_000;

	/// <summary>The profile with all of its devices in full, and without what is only about this PC or this copy of it.</summary>
	/// <param name="profile">As it is stored, or as the editor has it.</param>
	/// <param name="library">The devices of its library. Null for a profile without one.</param>
	/// <param name="packages">The packages that it uses, in their versions, also those that all profiles have here.</param>
	public static ProfileDocument ForAnotherPc(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableArray<PackageDto> packages)
	{
		profile = MacroStepEdits.Change(FollowedDevices.Stored(profile), static step => step is StartProgramDto start ? WithoutUser(start) : step);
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

	/// <summary>A path into the folder of a user says who that is, and leads nowhere on another PC. There the user has to choose the program.</summary>
	private static StartProgramDto WithoutUser(StartProgramDto start) => start with
	{
		Program = IsOfUser(start.Program) ? start.Program[(start.Program.LastIndexOfAny(['\\', '/']) + 1)..] : start.Program,
		WorkingFolder = start.WorkingFolder is { } folder && IsOfUser(folder) ? null : start.WorkingFolder,
	};

	private static bool IsOfUser(string path) =>
		path.StartsWith("/home/", StringComparison.Ordinal) || path.Length > 9 && path[1] == ':' && path.AsSpan(3).StartsWith("Users", StringComparison.OrdinalIgnoreCase) && path[8] is '\\' or '/';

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
	/// <param name="pictures">By their names.</param>
	/// <param name="sounds">The same. Without both, the file is only the profile.</param>
	public static byte[] Write(string text, IReadOnlyDictionary<string, byte[]> pictures, IReadOnlyDictionary<string, byte[]>? sounds = null)
	{
		var profile = text.TrimEnd();
		if (pictures.Count == 0 && sounds is null or { Count: 0 })
		{
			return Encoding.UTF8.GetBytes(profile + "\n");
		}

		using var file = new MemoryStream();
		file.Write(Encoding.UTF8.GetBytes(profile[..^1].TrimEnd()));
		Add(PicturesKey, pictures);
		Add(SoundsKey, sounds);
		file.Write("\n}\n"u8);
		return file.ToArray();

		void Add(string key, IReadOnlyDictionary<string, byte[]>? files)
		{
			if (files is null or { Count: 0 })
			{
				return;
			}

			file.Write(Encoding.UTF8.GetBytes($",\n  \"{key}\": "));
			using var json = new Utf8JsonWriter(file);
			json.WriteStartObject();
			foreach (var (name, bytes) in files.OrderBy(static entry => entry.Key, StringComparer.Ordinal))
			{
				json.WriteBase64String(name, bytes);
			}

			json.WriteEndObject();
		}
	}

	/// <summary>
	/// Takes the pictures and sounds out of a file, which can come from anybody. What isn't the name of one, or is too large for one, is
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
			if (document.RootElement.ValueKind == JsonValueKind.Object && (Has(PicturesKey, out var givenPictures) | Has(SoundsKey, out var givenSounds)))
			{
				var text = Without(document.RootElement);
				return new()
				{
					Text = text,
					Pictures = FilesIn(givenPictures, DevicePictures.FileNamesIn(text).ToHashSet(StringComparer.Ordinal), DevicePictures.MaxBytes),
					Sounds = FilesIn(givenSounds, SoundsIn(text), ProfileSounds.MaxBytes),
				};
			}

			bool Has(string key, out JsonElement given) => document.RootElement.TryGetProperty(key, out given) && given.ValueKind == JsonValueKind.Object;
		}
		catch (JsonException)
		{
			// The import says what is wrong.
		}

		// By its mark, it can also be UTF-16.
		using var reader = new StreamReader(new MemoryStream(file.ToArray()), Encoding.UTF8);
		return new() { Text = reader.ReadToEnd(), Pictures = ImmutableSortedDictionary<string, byte[]>.Empty };
	}

	/// <summary>None for a text that is no profile. The import says what is wrong with it.</summary>
	private static HashSet<string> SoundsIn(string text)
	{
		try
		{
			return ProfileSounds.Of(ProfileJson.Parse(text)).ToHashSet(StringComparer.OrdinalIgnoreCase);
		}
		catch (ProfileException)
		{
			return [];
		}
	}

	private static ImmutableSortedDictionary<string, byte[]> FilesIn(JsonElement given, HashSet<string> named, int maxBytes)
	{
		var files = ImmutableSortedDictionary.CreateBuilder<string, byte[]>(StringComparer.Ordinal);
		if (given.ValueKind != JsonValueKind.Object)
		{
			return files.ToImmutable();
		}

		foreach (var file in given.EnumerateObject())
		{
			if (named.Contains(file.Name) && file.Value.ValueKind == JsonValueKind.String && file.Value.GetRawText().Length <= SizeInFile(maxBytes) + 2 && file.Value.TryGetBytesFromBase64(out var bytes))
			{
				files[file.Name] = bytes;
			}
		}

		return files.ToImmutable();
	}

	private static string Without(JsonElement root)
	{
		using var text = new MemoryStream();
		using (var json = new Utf8JsonWriter(text, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
		{
			json.WriteStartObject();
			foreach (var property in root.EnumerateObject().Where(static property => property.Name is not (PicturesKey or SoundsKey)))
			{
				property.WriteTo(json);
			}

			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
	}
}
