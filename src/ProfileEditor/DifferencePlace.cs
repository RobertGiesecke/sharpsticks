using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What a note of an import about something that works differently is about, see <see cref="OriginDifferenceDto"/>.</summary>
public static class DifferencePlace
{
	/// <summary>"Fire, Main", by the names in the state that has the note. Null if that is gone.</summary>
	public static string? Words(ProfileDocument document, OriginDifferenceDto difference) => difference switch
	{
		{ Route: { } id } => RouteOf(document, id) is { } route ? new RouteText(document).Title(route) : null,
		{ Layer: { } id } => ModeTree.Find(document.Layers.OrEmpty(), id) is { } mode ? ModeTree.Name(mode) : null,
		{ Output: { } id } => KeyIn(document.Outputs, id) is { } output ? document.Outputs![output].Name ?? output : null,
		{ Device: { } id } => KeyIn(document.Devices, id) is { } device ? document.Devices![device].Name ?? device : null,
		_ => "Whole profile",
	};

	/// <summary>
	/// Where the page shows it. Null for the whole profile, and for what is gone: the open profile can be a later state than the one with the note.
	/// </summary>
	public static Place? Of(Workspace work, OriginDifferenceDto difference)
	{
		var document = work.Document;
		var place = new Place { Profile = work.ProfileId, Mode = work.Layer.Id };
		return difference switch
		{
			{ Route: { } id } => RouteOf(document, id) is { } route ? place with { Mode = route.Layer, Route = route.Id } : null,
			{ Layer: { } id } => ModeTree.Find(work.Layers, id) is { } mode ? place with { Mode = mode.Id } : null,
			{ Output: { } id } => KeyIn(document.Outputs, id) is { } output ? place with { Tab = EditorTab.Devices, Device = PlaceText.OutputKey(output) } : null,
			{ Device: { } id } => KeyIn(document.Devices, id) is { } device ? place with { Tab = EditorTab.Devices, Device = PlaceText.DeviceKey(device) } : null,
			_ => null,
		};
	}

	/// <summary>
	/// Those with the same text together, each place once. What is about the whole profile stands alone, and a place that is gone is only left
	/// out where the text has others.
	/// </summary>
	public static ImmutableArray<NoteGroup<OriginDifferenceDto>> Groups(ProfileDocument document)
	{
		var all = NoteGroups.Of([..OriginDifferences.In(document).Distinct()], static difference => IsOfAPlace(difference) ? difference.Text : null);
		return [..all.Select(group => group.Text is null ? group : Without(group))];

		NoteGroup<OriginDifferenceDto> Without(NoteGroup<OriginDifferenceDto> group) =>
			group.Notes.RemoveAll(difference => !IsIn(document, difference)) switch
			{
				{ Length: > 1 } there => group with { Notes = there },
				[var only] => new(null, [only]),
				_ => new(null, [group.Notes[0]]),
			};
	}

	private static bool IsOfAPlace(OriginDifferenceDto difference) => (difference.Route ?? difference.Layer ?? difference.Output ?? difference.Device) is not null;

	private static bool IsIn(ProfileDocument document, OriginDifferenceDto difference) => difference switch
	{
		{ Route: { } id } => RouteOf(document, id) is not null,
		{ Layer: { } id } => ModeTree.Find(document.Layers.OrEmpty(), id) is not null,
		{ Output: { } id } => KeyIn(document.Outputs, id) is not null,
		{ Device: { } id } => KeyIn(document.Devices, id) is not null,
		_ => true,
	};

	private static RouteDto? RouteOf(ProfileDocument document, string id) => document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id));
	private static string? KeyIn<T>(ImmutableSortedDictionary<string, T>? all, string id) => all?.Keys.FirstOrDefault(key => ProfileIds.Comparer.Equals(key, id));
}
