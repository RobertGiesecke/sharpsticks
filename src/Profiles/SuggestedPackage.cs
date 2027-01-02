namespace SharpSticks.Profiles;

/// <summary>An extension that could be suggested for a device or a program: one on this PC, or one on nuget.org.</summary>
public sealed record SuggestedPackage
{
	public required string Id { get; init; }

	/// <summary>The newest one that there is. Null for the user's own code, which is followed.</summary>
	public string? Version { get; init; }

	/// <summary>It is in a folder of this PC. Nobody has to be asked for it.</summary>
	public bool IsLocal { get; init; }

	/// <summary>It is code of the user.</summary>
	public bool IsOwnCode { get; init; }

	/// <summary>Who has made it: the account on nuget.org, or for a file the authors named in it.</summary>
	public string By { get; init; } = string.Empty;

	public string About { get; init; } = string.Empty;
	public string Title { get; init; } = string.Empty;
	public PackageFit Fit { get; init; } = PackageFit.Nothing;

	public long Downloads { get; init; }

	/// <summary>There is no release of it yet.</summary>
	public bool IsPreview => Version is { } version && PackageLook.IsPreview(version);

	/// <summary>SharpSticks itself has made it, see <see cref="FoundPackage.IsOurs"/>. Never true for a file, which can call itself anything.</summary>
	public bool IsOurs { get => field && !IsLocal; init; }

	/// <summary>Those for a device, the best one first.</summary>
	public static ImmutableArray<SuggestedPackage> ForDevice(IEnumerable<SuggestedPackage> all, int vendor, int product) =>
		Sorted(all.Select(package => (package, (int)package.Fit.ForDevice(vendor, product))));

	/// <summary>Those for a program, the best one first.</summary>
	/// <param name="program">A file name, with or without .exe.</param>
	public static ImmutableArray<SuggestedPackage> ForProgram(IEnumerable<SuggestedPackage> all, string program) =>
		Sorted(all.Select(package => (package, package.Fit.IsForProgram(program) ? 1 : 0)));

	// What is on this PC is there because somebody has put it there, so it comes first. Then what fits best.
	private static ImmutableArray<SuggestedPackage> Sorted(IEnumerable<(SuggestedPackage Package, int Fit)> all) =>
	[
		..all.Where(static one => one.Fit > 0).OrderByDescending(static one => one.Package.IsLocal).ThenByDescending(static one => one.Fit)
			.ThenByDescending(static one => one.Package.IsOurs).ThenBy(static one => one.Package.IsPreview).ThenByDescending(static one => one.Package.Downloads)
			.ThenBy(static one => one.Package.Id, ProfileIds.Comparer).Select(static one => one.Package).DistinctBy(static package => package.Id, ProfileIds.Comparer),
	];
}
