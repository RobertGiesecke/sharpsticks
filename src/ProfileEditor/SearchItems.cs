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
	Modifiers,
	Devices,
	Extensions,
	Profiles,
	Actions,
}

/// <summary>One line of the search: a place to go to, or something to do.</summary>
public sealed record SearchItem(SearchGroup Group, string Title, string Detail = "")
{
	/// <summary>A second group that shows it too, such as Macros for a route with a macro.</summary>
	public SearchGroup? AlsoIn { get; init; }

	/// <summary>A part of the detail that finds it too, such as the input of a route.</summary>
	public string? Also { get; init; }

	/// <summary>Other names for it, each of which finds it as well as <see cref="Also"/>.</summary>
	public ImmutableArray<string> Words { get; init; } = [];

	/// <summary>
	/// What is inside of it, such as the outputs of a macro. Each finds it after all its own names, and has the detail that the
	/// line shows then, because nothing else would say why it is there.
	/// </summary>
	public ImmutableArray<(string Name, string Detail)> Inside { get; init; } = [];

	/// <summary>What the device calls it, see <see cref="ControlLine.Hardware"/>. Dim behind the name of the part.</summary>
	public string? Hardware { get; init; }

	/// <summary>The name of the part is at the end of <see cref="Detail"/>, because the user has given it another one.</summary>
	public bool IsPartInDetail { get; init; }

	public Place? Place { get; init; }

	/// <summary>The input or output that it is, for its mark. Null for anything else.</summary>
	public MarkedControl? Mark { get; init; }

	/// <summary>What it is about, for its card.</summary>
	public CardSubject? Of { get; init; }

	/// <summary>The shortcut of an action.</summary>
	public string? Keys { get; init; }

	/// <summary>Used if there is no place.</summary>
	public Func<Task>? Run { get; init; }

	/// <summary>Makes something that doesn't exist yet. Such lines come last.</summary>
	public bool IsNew { get; init; }

	/// <summary>The title with what it leaves out, such as the other outputs behind "+1". Null if it leaves nothing out.</summary>
	public string? Tip { get; init; }

	/// <summary>It is about what is selected and shown, so it comes before the others.</summary>
	public bool IsHere { get; init; }

	/// <summary>What an action is about, such as the name of an extension. Whoever types that most likely wants this.</summary>
	public string? About { get; init; }

	/// <summary>Why it can't be done now. Null if it can.</summary>
	public string? Disabled { get; init; }

	public bool IsIn(SearchGroup group) => group == SearchGroup.All || group == Group || group == AlsoIn;
}

/// <summary>A line that matches, with the positions of the letters found.</summary>
public readonly record struct SearchHit(SearchItem Item, int[] Hits)
{
	/// <summary>The detail of the item, or another one if something inside of it was found.</summary>
	public string Detail { get; init; } = Item.Detail;
}

public static class SearchItems
{
	/// <summary>
	/// The connected devices that the profile doesn't have, as far as the app has told the page what is connected.
	/// They are found by their own names, and lead to their lines of the Devices list.
	/// </summary>
	/// <param name="work">The profile.</param>
	/// <param name="devices">The Devices tab of the profile.</param>
	public static IEnumerable<SearchItem> Connected(Workspace work, Place devices) =>
		DevicesView.Of(work).Model.Rows.Where(static row => row.Section == DevicesSection.OtherInputs)
			.Select(row => new SearchItem(SearchGroup.Devices, row.Name, $"connected, {(row.Ignored is null ? PickerControls.NotInProfile : "ignored by this profile")}") { Place = devices with { Device = row.Key } });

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
		foreach (var (group, name, _) in ReportedThings.Names(work))
		{
			foreach (var thing in ReportedThings.Of(work, group))
			{
				items.Add(new(SearchGroup.Inputs, thing.Name, $"{name}, {thing.Group}")
				{
					Words = [..thing.Values.Where(static value => !value.IsNumber).Select(static value => value.Offer.Text)],
					Place = here with { Tab = EditorTab.Inputs, Group = group, Origin = thing.Origin },
				});
			}
		}

		foreach (var route in document.Routes.OrEmpty())
		{
			// Each of these is made once: a profile can have hundreds of routes, and the search shows nothing before it has them all.
			var line = text.Line(route);
			var outputs = text.Outputs(route, line);
			var name = RouteText.Name(line, outputs);

			var mode = ModeTree.Name(layers, route.Layer);
			var input = line.Input.Full;

			// The input is what a macro without a name is called.
			var from = route is MacroRouteDto { Name: null } ? mode : $"from {input}, {mode}";
			items.Add(new(SearchGroup.Routes, name, route is MacroRouteDto ? $"macro, {from}" : from)
			{
				Also = input,
				Inside = route is MacroRouteDto macro
					? [..macro.OnPress.OrEmpty().Concat(macro.OnRelease.OrEmpty()).Select(text.Target).OfType<Endpoint>().Select(static end => end.Name).Distinct().Select(sent => (sent, $"macro with {sent}, {from}"))]
					: [],
				Tip = text.Also(route) is { } also ? RouteText.WithAll(name, also) : null,
				AlsoIn = route is MacroRouteDto ? SearchGroup.Macros : null,
				Place = here with { Mode = route.Layer, Route = route.Id },
				Of = Endpoint.Join([..line.Input.Links, ..outputs.SelectMany(static end => end.Links)], ", "),
			});
		}

