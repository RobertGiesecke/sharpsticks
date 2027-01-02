using System.Text.Json.Serialization;

namespace SharpSticks.Profiles;

/// <summary>
/// Where extensions of others can be found, which is nuget.org. Asked when the user searches, looks for an update, or
/// exports a profile with a package from a folder, by <see cref="PackageNews"/> about packages that are from there, and by
/// <see cref="PackageCatalog"/> for the list of all extensions. It gets what the user typed and ids of packages, nothing else.
/// </summary>
public interface IPackageFeed
{
	/// <summary>The packages that say they are extensions for SharpSticks. That says nothing about how safe they are.</summary>
	/// <param name="text">What the user typed. Empty for all. Nothing that the app knows about this PC may be in it.</param>
	/// <param name="cancellation">Ends the search.</param>
	/// <returns>Each with its releases, or with its previews if it has nothing else.</returns>
	/// <exception cref="ProfileException">There is no answer.</exception>
	Task<ImmutableArray<FoundPackage>> SearchAsync(string text, CancellationToken cancellation);

	/// <summary>As <see cref="SearchAsync"/>, for those that read files of other programs.</summary>
	/// <param name="text">What the user typed. Empty for all.</param>
	/// <param name="cancellation">Ends the search.</param>
	/// <exception cref="ProfileException">There is no answer.</exception>
	Task<ImmutableArray<FoundPackage>> SearchImportersAsync(string text, CancellationToken cancellation) => Task.FromResult(ImmutableArray<FoundPackage>.Empty);

	/// <summary>One package, whatever it says about itself.</summary>
	/// <returns>Null if there is none with this id.</returns>
	/// <exception cref="ProfileException">There is no answer.</exception>
	Task<FoundPackage?> FindAsync(string id, CancellationToken cancellation);

	/// <summary>The same with its previews, but without debug versions. What its maker has withdrawn isn't among them.</summary>
	/// <returns>Null if there is none with this id.</returns>
	/// <exception cref="ProfileException">There is no answer.</exception>
	Task<FoundPackage?> LookAsync(string id, CancellationToken cancellation);

	/// <summary>What one version says about itself.</summary>
	/// <returns>Null if it isn't there or says nothing that can be read.</returns>
	/// <exception cref="ProfileException">There is no answer.</exception>
	Task<PackageAbout?> AboutAsync(string id, string version, CancellationToken cancellation);

	/// <summary>Whether a build could download this version, also if it is a preview.</summary>
	/// <exception cref="ProfileException">There is no answer.</exception>
	Task<bool> HasVersionAsync(string id, string version, CancellationToken cancellation);
}

/// <summary>A package on nuget.org.</summary>
public sealed record FoundPackage
{
	private const string OurAccount = "SharpSticks";

	//TODO: take RobertGiesecke out once nuget.org keeps "SharpSticks." for us. Until then, packages of ours can be uploaded by either.
	private const string OurOtherAccount = "RobertGiesecke";

	public required string Id { get; init; }

	/// <summary>The newest first. There is at least one. Previews are only among them if somebody has asked for them.</summary>
	public required ImmutableArray<string> Versions { get; init; }

	/// <summary>The accounts on nuget.org that it belongs to, as a text to show. Anybody can write any author into a package, but not these.</summary>
	public string By { get; init; } = string.Empty;

	/// <summary>The same accounts one by one, each with its whole name. Empty if nuget.org doesn't say it.</summary>
	public ImmutableArray<string> Owners { get; init; } = [];

	/// <summary>What it says about itself.</summary>
	public string About { get; init; } = string.Empty;

	/// <summary>A name for people. Empty if it has only its id.</summary>
	public string Title { get; init; } = string.Empty;

	/// <summary>Those of <see cref="ExtensionTags"/>.</summary>
	public ImmutableArray<string> Tags { get; init; } = [];

	/// <summary>nuget.org keeps the beginning of this id for its owner.</summary>
	public bool IsVerified { get; init; }

	/// <summary>Of all versions together.</summary>
	public long Downloads { get; init; }

	/// <summary>
	/// It is from SharpSticks itself. Anybody can take an id that begins like ours before it is kept for us, so that alone doesn't
	/// count: until then, it must belong to our accounts and to nobody else.
	/// </summary>
	[JsonIgnore]
	public bool IsOurs => Id.StartsWith("SharpSticks.", StringComparison.OrdinalIgnoreCase)
		&& (IsVerified || !Owners.IsDefaultOrEmpty && Owners.All(static owner => Is(owner, OurAccount) || Is(owner, OurOtherAccount)));

	/// <summary>Who has made it, for the user: one name for what is ours, otherwise <see cref="By"/>.</summary>
	[JsonIgnore]
	public string Maker => !IsOurs ? By : IsVerified || Owners.Any(static owner => Is(owner, OurAccount)) ? OurAccount : OurOtherAccount;

	private static bool Is(string owner, string account) => string.Equals(owner, account, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What a package says about itself. Strangers have written it.</summary>
public sealed record PackageAbout
{
	/// <summary>Its authors. Nobody has checked that.</summary>
	public string By { get; init; } = string.Empty;

	public string About { get; init; } = string.Empty;

	/// <summary>A name for people. Empty if it has only its id.</summary>
	public string Title { get; init; } = string.Empty;

	/// <summary>Those of <see cref="ExtensionTags"/>.</summary>
	public ImmutableArray<string> Tags { get; init; } = [];

	/// <summary>What is new in this version, in several lines of plain text.</summary>
	public string Notes { get; init; } = string.Empty;

	/// <summary>The lowest version of SharpSticks that it can be built with. Null if it doesn't say.</summary>
	public string? Needs { get; init; }
}
