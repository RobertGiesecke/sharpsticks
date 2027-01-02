using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>What a version without a name is called behind its time: "3 routes in Combat".</summary>
public static class VersionText
{
	// Not a part of the file: there, a state is among the computed inputs.
	private const string States = "states";

	private const string StartsIn = "startsIn";
	private const string PausedWhile = "pausedWhile";

	/// <summary>What most of the changes are about.</summary>
	/// <param name="isState">Says whether something that an extension works out is on or off, as a state is. Nobody knows that without the extension.</param>
	/// <returns>Null if nothing was changed.</returns>
	public static string? About(ProfileDocument before, ProfileDocument after, Func<ComputedSourceDto, bool>? isState = null)
	{
		// Ten changed settings of one route are still one route.
		var groups = ShownChanges.Compare(before, after)
			.Select(change => (Part: change.Path is ["computed", var source, ..] && IsState(source) ? States : change.Path[0], Id: change.Path is ["activation" or StartsIn or PausedWhile, ..] or [_] ? string.Empty : change.Path[1]))
			.Distinct()
			.GroupBy(item => (item.Part, Mode: item.Part == "routes" ? ModeOf(item.Id) : null))
			.OrderByDescending(static group => group.Count())
			// Of as many, what says most of the profile.
			.ThenBy(static group => group.Key.Part switch { "routes" => 0, "name" or "activation" or StartsIn or PausedWhile or "readBack" or "ui" => 2, _ => 1 })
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
			States => Number("state"),
			"layers" => Number("mode"),
			"layerControls" => Number("mode switch", "es"),
			"devices" => Number("device"),
			"outputs" or "valueOutputs" => Number("output"),
			"name" => "name",
			"activation" => "when it starts",
			StartsIn => "the mode it starts in",
			PausedWhile => "what pauses it",
			"readBack" => "read back on purpose",
			_ => "settings",
		};
		return groups.Count > 1 ? $"{text} and more" : text;

		string Number(string one, string more = "s") => count == 1 ? $"1 {one}" : $"{count} {one}{more}";

		bool IsState(string id) => (after.Computed?.GetValueOrDefault(id) ?? before.Computed?.GetValueOrDefault(id)) is { } source
			&& (BuiltInSources.IsState(source) || isState?.Invoke(source) == true);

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
