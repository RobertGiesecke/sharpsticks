namespace SharpSticks.Profiles;

/// <summary>A profile together with the devices it uses: its own, or those of the library with what the profile has otherwise.</summary>
public sealed record LoadedProfile
{
	public required ProfileDocument Document { get; init; }

	/// <summary>As they are in effect. <see cref="ProfileDocument.Devices"/> can be only what differs from the library.</summary>
	public required ImmutableSortedDictionary<string, DeviceDto> Devices { get; init; }

	/// <summary>Devices that this profile has nothing to do with, as far as they can be recognized: they are not in <see cref="Devices"/>.</summary>
	public ImmutableSortedDictionary<string, DeviceDto> Ignored { get; init; } = NoDevices;

	/// <summary>Devices of the library that are neither in the profile nor ignored. They can be added.</summary>
	public ImmutableSortedDictionary<string, DeviceDto> Offered { get; init; } = NoDevices;

	/// <summary>See <see cref="DeviceLibrary.Missing"/>.</summary>
	public ImmutableSortedDictionary<string, DeviceDto> Missing { get; init; } = NoDevices;

	/// <summary>The connections it can use. Null: those of this PC. They are only read when something in the profile has one.</summary>
	public StoredConnections? Connections { get; init; }

	/// <summary>What the user has set for all profiles. Null: nobody has asked, and only what the profile itself says counts. See <see cref="DefaultsFile.WithThisPc"/>.</summary>
	public StoredDefaults? DefaultsOfThisPc { get; init; }

	/// <summary>Where the sounds are that it names, see <see cref="ProfileSounds"/>. Null: beside the program.</summary>
	public string? SoundFolder { get; init; }

	public string Name => string.IsNullOrWhiteSpace(Document.Name) ? Document.Id : Document.Name;

	/// <param name="path">The profile's file.</param>
	/// <param name="folder">Where its device file is. Null if it is beside the profile.</param>
	/// <exception cref="ProfileException">A file can't be read.</exception>
	public static LoadedProfile Load(string path, string? folder = null)
	{
		folder ??= Path.GetDirectoryName(Path.GetFullPath(path))!;
		return FromDocument(ProfileJson.Parse(ReadFile(path, string.Empty)), name =>
			ProfileJson.ParseDevices(ReadFile(Path.Combine(folder, name), "deviceFile"))) with { SoundFolder = Path.Combine(folder, ProfileSounds.Folder) };
	}

	public static LoadedProfile FromDocument(ProfileDocument document,
		Func<string, DeviceFileDocument>? readDeviceFile = null)
	{
		if (document.DeviceFile is not { } deviceFile)
		{
			return new() { Document = document, Devices = DeviceLibrary.WithoutIgnored(document.Devices), Ignored = DeviceLibrary.Ignored(null, document.Devices) };
		}

		// The name can come from the browser, so it must not lead out of the profile folder.
		if (!IsPlainFileName(deviceFile))
		{
			throw Problem("device-file.name", "The device file is a file name in the profile folder, without a path.");
		}

		if (readDeviceFile is null)
		{
			throw Problem("device-file.missing", $"The device file '{deviceFile}' is not available.");
		}

		var library = readDeviceFile(deviceFile).Devices ?? NoDevices;
		return new()
		{
			Document = document,
			Devices = DeviceLibrary.Whole(library, document.Devices),
			Ignored = DeviceLibrary.Ignored(library, document.Devices),
			Offered = DeviceLibrary.Offered(library, document.Devices),
			Missing = DeviceLibrary.Missing(library, document.Devices),
		};
	}

	private static readonly ImmutableSortedDictionary<string, DeviceDto> NoDevices =
		ImmutableSortedDictionary<string, DeviceDto>.Empty;

	/// <summary>Whether the name can't lead out of the folder it is used in.</summary>
	public static bool IsPlainFileName(string name) =>
		name.Length > 0 && name is not ("." or "..") && name.AsSpan().IndexOfAny("/\\:") < 0;

	private static string ReadFile(string path, string problemPath)
	{
		try
		{
			return SafeRead.Text(path);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error,
				Code = "file.read",
				Path = problemPath,
				Message = exception.Message,
			});
		}
	}

	private static ProfileException Problem(string code, string message) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error,
		Code = code,
		Path = "deviceFile",
		Message = message,
	});
}
