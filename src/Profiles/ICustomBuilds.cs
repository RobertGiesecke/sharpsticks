using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>
/// Builds the user's own code and extension packages into programs, and asks those programs about the
/// custom types in them. The app itself can't load that code.
/// </summary>
/// <remarks>
/// All code comes in packages. Each profile gets a program with those in its list, in exactly the versions that
/// the list names, and with those that the user gives to all profiles. Saved files are built and packed in the
/// background as a new version. An entry with <see cref="PackageDto.Follow"/> gets that version only with
/// <see cref="ReloadAsync"/>, unless the one it names isn't there: then the newest is used by itself, and
/// <see cref="CustomBuildState.Moved"/> says so.
/// </remarks>
public interface ICustomBuilds
{
	/// <summary>A build started, succeeded or failed, or another one was loaded. Raised on any thread.</summary>
	event Action<CustomBuildReport>? Changed;

	/// <summary>The packages on this PC. Null if they can't be changed from here.</summary>
	IExtensionPackages? Packages => null;

	/// <summary>The code wrote a line to the console, and not for an open modifier. Raised on any thread.</summary>
	event Action<CustomOutput>? Wrote;

	/// <summary>
	/// What is known right now. Starts the build if there is code for this profile and it isn't built yet,
	/// whether the profile uses it or not.
	/// </summary>
	/// <param name="profile">Its packages are built in.</param>
	/// <param name="retry">Also tries again what failed before, unless the code itself has errors.</param>
	CustomBuildState Get(LoadedProfile profile, bool retry = false);

	/// <summary>As <see cref="Get"/>, but waits until a build is loaded. Doesn't wait for a newer one.</summary>
	/// <exception cref="ProfileException">The first build failed. The code is <see cref="CustomBuildReport.FailedCode"/>.</exception>
	Task<CustomBuildState> BuildAsync(LoadedProfile profile, CancellationToken cancellation);

	/// <summary>
	/// Loads the newest build of the packages that the profile follows, and waits for it if it is under way. The
	/// open modifiers with this code are made again from their last settings, without their state. A profile that
	/// runs isn't touched. The caller stores <see cref="CustomBuildState.Moved"/> in the profile.
	/// </summary>
	/// <param name="profile">The profile.</param>
	/// <param name="cancellation">Gives up while nothing has changed yet.</param>
	/// <param name="branch">Its branch. The others keep their versions, and so do the modifiers that were opened for them. Null for all.</param>
	/// <exception cref="ProfileException">That build failed or doesn't start. What was loaded stays in use then.</exception>
	Task<CustomBuildState> ReloadAsync(LoadedProfile profile, CancellationToken cancellation, string? branch = null);

	/// <summary>Checks the profile where its code is, which also finds what only the code refuses. Waits for the first build.</summary>
	/// <exception cref="ProfileException">The build failed, or the code hangs or crashes.</exception>
	Task<ImmutableArray<ProfileProblem>> ValidateAsync(LoadedProfile profile, CancellationToken cancellation);

	/// <summary>Asks the code how the tiles of a grid look, or a single value. Waits for the first build.</summary>
	/// <param name="profile">Only its packages count.</param>
	/// <param name="question">What is asked.</param>
	/// <param name="cancellation">Gives up, for example because there is a newer question.</param>
	/// <exception cref="ProfileException">The build failed, or the code hangs or crashes.</exception>
	Task<GridAnswer> PreviewAsync(LoadedProfile profile, GridQuestion question, CancellationToken cancellation);

	/// <summary>Asks the code what it offers for each of these devices, see <see cref="OfferedForAttribute"/>. Waits for the first build.</summary>
	/// <param name="profile">Only its packages count.</param>
	/// <param name="devices">By alias.</param>
	/// <param name="cancellation">Gives up, for example because there is a newer question.</param>
	/// <returns>As <see cref="CustomEntries.WriteFor"/> writes it.</returns>
	/// <exception cref="ProfileException">The build failed, or the code hangs or crashes.</exception>
	Task<JsonElement> EntriesAsync(LoadedProfile profile, ImmutableSortedDictionary<string, DeviceDescription> devices, CancellationToken cancellation);

	/// <summary>
	/// Makes a modifier, computed input or macro step where its code is, and keeps it. Waits for the first build. If
	/// its own code throws, it is there with a <see cref="IOpenModifier.Failure"/>.
	/// </summary>
	/// <param name="prepared">From one of the methods of <see cref="ModifierSimulator"/> that prepare a part.</param>
	/// <param name="listener">Hears of it until it is closed.</param>
	/// <param name="cancellation">Gives up.</param>
	/// <exception cref="ProfileException">The modifier has errors, the build failed, or the program doesn't start.</exception>
	Task<IOpenModifier> OpenAsync(LoadedProfile prepared, ModifierListener listener, CancellationToken cancellation);

