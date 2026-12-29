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

	public static ImmutableArray<CustomUse> Of(ProfileDocument document, Extension row, string type) => [..Of(document, row).Where(use => use.Type == type)];

	/// <summary>"used by 3 routes". Several settings of one route count once.</summary>
	public static string Text(ImmutableArray<CustomUse> uses)
	{
		string[] items = [..uses.Select(static use => ItemOf(use.Path)).Distinct()];
		var isRoutes = items.All(static item => item.StartsWith("routes", StringComparison.Ordinal));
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
			else if (element.ValueKind == JsonValueKind.Object)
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
