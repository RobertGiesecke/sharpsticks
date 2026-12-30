namespace SharpSticks.Profiles;

/// <summary>
/// Where extensions of others can be found, which is nuget.org. Only asked when the user searches, looks for an
/// update, or exports a profile with a package from a folder. It gets what the user typed and ids of packages, nothing else.
/// </summary>
public interface IPackageFeed
{
	/// <summary>The packages that say they are extensions for SharpSticks. That says nothing about how safe they are.</summary>
	/// <param name="text">What the user typed. Empty for all.</param>
	/// <param name="cancellation">Ends the search.</param>
	/// <exception cref="ProfileException">There is no answer.</exception>
	Task<ImmutableArray<FoundPackage>> SearchAsync(string text, CancellationToken cancellation);

	/// <summary>One package, whatever it says about itself.</summary>
	/// <returns>Null if there is none with this id.</returns>
	/// <exception cref="ProfileException">There is no answer.</exception>
	Task<FoundPackage?> FindAsync(string id, CancellationToken cancellation);

	/// <summary>Whether a build could download this version, also if it is a preview.</summary>
	/// <exception cref="ProfileException">There is no answer.</exception>
	Task<bool> HasVersionAsync(string id, string version, CancellationToken cancellation);
}

/// <summary>A package on nuget.org.</summary>
public sealed record FoundPackage
{
	public required string Id { get; init; }

	/// <summary>The newest first, without previews. There is at least one.</summary>
	public required ImmutableArray<string> Versions { get; init; }

	/// <summary>The accounts on nuget.org that it belongs to. Anybody can write any author into a package, but not these.</summary>
	public string By { get; init; } = string.Empty;

	/// <summary>What it says about itself.</summary>
	public string About { get; init; } = string.Empty;
}

/// <summary>What a package on this PC says about itself.</summary>
public sealed record PackageAbout
{
	/// <summary>Its authors. Nobody has checked that.</summary>
	public string By { get; init; } = string.Empty;

	public string About { get; init; } = string.Empty;
}
