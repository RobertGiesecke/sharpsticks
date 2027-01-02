namespace SharpSticks.InputAbstractions;

/// <summary>
/// Reads a file of another program and makes a profile of it. Offered under "Import…". The class is a record with
/// <see cref="DeriveConfigAttribute"/> and at least one <see cref="ImportsFilesAttribute"/>, and has no settings. Its
/// <see cref="System.ComponentModel.DisplayNameAttribute"/> is the name of the other program.
/// </summary>
/// <remarks>
/// It runs in a program of its own, which ends after one file. So it may take its time, and a crash harms nothing else. What goes in and
/// out is only data, so that an importer can also be a library with exported functions one day.
/// </remarks>
public interface IProfileImporter
{
	/// <summary>
	/// Called once for each file. Say what the user has to know with <see cref="ProfileImportResult.Refused"/>, such as a version that you
	/// can't read. The message of an exception is shown too, but as a mistake of the extension.
	/// </summary>
	ProfileImportResult Import(ProfileImportRequest request);
}

/// <summary>On an <see cref="IProfileImporter"/>: one kind of file that it reads. The app knows it without running the importer.</summary>
/// <param name="name">What the user calls such a file: "Joystick Gremlin profile".</param>
/// <param name="extensions">How its name ends, such as <c>.xml</c>. Upper and lower case are the same.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ImportsFilesAttribute(string name, params string[] extensions) : Attribute
{
	public string Name { get; } = name;
	public string[] Extensions { get; } = extensions;

	/// <summary>
	/// Where the files usually are. The app lists those that are there, but doesn't look into folders in them. Names between percent signs are
	/// variables of the system, and <c>~</c> is the folder of the user: <c>%USERPROFILE%\Joystick Gremlin</c>, <c>~/.config/other</c>.
	/// A folder that isn't there is left out.
	/// </summary>
	public string[] Folders { get; init; } = [];
}

/// <summary>A file to import.</summary>
public sealed record ProfileImportRequest
{
	/// <summary>The name of the file, without its folder.</summary>
	public required string FileName { get; init; }

	/// <summary>All of the file, as it is.</summary>
	public required ReadOnlyMemory<byte> Content { get; init; }

	/// <summary>The input devices that are connected to this PC now.</summary>
	public ImmutableArray<DeviceFacts> Devices { get; init; } = [];
}

/// <summary>What an <see cref="IProfileImporter"/> has made of a file: a profile, or a sentence.</summary>
public sealed record ProfileImportResult
{
	/// <summary>
	/// The profile as JSON in UTF-8, as the app stores it. SharpSticks.Profiles writes it from a <c>ProfileDocument</c>. What the other
	/// program has and the profile can't have belongs into it as "not imported", with the reason, so that nothing is lost without a word.
	/// What it has but does differently goes into the <c>Differences</c> of its <c>Origin</c>, as notes for the user. Empty if there is none.
	/// </summary>
	public ReadOnlyMemory<byte> Profile { get; init; }

	/// <summary>Why there is no profile, as a sentence for the user: "This is a profile of version 12, and only 9 and 14 can be read."</summary>
	public string? Problem { get; init; }

	/// <summary>
	/// The devices of the profile for which the app asks "Which device is …?". It doesn't ask if the profile has the
	/// <see cref="DeviceFacts.InstanceGuid"/> of a connected one, or if the user has answered before.
	/// </summary>
	public ImmutableArray<AskedDevice> Devices { get; init; } = [];

	/// <param name="profile">See <see cref="Profile"/>.</param>
	/// <param name="devices">See <see cref="Devices"/>.</param>
	public static ProfileImportResult Of(ReadOnlyMemory<byte> profile, params ImmutableArray<AskedDevice> devices) =>
		new() { Profile = profile, Devices = devices };

	/// <param name="problem">See <see cref="Problem"/>.</param>
	public static ProfileImportResult Refused(string problem) => new() { Problem = problem };
}

/// <summary>A device of an imported profile that only the user can find among those of this PC.</summary>
public sealed record AskedDevice
{
	/// <summary>Its key under <c>devices</c> in the profile. The name that the question has is the one it has there.</summary>
	public required string Alias { get; init; }

	/// <summary>
	/// By what the other program knows the device, such as its id there. The next file with the same one isn't asked about again. Null: the
	/// name that the device has in the profile.
	/// </summary>
	public string? Key { get; init; }

	/// <summary>The <see cref="DeviceFacts.InstanceGuid"/> of the one that it most likely is. It is chosen at first. Null if there is no good guess.</summary>
	public Guid? Suggested { get; init; }
}
