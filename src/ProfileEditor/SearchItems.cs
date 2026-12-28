using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The groups of the search, in the order Tab goes through them.</summary>
public enum SearchGroup
{
	All,
	Inputs,
	Outputs,
	Routes,
	Modes,
	Macros,
	Curves,
	Devices,
	Profiles,
	Actions,
}

/// <summary>One line of the search: a place to go to, or something to do.</summary>
public sealed record SearchItem(SearchGroup Group, string Title, string Detail = "")
{
	/// <summary>A second group that shows it too, such as Macros for a route with a macro.</summary>
	public SearchGroup? AlsoIn { get; init; }

	public Place? Place { get; init; }

	/// <summary>Used if there is no place.</summary>
	public Func<Task>? Run { get; init; }

	/// <summary>Makes something that doesn't exist yet. Such lines come last.</summary>
	public bool IsNew { get; init; }

	public bool IsIn(SearchGroup group) => group == SearchGroup.All || group == Group || group == AlsoIn;
}

/// <summary>A line that matches, with the positions of the letters found.</summary>
public readonly record struct SearchHit(SearchItem Item, int[] Hits);

public static class SearchItems
{
	/// <summary>Everything in the open profile that has a place.</summary>
	public static List<SearchItem> Of(Workspace work)
	{
		var document = work.Document;
		var text = new RouteText(document);
		var layers = work.Layers;
		var here = new Place { Profile = work.ProfileId, Mode = work.Layer.Id };
		var items = new List<SearchItem>();
		AddControls(ControlsModel.Inputs(work), EditorTab.Inputs, SearchGroup.Inputs);
		AddControls(ControlsModel.Outputs(work), EditorTab.Outputs, SearchGroup.Outputs);

		foreach (var route in document.Routes.OrEmpty())
		{
			items.Add(new(SearchGroup.Routes, PlaceText.Route(text, route), ModeTree.Name(layers, route.Layer))
			{
				AlsoIn = route is MacroRouteDto ? SearchGroup.Macros : null,
				Place = here with { Mode = route.Layer, Route = route.Id },
			});
		}

		foreach (var layer in layers)
		{
			items.Add(new(SearchGroup.Modes, ModeTree.Name(layer),
				ModeTree.ParentId(layer) is { } parent ? $"child of {ModeTree.Name(layers, parent)}" : string.Empty)
			{
				Place = here with { Mode = layer.Id },
			});
		}

		foreach (var layer in layers)
		{
			AddSteps(layer, "on entering", layer.OnActivated);
			AddSteps(layer, "on leaving", layer.OnDeactivated);
		}

		foreach (var (id, curve) in document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty)
		{
			//TODO: curves that no route uses, once a curve has a place of its own.
			if (PlaceText.OfCurve(work, id) is { } place)
			{
				items.Add(new(SearchGroup.Curves, curve.Name ?? RouteModifier.Shape(document, curve), Describe(curve)) { Place = place });
			}
		}

		foreach (var (alias, device) in document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
		{
			items.Add(new(SearchGroup.Devices, device.Name ?? alias,
				device.Identities?.Values.Select(static identity => identity.ProductName).FirstOrDefault(static name => name is not null) ?? "not assigned")
			{
				Place = here with { Tab = EditorTab.Devices, Device = PlaceText.DeviceKey(alias) },
			});
		}

		foreach (var (id, output) in document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty)
		{
			items.Add(new(SearchGroup.Devices, output.Name ?? id, $"output, vJoy {output.DeviceId}")
			{
				Place = here with { Tab = EditorTab.Devices, Device = PlaceText.OutputKey(id) },
			});
		}

		//TODO: connected devices that are not in the profile, once the page keeps the list of the host.
		items.Add(new(SearchGroup.Devices, "Mouse", "input and output") { Place = here with { Tab = EditorTab.Devices, Device = "mouse" } });
		items.Add(new(SearchGroup.Devices, "Keyboard", "input and output") { Place = here with { Tab = EditorTab.Devices, Device = "keyboard" } });
		return items;

		void AddControls(ImmutableArray<ControlGroup> groups, EditorTab tab, SearchGroup group)
		{
			foreach (var controls in groups)
			{
				foreach (var line in controls.Lines)
				{
					// Keys and mouse buttons always have a name, so there only the used ones count.
					if (line.InProfile || line.End is { IsNamed: true, Rename: not null })
					{
						items.Add(new(group, line.End.Name, line.End.Origin)
						{
							Place = here with { Tab = tab, Group = controls.Id, Origin = line.Origin },
						});
					}
				}
			}
		}

		void AddSteps(LayerDto layer, string when, ImmutableArray<MacroActionDto>? steps)
		{
			var count = ModeSteps.Read(document, steps).Length;
			if (count > 0)
			{
				items.Add(new(SearchGroup.Macros, $"{ModeTree.Name(layer)} {when}", count == 1 ? "1 step" : $"{count} steps")
				{
					Place = here with { Mode = layer.Id },
				});
			}
		}
	}

	/// <summary>
	/// The lines that match, best first: at the start, at the start of a word, inside of one, and then
	/// with gaps. New things are after them.
	/// </summary>
	public static List<SearchHit> Find(IEnumerable<SearchItem> items, SearchGroup group, string query)
	{
		var found = new List<(SearchHit Hit, int Score)>();
		foreach (var item in items)
		{
			if (item.IsIn(group) && ControlsFilter.Match(item.Title, query) is { } hits)
			{
				found.Add((new(item, hits), Score(item.Title, hits)));
			}
		}

		return [..found.OrderBy(static entry => entry.Score).Select(static entry => entry.Hit)];
	}

	private static int Score(string title, int[] hits)
	{
		if (hits.Length == 0)
		{
			return 0;
		}

		var span = hits[^1] - hits[0];
		return span > hits.Length - 1 ? 3 + span
			: hits[0] == 0 ? 0
			: title[hits[0] - 1] == ' ' ? 1
			: 2;
	}

	private static string Describe(ModifierDto curve) => curve switch
	{
		CurveDto plain => string.Create(CultureInfo.InvariantCulture, $"max {plain.Max ?? 1.0:0.##}, exponent {plain.Exponent ?? 1.0:0.##}"),
		BlendedCurveDto => "blended",
		WhenPressedDto => "while pressed",
		CustomModifierDto custom => $"custom, {custom.Type}",
		_ => string.Empty,
	};
}
