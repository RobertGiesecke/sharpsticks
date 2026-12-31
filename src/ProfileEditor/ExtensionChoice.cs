using System.Collections.Immutable;

namespace SharpSticks.ProfileEditor;

/// <summary>A line of the list with the versions of an extension.</summary>
/// <param name="Value">The version, or <see cref="Newest"/> or <see cref="Kept"/>.</param>
/// <param name="Text">What the line says.</param>
/// <param name="Action">What the search calls it. Null for one that can't be chosen, only be the chosen one.</param>
public sealed record ExtensionChoice(string Value, string Text, string? Action)
{
	/// <summary>Goes with the newest build of the code.</summary>
	public const string Newest = "newest";

	/// <summary>No choice: what is used came from somewhere else, or there is nothing yet.</summary>
	public const string Kept = "kept";

	/// <param name="build">The newest version. Null if there is none.</param>
	public static string NewestText(string? build) => build is null ? "Newest, nothing built yet" : $"Newest, now {build}";

	/// <summary>It is only named, so that nobody looks for it.</summary>
	public bool IsDisabled { get; init; }

	/// <summary>The search has it also if there are too many versions to have them all.</summary>
	public bool IsAlwaysNamed { get; init; }

	/// <summary>The <see cref="Value"/> of the line for what is used now.</summary>
	public static string Chosen(Extension row) => row.IsRestored ? Kept : row.Follows ? Newest : row.Version ?? Kept;

	/// <param name="row">An extension that the profile has.</param>
	/// <param name="now">The time of the PC.</param>
	public static ImmutableArray<ExtensionChoice> Of(Extension row, DateTime now)
	{
		var choices = ImmutableArray.CreateBuilder<ExtensionChoice>();
		if (Chosen(row) == Kept)
		{
			choices.Add(new(Kept, row.VersionText, null));
		}

		if (row.HasSource)
		{
			choices.Add(new(Newest, (row.Newest ?? row.Version) is { } newestBuild ? NewestText(newestBuild) : NewestText(null), "Follow the newest version of this extension") { IsAlwaysNamed = true });
		}

		// Of code on this PC, the first line says which one is the newest.
		var newest = row.HasSource ? null : row.Online.FirstOrDefault() ?? (row.Versions.Length > 1 ? row.Versions[0].Version : null);
		if (row.Version is { } used && !row.Versions.Any(known => Is(known.Version, used)) && !row.Online.Contains(used, ProfileIds.Comparer))
		{
			Add(used, null);
		}

		foreach (var version in row.Versions)
		{
			Add(version.Version, ProfileVersions.When(version.At.LocalDateTime, now));
		}

		foreach (var version in row.Online.Where(version => !row.Versions.Any(known => Is(known.Version, version))))
		{
			Add(version, null);
		}

		return choices.ToImmutable();

		void Add(string version, string? time)
		{
			var isUsed = Is(version, row.Version);
			if (!isUsed && row.TooNew.Contains(version, ProfileIds.Comparer))
			{
				choices.Add(new(version, $"{version}, needs a newer SharpSticks", null) { IsDisabled = true });
				return;
			}

			// As the row has it, because the list finds the chosen line by it.
			choices.Add(new(isUsed ? row.Version! : version, $"{version}{(version == newest ? ", newest" : null)}{(time is null ? null : $", {time}")}", isUsed ? "Pin this extension to its version" : $"Pin this extension to {version}") { IsAlwaysNamed = isUsed });
		}
	}

	private static bool Is(string version, string? other) => ProfileIds.Comparer.Equals(version, other);
}
