using System.Collections.Immutable;
using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>What a version without a name is called behind its time: "3 routes in Combat".</summary>
public static class VersionText
{
	/// <summary>What most of the changes are about.</summary>
	/// <returns>Null if nothing was changed.</returns>
	public static string? About(ProfileDocument before, ProfileDocument after) => About(ProfileDiff.Compare(before, after), before, after);

	/// <param name="changes">Those from <paramref name="before"/> to <paramref name="after"/>.</param>
	/// <param name="before">For the names of modes that are gone.</param>
	/// <param name="after">For the names of modes.</param>
	/// <inheritdoc cref="About(ProfileDocument,ProfileDocument)"/>
	public static string? About(ImmutableArray<ProfileChange> changes, ProfileDocument before, ProfileDocument after)
	{
		// Ten changed settings of one route are still one route.
		var groups = changes
			.Select(static change => (Part: change.Path[0], Id: change.Path.Length > 1 ? change.Path[1] : string.Empty))
			.Distinct()
			.GroupBy(item => (item.Part, Mode: item.Part == "routes" ? ModeOf(item.Id) : null))
			.OrderByDescending(static group => group.Count())
			// Of as many, what says most of the profile.
			.ThenBy(static group => group.Key.Part switch { "routes" => 0, "name" or "activation" or "ui" => 2, _ => 1 })
			.ToList();
		if (groups is not [var most, ..])
		{
			return null;
		}

		var count = most.Count();
		var text = most.Key.Part switch
		{
			// The order of the list belongs to no route.
			"routes" when most.Key.Mode is null => "order of the routes",
			"routes" => $"{Number("route")} in {most.Key.Mode}",
			"curves" => Number("curve"),
			"computed" => Number("computed input"),
			"layers" => Number("mode"),
			"layerControls" => Number("mode switch", "es"),
			"devices" => Number("device"),
			"outputs" => Number("output"),
			"name" => "name",
			"activation" => "when it starts",
			_ => "settings",
		};
		return groups.Count > 1 ? $"{text} and more" : text;

		string Number(string one, string more = "s") => count == 1 ? $"1 {one}" : $"{count} {one}{more}";

		string? ModeOf(string route) => (LayerOf(after, route) ?? LayerOf(before, route)) is { } layer
			? Name(after, layer) ?? Name(before, layer) ?? "a missing mode"
			: null;
	}

	/// <summary>The name of the version that keeps edits which were given up: "Edits from 14:02".</summary>
	/// <param name="local">When they were made.</param>
	/// <param name="now">The day is only named if it is another one.</param>
	public static string OfEdits(DateTime local, DateTime now) =>
		$"Edits from {local.ToString(local.Date == now.Date ? "HH:mm" : "d MMM, HH:mm", CultureInfo.InvariantCulture)}";

	private static string? LayerOf(ProfileDocument document, string route) =>
		(document.Routes ?? []).FirstOrDefault(other => ProfileIds.Comparer.Equals(other.Id, route))?.Layer;

	private static string? Name(ProfileDocument document, string id) => (document.Layers ?? []).FirstOrDefault(layer => ProfileIds.Comparer.Equals(layer.Id, id)) switch
	{
		{ Name: { } name } when !string.IsNullOrWhiteSpace(name) => name,
		null when !ProfileIds.IsMain(id) => null,
		_ => ProfileIds.IsMain(id) ? "Main" : "an unnamed mode",
	};
}
