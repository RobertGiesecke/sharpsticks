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
	/// <returns>Null if there are none, or if they can't be found out. It never throws, because a version is kept anyway.</returns>
	ImmutableArray<PackageDto>? GlobalsOf(string json);

	/// <summary>All packages in the user's folder and those that the app has made, the newest version of each first.</summary>
	ImmutableArray<LocalPackage> Local();

	/// <summary>Copies a package into the user's folder.</summary>
	/// <param name="path">A .nupkg file on this PC.</param>
	/// <exception cref="ProfileException">It isn't one, or the folder has another one with this version.</exception>
	LocalPackage AddFile(string path);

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