		foreach (var layer in layers)
		{
			items.Add(new(SearchGroup.Modes, ModeTree.Name(layer),
				ModeTree.ParentId(layer) is { } parent ? $"child of {ModeTree.Name(layers, parent)}" : string.Empty)
			{
				Of = new CardSubject.Mode(layer.Id),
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
			items.Add(new(SearchGroup.Modifiers, SharedModifiers.Name(document, curve), Describe(curve)) { Place = PlaceText.OfModifier(work, id), Of = new CardSubject.Modifier(id) });
		}

		foreach (var (alias, device) in document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
		{
			items.Add(new(SearchGroup.Devices, device.Name ?? alias,
				device.Identities?.Values.Select(static identity => identity.ProductName).FirstOrDefault(static name => name is not null) ?? "not assigned")
			{
				Place = here with { Tab = EditorTab.Devices, Device = PlaceText.DeviceKey(alias) },
				Of = new CardSubject.Device(PlaceText.DeviceKey(alias)),
			});
		}

		foreach (var (id, output) in document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty)
		{
			items.Add(new(SearchGroup.Devices, output.ShownName, $"output, {DevicesView.Of(work).Model.SlotName(output.DeviceId)}")
			{
				Place = here with { Tab = EditorTab.Devices, Device = PlaceText.OutputKey(id) },
				Of = new CardSubject.Device(PlaceText.OutputKey(id)),
			});
		}

		items.Add(new(SearchGroup.Devices, "Mouse", "input and output") { Place = here with { Tab = EditorTab.Devices, Device = "mouse" } });
		items.Add(new(SearchGroup.Devices, "Keyboard", "input and output") { Place = here with { Tab = EditorTab.Devices, Device = "keyboard" } });
		if (work.Code?.Extensions is { } extensions)
		{
			foreach (var row in extensions.Rows.OrEmpty().Concat(extensions.Others))
			{
				AddExtension(row);
			}
		}

		return items;

		void AddExtension(Extension row)
		{
			var place = here with { Tab = EditorTab.Profile, Extension = row.Id };
			items.Add(new(SearchGroup.Extensions, row.Id, row.IsOther ? "extension, not used here" : $"extension, {row.VersionText}") { Place = place, Of = new CardSubject.PackageOf(row.Id) });
			foreach (var type in row.Offers)
			{
				var about = $"{CustomText.Kind(type)}, from {row.Id}, ";
				var item = new SearchItem(SearchGroup.Extensions, CustomText.Name(type), about + ExtensionUses.Text(ExtensionUses.Of(document, row, type.Type)))
				{
					Also = row.Id,
					Of = new CardSubject.Custom(type.Type, row.Id),
				};

				// What isn't in the profile yet has nothing to go to, so it is added. No profile has to have an importer.
				items.Add(type.Category == CustomCategories.Importer ? item with { Detail = $"{CustomText.Kind(type)}, from {row.Id}", Place = place }
					: row.IsOther
					? item with { Detail = $"{about}not used here → Add to this profile", Run = () => ExtensionPages.AddAsync(work, row, isGlobal: false) }
					: item with { Place = place });
			}
		}

		void AddControls(ImmutableArray<ControlGroup> groups, EditorTab tab, SearchGroup group)
		{
			foreach (var controls in groups)
			{
				foreach (var line in controls.Lines.Concat(controls.Zones))
				{
					// Keys and mouse buttons always have a name, so there only the used ones count. A part of a group says what it is.
					if (line.InProfile || !line.Words.IsEmpty || line.IsUnlisted || line.End is { IsNamed: true, Rename: not null })
					{
						items.Add(new(group, line.End.Name, line.End.Where)
						{
							Words = line.Words,
							Hardware = line.Hardware,
							IsPartInDetail = !line.IsCalledByLabel,
							Place = line.IsUnlisted ? PickerStates.PlaceOf(work, line.Origin) : here with { Tab = tab, Group = controls.Id, Origin = line.Origin },
							Mark = new(controls.Id, line, tab == EditorTab.Outputs),
							Of = line.End,
						});
					}
				}
			}
		}

		void AddSteps(LayerDto layer, string when, ImmutableArray<MacroActionDto>? steps)
		{
			var count = ModeSteps.Count(steps);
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
	/// The lines that match, best first: the whole name, at the start, at the start of a word, inside of one, and then
	/// with gaps. Another name that has the text in one piece comes before those with gaps, too. Of those that match as well as each other, what can be done here comes first and what can't be
	/// done now last. Without a text, everything about what is selected is at the top.
	/// </summary>
	public static List<SearchHit> Find(IEnumerable<SearchItem> items, SearchGroup group, string query)
	{
		var found = new List<(SearchHit Hit, int Score)>();
		foreach (var item in items)
		{
			if (!item.IsIn(group))
			{
				continue;
			}

			var hits = ControlsFilter.Match(item.Title, query);

			// "remove" finds what is called "Delete zone" too, before what only has its letters somewhere.
			if (item.Group == SearchGroup.Actions && (hits is null || Score(item.Title, hits) >= Alike) && ActionWords.Find(item.Title, query) is { } alike)
			{
				found.Add((new(item, alike), Alike));
			}
			else if (item.Hardware is { } hardware && (hits is null || Score(item.Title, hits) >= Alike) && ControlsFilter.Together(hardware, query) is not null)
			{
				found.Add((new(item, []), Alike));
			}
			else if (hits is not null)
			{
				found.Add((new(item, hits), IsAbout(item, query) ? -2 : IsWhole(item, query) ? -1 : Score(item.Title, hits)));
			}
			else if (item.Also is { } also && ControlsFilter.Match(also, query) is { } others)
			{
				// After those that are called like that.
				found.Add((new(item, []), OfOther(Score(also, others))));
			}
			else if (BestOf(item.Words, query) is { } best)
			{
				found.Add((new(item, []), OfOther(best)));
			}
			else if (BestOf([..item.Inside.Select(static part => part.Name)], query) is { } inside)
			{
				var part = item.Inside.First(part => ControlsFilter.Match(part.Name, query) is { } letters && Score(part.Name, letters) == inside);
				found.Add((new(item, []) { Detail = part.Detail }, inside < Alike ? IsInside : 2000 + inside));
			}
		}

		return
		[
			..found.OrderBy(static entry => entry.Score)
				.ThenBy(entry => query.Length > 0 && entry.Hit.Item.Disabled is not null)
				.ThenByDescending(static entry => entry.Hit.Item.IsHere)
				.ThenBy(static entry => entry.Hit.Item.Disabled is not null)
				.Select(static entry => entry.Hit),
		];
	}

	// The score of a word that means the same: after every place that has the typed letters together, before those with gaps.
	private const int Alike = 3;

	// The score of what has it inside: after what is called like that, before what only says it somewhere, such as the actions on a step.
	private const int IsInside = 4;

	// The first of the three scores of what has the text in one piece in another name.
	private const int IsOther = 5;

	// The scores of a title that only has the letters with gaps begin here.
	private const int Gaps = 8;

	private static int OfOther(int score) => score < Alike ? IsOther + score : 1000 + score;

	/// <summary>The whole name is typed, for an action also without its verb: "versions" for "Show versions", before "Show all programs of versions".</summary>
	private static bool IsWhole(SearchItem item, string query) => query.Length > 0
		&& (item.Title.Equals(query, StringComparison.OrdinalIgnoreCase)
			|| item.Group == SearchGroup.Actions && item.Title.IndexOf(' ') is > 0 and var verb && item.Title.AsSpan(verb + 1).Equals(query, StringComparison.OrdinalIgnoreCase));

	/// <summary>At least the first word of the name is typed. Before that it could be anything.</summary>
	private static bool IsAbout(SearchItem item, string query) => item.About is { } about && about.StartsWith(query, StringComparison.OrdinalIgnoreCase)
		&& query.Length >= (about.IndexOf(' ') is > 0 and var word ? word : about.Length);

	private static int? BestOf(ImmutableArray<string> words, string query)
	{
		int? best = null;
		foreach (var word in words)
		{
			if (ControlsFilter.Match(word, query) is { } hits && Score(word, hits) is var score && (best is null || score < best))
			{
				best = score;
			}
		}

		return best;
	}

	private static int Score(string title, int[] hits)
	{
		if (hits.Length == 0)
		{
			return 0;
		}

		var span = hits[^1] - hits[0];
		return span > hits.Length - 1 ? Gaps + span
			: hits[0] == 0 ? 0
			: title[hits[0] - 1] == ' ' ? 1
			: 2;
	}

	internal static string Describe(ModifierDto curve) => curve switch
	{
		CurveDto plain => string.Create(CultureInfo.InvariantCulture, $"max {plain.Max ?? 1.0:0.##}, exponent {plain.Exponent ?? 1.0:0.##}"),
		BlendedCurveDto => "blended",
		SmoothingDto => "smoothing",
		WhenPressedDto => "only while a button is held",
		AxisValueDto => "value of another axis",
		ModifierChainDto chain => chain.Steps.OrEmpty().Length is var count && count == 1 ? "1 step" : string.Create(CultureInfo.InvariantCulture, $"{count} steps"),
		CustomModifierDto custom => $"custom, {custom.Type}",
		PointCurveDto => "curve with points",
		RoundDeadzoneDto => "round deadzone",
		TrimDto => "trim",
		_ => string.Empty,
	};
}