	/// <summary>The importers in a package, which is built for that. The user has allowed it.</summary>
	/// <exception cref="ProfileException">The build failed.</exception>
	Task<ImmutableArray<CustomSchema>> ImportersAsync(PackageDto package, CancellationToken cancellation) => Task.FromResult(ImmutableArray<CustomSchema>.Empty);

	/// <summary>
	/// Has an importer read a file, in a program of its own that ends after that. Builds its package first, and only that one.
	/// </summary>
	/// <param name="package">The package of the importer.</param>
	/// <param name="type">Which one of it. Null: the one that takes a file with this name.</param>
	/// <param name="request">The file.</param>
	/// <param name="began">It is built and begins to read.</param>
	/// <param name="cancellation">Ends the program.</param>
	/// <exception cref="ProfileException">
	/// The build failed, the user hasn't allowed the package yet, or the code throws, crashes, or takes longer than two minutes.
	/// </exception>
	Task<ProfileImportResult> ImportAsync(PackageDto package, string? type, ProfileImportRequest request, Action? began, CancellationToken cancellation) =>
		throw new ProfileException(new ProfileProblem
		{
			Severity = ProblemSeverity.Error, Code = ImporterCode.UnavailableCode, Path = string.Empty, Message = "Files of other programs can’t be imported here.",
		});

	/// <summary>
	/// From now on, a change of the code builds it again, and <see cref="Changed"/> tells this follower, until
	/// <see cref="Unfollow"/>. Replaces the profile that it followed before.
	/// </summary>
	void Follow(object follower, LoadedProfile profile);

	void Unfollow(object follower);

	/// <summary>The version of a package that the user has allowed last, to say so when a newer one is asked about. Null if there is none.</summary>
	string? AllowedVersionOf(string packageId) => null;

	/// <summary>
	/// The user agrees that these packages run on this PC. Without that, nothing is built with them. One with the
	/// version <see cref="CustomBuildState.SourceVersion"/> is a folder with code that the app hasn't created.
	/// </summary>
	/// <exception cref="ProfileException">It can't be stored, or a name isn't one of a package.</exception>
	void Agree(ImmutableArray<PackageDto> packages);
}

public enum CustomBuildStatus
{
	/// <summary>There is no code for this profile.</summary>
	None,
	Building,
	Ok,
	Failed,
}

public sealed record CustomBuildState
{
	/// <summary>In <see cref="PackagesToAgree"/>, in place of a version: all that is built from the folder.</summary>
	public const string SourceVersion = "source";

	public static CustomBuildState None { get; } = new() { Status = CustomBuildStatus.None };

	/// <summary>
	/// Whether the code can be used: <see cref="CustomBuildStatus.Ok"/> from the first loaded build on, whatever
	/// becomes of later ones.
	/// </summary>
	public required CustomBuildStatus Status { get; init; }

	/// <summary>
	/// How far the build of files that were saved since is. <see cref="CustomBuildStatus.Ok"/> if it waits to be
	/// loaded. Null if the loaded build is the newest, and before there is one.
	/// </summary>
	public CustomBuildStatus? Newer { get; init; }

	/// <summary>A newer build waits to be loaded.</summary>
	public bool IsStale => Newer == CustomBuildStatus.Ok;

	public CustomBuildVersion? Loaded { get; init; }

	/// <summary>The newest build that worked. Can be <see cref="Loaded"/>.</summary>
	public CustomBuildVersion? Built { get; init; }

	/// <summary>The descriptions from the loaded build.</summary>
	public CustomKinds Kinds { get; init; } = CustomKinds.Empty;

	/// <summary>Those of the newest build.</summary>
	public ImmutableArray<CustomBuildError> Errors { get; init; } = [];

	/// <summary>These stop the build until <see cref="ICustomBuilds.Agree"/>.</summary>
	public ImmutableArray<PackageDto> PackagesToAgree { get; init; } = [];

	/// <summary>
	/// Entries of the profile that are in use in another version than the profile names. They belong into the
	/// profile, so that it always says what it ran with.
	/// </summary>
	public ImmutableArray<PackageDto> Moved { get; init; } = [];

	/// <summary>
	/// The entries that <see cref="Moved"/> takes the place of, as they were when this was worked out. Whoever stores
	/// that later leaves an entry alone that is another one by then. Empty after a reload, which the user has asked for.
	/// </summary>
	public ImmutableArray<PackageDto> MovedFrom { get; init; } = [];

