namespace SharpSticks.Profiles;

/// <summary>
/// The extensions on this PC: the packages that the app makes of the user's own code, and those in the user's
/// package folder. Which of them a profile uses is in its <see cref="ProfileDocument.Packages"/>.
/// </summary>
public interface IExtensionPackages
{
	/// <summary>What every profile gets. An entry of the profile for the same package wins.</summary>
	/// <exception cref="ProfileException">The list can't be read.</exception>
	ImmutableArray<PackageDto> Global { get; }

	/// <param name="change">Gets the list as it is now.</param>
	/// <exception cref="ProfileException">The list can't be stored.</exception>
	void ChangeGlobal(Func<ImmutableArray<PackageDto>, ImmutableArray<PackageDto>> change);

	/// <summary>
	/// The packages for all profiles that this one uses, in their exact versions, each marked with
	/// <see cref="PackageDto.Global"/>. For the record of a kept version, whose document doesn't name them.
	/// </summary>
	/// <param name="json">The text of the profile.</param>
	/// <returns>
	/// Null if they can't be found out, or if there are none and the profile has no custom type either. It never throws, because a
	/// version is kept anyway.
	/// </returns>
	ImmutableArray<PackageDto>? GlobalsOf(string json);

	/// <summary>All packages in the user's folder and those that the app has made, the newest version of each first.</summary>
	ImmutableArray<LocalPackage> Local();

	/// <summary>
	/// The custom types in a package file on this PC, read without running any of its code. So it works for one that the
	/// user hasn't allowed too.
	/// </summary>
	/// <returns>Null if the file doesn't say, for example because an older SharpSticks has made it.</returns>
	ImmutableArray<CustomSchema>? OffersOf(string id, string version);

	/// <summary>What a package file on this PC says about itself. Read without running any of its code.</summary>
	/// <returns>Null if the file isn't here, can't be read, for example because it is still being copied, or is another package than its name says.</returns>
	PackageAbout? AboutOf(string id, string version);

	/// <summary>This version is known to be from nuget.org, so its id is no secret there. False for one that is in a folder of the user.</summary>
	bool IsFromFeed(string id, string version);

	/// <summary>The version of SharpSticks that extensions are built with here.</summary>
	string Library { get; }

	/// <summary>Whether a version comes after another one, in NuGet's order.</summary>
	bool IsNewer(string version, string than);

	/// <summary>Whether the app that made this version did it after a change of the code. Such a version is on no feed.</summary>
	bool IsDebug(string version);

	/// <summary>The user has let this version run on this PC, or it was made here.</summary>
	bool IsAllowed(string id, string version);

	/// <summary>Which package a file is, by what is in it. Takes nothing.</summary>
	/// <param name="path">A .nupkg file on this PC.</param>
	/// <param name="name">What the user calls the file, for what is said of it. Null if the path has that name.</param>
	/// <exception cref="ProfileException">It isn't one.</exception>
	PackageDto ReadFile(string path, string? name = null);

	/// <summary>Copies a package into the user's folder.</summary>
	/// <param name="path">A .nupkg file on this PC.</param>
	/// <param name="name">As for <see cref="ReadFile"/>.</param>
	/// <exception cref="ProfileException">It isn't one, or the folder has another one with this version.</exception>
	LocalPackage AddFile(string path, string? name = null);

	/// <summary>How the user's code with this id is doing. Null if there is none. Starts nothing.</summary>
	ExtensionSource? Source(string id);

	/// <summary>Builds and packs the user's code if it has changed.</summary>
	/// <returns>The newest version of it.</returns>
	/// <exception cref="ProfileException">There is no such code, or it doesn't build.</exception>
	Task<string> BuildAsync(string id, CancellationToken cancellation);

	/// <summary>Packs the user's code in the version that its project has, into the user's folder.</summary>
	/// <returns>That version.</returns>
	/// <exception cref="ProfileException">It doesn't build, or this version was packed before.</exception>
	Task<string> PackAsync(string id, CancellationToken cancellation);

	/// <summary>The script that a package was made of. Null if it wasn't made of one here.</summary>
	PackedScript? ScriptOf(string id);

	/// <summary>
	/// A script that a package was made of has changed or is gone, or is back, or there is another file in a folder with packages.
	/// Raised on any thread, while somebody follows a profile.
	/// </summary>
	event Action? PackageFilesChanged;

	/// <summary>Why this script can't be the extension with this id, in words for the user. Null if it can.</summary>
	string? WhyNotScript(string id, string path);

	/// <summary>
	/// Makes a package of a .cs file with nothing but classes, in a new version unless it is unchanged. The package may
	/// run on this PC then: whoever calls this has asked the user, because the build already runs code of the script.
	/// </summary>
	/// <param name="id">Of the package.</param>
	/// <param name="path">The file. Null for the one that the package was made of before.</param>
	/// <param name="cancellation">Leaves nothing half-finished behind.</param>
	/// <returns>The version.</returns>
	/// <exception cref="ProfileException">It can't be packed.</exception>
	Task<string> PackScriptAsync(string id, string? path, CancellationToken cancellation);
}

/// <summary>A .cs file that a package was made of.</summary>
public sealed record PackedScript
{
	public required string Path { get; init; }

	/// <summary>Always <see cref="ScriptState.Same"/> for a copy.</summary>
	public ScriptState State { get; init; }

	/// <summary>The user has taken the code over, so the script is no longer looked at.</summary>
	public bool IsCopy { get; init; }
}

public enum ScriptState
{
	/// <summary>As it was packed.</summary>
	Same,
	Changed,

	/// <summary>It is gone or can't be read. The package still works.</summary>
	Missing,
}

/// <summary>A package file on this PC.</summary>
public sealed record LocalPackage
{
	public required string Id { get; init; }
	public required string Version { get; init; }
	public required DateTimeOffset At { get; init; }

	/// <summary>The app has made it after a change of the code. The others are releases.</summary>
	public bool IsDebug { get; init; }
}

/// <summary>The user's own code for one package.</summary>
public sealed record ExtensionSource
{
	public required string Id { get; init; }

	/// <summary>The version that the project has, for a release.</summary>
	public required string ProjectVersion { get; init; }

	/// <summary>The newest debug version. Null before the first good build.</summary>
	public string? Newest { get; init; }

	/// <summary>Of the code as it is now. Null while the user hasn't allowed it to be built.</summary>
	public CustomBuildStatus? Status { get; init; }

	public ImmutableArray<CustomBuildError> Errors { get; init; } = [];
}
