using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A place in the profile that has a custom type.</summary>
/// <param name="Path">As in <see cref="ProfileProblem.Path"/>.</param>
/// <param name="Type">The name of the type.</param>
/// <param name="Package">Null if the place doesn't say it. Then any package with such a type fits.</param>
public sealed record CustomUse(string Path, string Type, string? Package);

/// <summary>
/// Which types of an extension the shown profile uses, and where. The app says that too, but only for what it has
/// got. This is about what the page shows.
/// </summary>
public static class ExtensionUses
{
	// Several rows and types ask for the same document.
	private static readonly ConditionalWeakTable<ProfileDocument, CustomUse[]> _Found = [];

	public static ImmutableArray<CustomUse> Of(ProfileDocument document, Extension row) =>
	[
		.._Found.GetValue(document, static document => [..Find(document)])
			.Where(use => use.Package is { } package ? ProfileIds.Comparer.Equals(package, row.Id) : row.Offers.Any(offer => offer.Type == use.Type)),
	];

	/// <summary>The uses of one of its types. A connection is used by all that take one of its type: which one that is can be left open, and then the profile doesn't say it.</summary>
	public static ImmutableArray<CustomUse> Of(ProfileDocument document, Extension row, string type) =>
		[..Of(document, row).Where(use => use.Type == type || row.Offers.Any(offer => offer.Type == use.Type && offer.Properties.OrEmpty().Any(setting => setting.Connection == type)))];

	/// <summary>"used by 3 routes". Several settings of one route count once.</summary>
	public static string Text(ImmutableArray<CustomUse> uses) => Text(uses.Select(static use => use.Path));

	/// <summary>Why a package can't be removed: the uses that the page shows, and where else there are some.</summary>
	/// <param name="uses">All that the app has found.</param>
	/// <param name="profile">The shown profile.</param>
	/// <param name="branch">Its shown branch.</param>
	public static string Refusal(string packageId, ImmutableArray<ExtensionUse> uses, string profile, string branch)
	{
		var branches = uses.Count(use => ProfileIds.Comparer.Equals(use.ProfileId, profile) && !IsShown(use, profile, branch));
		var profiles = uses.Select(static use => use.ProfileId).Where(id => !ProfileIds.Comparer.Equals(id, profile)).Distinct(ProfileIds.Comparer).Count();
		List<string> where = [];
		if (branches > 0)
		{
			where.Add(branches == 1 ? "by another branch" : $"by {branches} other branches");
		}

		if (profiles > 0)
		{
			where.Add(profiles == 1 ? "by another profile" : $"by {profiles} other profiles");
		}

		if (uses.FirstOrDefault(use => IsShown(use, profile, branch)) is { } here)
		{
			var text = Text(here.Paths)["used ".Length..];
			where.Insert(0, where.Count > 0 ? $"{text} here" : text);
		}

		return $"{packageId} is still used {(where.Count > 1 ? $"{string.Join(", ", where[..^1])} and {where[^1]}" : where[0])}.";
	}

	/// <summary>What a link to another place that uses a package says.</summary>
	/// <param name="use">Not the shown branch.</param>
	/// <param name="profile">The shown profile.</param>
	/// <param name="isOpen">The profile opens with this branch, so its name says enough.</param>
	public static string LinkText(ExtensionUse use, string profile, bool isOpen) =>
		ProfileIds.Comparer.Equals(use.ProfileId, profile) ? $"Branch {use.BranchName}" : isOpen ? $"Profile {use.Name}" : $"Profile {use.Name}, branch {use.BranchName}";

	public static bool IsShown(ExtensionUse use, string profile, string branch) =>
		ProfileIds.Comparer.Equals(use.ProfileId, profile) && ProfileIds.Comparer.Equals(use.Branch, branch);

	private static string Text(IEnumerable<string> paths)
	{
		string[] items = [..paths.Select(ItemOf).Distinct()];
		var isRoutes = items.All(static item => item.StartsWith("routes", StringComparison.Ordinal));
		if (items.Length > 0 && items.All(static item => item.StartsWith(CompanionEdits.Part, StringComparison.Ordinal)))
		{
			return "switched on";
		}

		return items.Length switch
		{
			0 => "not used",
			1 => isRoutes ? "used by 1 route" : "used in 1 place",
			var count => isRoutes ? $"used by {count} routes" : $"used in {count} places",
		};
	}

	/// <summary>"routes[3]" for "routes[3].modifier", and "curves.soft" for "curves.soft.normal".</summary>
	private static string ItemOf(string path)
	{
		var end = path.IndexOf('.');
		if (end >= 0 && !path.AsSpan(0, end).Contains('['))
		{
			end = path.IndexOf('.', end + 1);
		}

		return end < 0 ? path : path[..end];
	}

	private static List<CustomUse> Find(ProfileDocument document)
	{
		var uses = new List<CustomUse>();
		using var json = JsonDocument.Parse(ProfileJson.Write(document));
		foreach (var part in json.RootElement.EnumerateObject().Where(static part => part.Name is not ("packages" or "ui")))
		{
			Look(part.Value, part.Name);
		}

		return uses;

		void Look(JsonElement element, string path)
		{
			if (element.ValueKind == JsonValueKind.Array)
			{
				var index = 0;
				foreach (var item in element.EnumerateArray())
				{
					Look(item, $"{path}[{index++}]");
				}
			}
			// What is switched off only keeps its settings.
			else if (element.ValueKind == JsonValueKind.Object && !(path.StartsWith(CompanionEdits.Part + "[", StringComparison.Ordinal) && element.TryGetProperty("off", out var off) && off.ValueKind == JsonValueKind.True))
			{
				if (element.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
				{
					uses.Add(new(path, type.GetString()!, CustomCode.Text(element, "package")));
				}

				foreach (var property in element.EnumerateObject())
				{
					Look(property.Value, $"{path}.{property.Name}");
				}
			}
		}
	}
}