	/// <summary>
	/// Versions that a restored state of the profile ran with, but that aren't on this PC anymore. The current ones of
	/// the packages for all profiles are used instead, and the user should know that.
	/// </summary>
	public ImmutableArray<PackageDto> Replaced { get; init; } = [];
}

/// <summary>A build that worked.</summary>
public sealed record CustomBuildVersion
{
	/// <summary>The same code has the same one.</summary>
	public required string Id { get; init; }

	public required DateTimeOffset BuiltAt { get; init; }

	/// <summary>Null for one that isn't loaded.</summary>
	public DateTimeOffset? LoadedAt { get; init; }

	/// <summary>What is in it. Not compared: the id already stands for it.</summary>
	public ImmutableArray<PackageDto> Packages { get; init; } = [];

	public bool Equals(CustomBuildVersion? other) =>
		other is not null && Id == other.Id && BuiltAt == other.BuiltAt && LoadedAt == other.LoadedAt;

	public override int GetHashCode() => HashCode.Combine(Id, BuiltAt, LoadedAt);
}

/// <summary>A line that the user's code wrote to the console.</summary>
public sealed record CustomOutput
{
	/// <summary>All profiles with this code.</summary>
	public required ImmutableArray<string> ProfileIds { get; init; }

	public required string Text { get; init; }
}

public sealed record CustomBuildReport
{
	/// <summary>The code of the problem if something needs a build that failed.</summary>
	public const string FailedCode = "custom.build";

	/// <summary>
	/// Whom it is about: two windows can show branches of one profile with other versions in them. Null for a
	/// profile that somebody only asked about.
	/// </summary>
	public object? Follower { get; init; }

	public required string ProfileId { get; init; }
	public required CustomBuildState State { get; init; }
}

public sealed record CustomBuildError
{
	/// <summary>A package can't be had. The message starts with its name and its version.</summary>
	public const string MissingCode = "package.missing";

	/// <summary>Relative to the folder of the user's code, with slashes. Null if the error has no place.</summary>
	public string? File { get; init; }

	/// <summary>Starts at 1.</summary>
	public int? Line { get; init; }

	public int? Column { get; init; }
	public required string Code { get; init; }
	public required string Message { get; init; }

	public override string ToString() =>
		File is null ? Message : Line is null ? $"{File}: {Message}" : $"{File}, line {Line}: {Message}";
}

/// <summary>Whether a profile needs code that isn't in the app.</summary>
public static class CustomCodeNeed
{
	/// <summary>
	/// A route, curve or macro has a modifier, step or output that is written in C#, or there is a computed source that is. All
	/// other profiles run in the app's own program, also those with states from <see cref="BuiltInSources"/>. Also one that only lists a package: its code would do nothing
	/// there, so it isn't run, and the user doesn't have to agree to it for an Apply.
	/// </summary>
	public static bool UsesCustomTypes(LoadedProfile profile) =>
		// The validator visits every place that can have one, also inside curves and macros.
		ProfileValidator.Validate(profile).Any(static problem =>
			ProfileValidator.IsUnknownType(problem) || problem.Code == ProfileValidator.UnknownPackage);

	/// <summary>The profile without packages that only what runs beside it needs, and without that. Null if it has no such package.</summary>
	/// <param name="profile">The profile.</param>
	/// <param name="canLeaveOut">Asked for each of them.</param>
	internal static LoadedProfile? WithoutCompanions(LoadedProfile profile, Func<string, bool> canLeaveOut)
	{
		var document = profile.Document;
		string[] found =
		[
			..document.Companions.OrEmpty().Where(static companion => companion.Off != true).Select(static companion => companion.Package).OfType<string>()
				.Distinct(ProfileIds.Comparer).Where(id => document.Packages.OrEmpty().Any(package => package.Is(id)) && canLeaveOut(id)),
		];
		if (found.Length == 0)
		{
			return null;
		}

		ProfileProblem[] others = [..ProfileValidator.Validate(profile with { Document = document with { Companions = null } }).Where(ProfileValidator.IsUnknownType)];
		// A type that doesn't name its package could be from one of them. Then starting says that the type isn't there.
		string[] left = [..found.Where(id => !Array.Exists(others, problem => ProfileValidator.IsUnknownTypeOf(problem, id)))];
		return left.Length == 0 ? null : profile with
		{
			Document = document with
			{
				Companions = [..document.Companions.OrEmpty().Where(companion => companion.Package is not { } package || !left.Contains(package, ProfileIds.Comparer))],
				Packages = [..document.Packages.OrEmpty().Where(package => !left.Contains(package.Id, ProfileIds.Comparer))],
			},
		};
	}
}
