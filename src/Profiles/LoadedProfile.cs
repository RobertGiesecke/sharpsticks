namespace SharpSticks.Profiles;

/// <summary>A profile together with the devices it uses, from its own file or a shared one.</summary>
public sealed record LoadedProfile
{
	public required ProfileDocument Document { get; init; }
	public required ImmutableSortedDictionary<string, DeviceDto> Devices { get; init; }

	public string Name => string.IsNullOrWhiteSpace(Document.Name) ? Document.Id : Document.Name;

	/// <exception cref="ProfileException">A file can't be read.</exception>
	public static LoadedProfile Load(string path)
	{
		var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
		return FromDocument(ProfileJson.Parse(ReadFile(path, string.Empty)), name =>
			ProfileJson.ParseDevices(ReadFile(Path.Combine(folder, name), "deviceFile")));
	}

	public static LoadedProfile FromDocument(ProfileDocument document,
		Func<string, DeviceFileDocument>? readDeviceFile = null)
	{
		if (document.DeviceFile is not { } deviceFile)
		{
			return new() { Document = document, Devices = document.Devices ?? NoDevices };
		}

		// The name can come from the browser, so it must not lead out of the profile folder.
		if (!IsPlainFileName(deviceFile))
		{
			throw Problem("device-file.name", "The device file is a file name in the profile folder, without a path.");
		}

		if (document.Devices is not null)
		{
			throw Problem("device-file.both", "A profile has its own devices or a device file, not both.");
		}

		if (readDeviceFile is null)
		{
			throw Problem("device-file.missing", $"The device file '{deviceFile}' is not available.");
		}

		return new() { Document = document, Devices = readDeviceFile(deviceFile).Devices ?? NoDevices };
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
