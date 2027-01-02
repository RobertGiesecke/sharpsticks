using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Changes to the modes of a profile. Each returns the same document if there is nothing to change.</summary>
public static class ModeEdits
{
	public static ProfileDocument Change(ProfileDocument document, string id, Func<LayerDto, LayerDto> change)
	{
		var layers = Layers(document);
		for (var index = 0; index < layers.Length; index++)
		{
			if (ProfileIds.Comparer.Equals(layers[index].Id, id))
			{
				var changed = change(layers[index]);
				return Equals(changed, layers[index]) ? document : document with { Layers = layers.SetItem(index, changed) };
			}
		}

		return document;
	}

	public static ProfileDocument SetParent(ProfileDocument document, string id, string parentId)
	{
		var layers = Layers(document);
		if (ProfileIds.IsMain(id) || ModeTree.Find(layers, parentId) is not { } parent || ModeTree.IsUnder(layers, parent, id))
		{
			return document;
		}

		var moved = Change(document, id, layer => layer with { Base = BaseOf(parent.Id) });
		return ReferenceEquals(moved, document) ? document : OverrideReferences.WithoutForeign(moved);
	}

	/// <param name="document">The profile.</param>
	/// <param name="parentId">The mode it inherits from.</param>
	/// <param name="id">The id of the new mode.</param>
	/// <param name="name">What the user typed. Without a name it is a "New mode".</param>
	public static ProfileDocument AddChild(ProfileDocument document, string parentId, string id, string? name = null)
	{
		var layers = Layers(document);
		if (string.IsNullOrWhiteSpace(name))
		{
			var names = layers.Select(ModeTree.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
			name = "New mode";
			for (var number = 2; names.Contains(name); number++)
			{
				name = $"New mode {number}";
			}
		}

		return document with { Layers = layers.Add(new() { Id = id, Name = name, Base = BaseOf(parentId) }) };
	}

	/// <summary>An id that nothing else in the profile has: all its parts share one set of ids.</summary>
	public static string NewId(ProfileDocument document, string prefix)
	{
		var used = new HashSet<string>(ProfileIds.Comparer);
		used.UnionWith(Layers(document).Select(static layer => layer.Id));
		used.UnionWith(document.LayerControls.OrEmpty().Select(static control => control.Id));
		used.UnionWith(document.Curves?.Keys ?? []);
		used.UnionWith(document.Computed?.Keys ?? []);
		foreach (var output in ValueOutputEdits.All(document))
		{
			used.Add(output.Id);
			used.UnionWith(output.Rules.OrEmpty().Select(static rule => rule.Id));
		}

		foreach (var route in document.Routes.OrEmpty())
		{
			used.Add(route.Id);
			if (route is ZonesRouteDto zones)
			{
				used.UnionWith(zones.Zones.OrEmpty().Select(static zone => zone.Id));
			}
		}

		while (true)
		{
			var id = $"{prefix}-{Guid.NewGuid().ToString("N")[..10]}";
			if (!used.Contains(id))
			{
				return id;
			}
		}
	}

	/// <summary>
	/// Removes a mode and its routes. Its children move up to its parent. Buttons and macro steps
	/// that switch to it lose it, and go if they switch to nothing else.
	/// </summary>
	public static ProfileDocument Delete(ProfileDocument document, string id)
	{
		var layers = Layers(document);
		if (ProfileIds.IsMain(id) || ModeTree.Find(layers, id) is not { } deleted)
		{
			return document;
		}

		// Modes below that override or block its routes do that to the ones these had replaced.
		document = ValueOutputEdits.WithoutMode(OverrideReferences.WithoutRoutesOf(document, id), id);
		layers = Layers(document);

		// In a circle the parent of the deleted mode can be the child itself.
		string? NewBase(LayerDto child) => deleted.Base is { } up && !ProfileIds.Comparer.Equals(up, child.Id) && !Is(up) ? BaseOf(up) : null;

		return document with
		{
			Layers =
			[
				..layers.Where(layer => !Is(layer.Id)).Select(layer => layer with
				{
					Base = layer.Base is { } parent && Is(parent) ? NewBase(layer) : layer.Base,
					OnActivated = WithoutSteps(layer.OnActivated),
					OnDeactivated = WithoutSteps(layer.OnDeactivated),
				}),
			],
			LayerControls = Keep(document.LayerControls, WithoutMode),
			Routes = Keep(document.Routes, route => route is MacroRouteDto macro
				? macro with { OnPress = WithoutSteps(macro.OnPress), OnRelease = WithoutSteps(macro.OnRelease) }
				: route),
			StartsIn = document.StartsIn is { Layer: { } start } && Is(start) ? null : document.StartsIn,
			// The user still has to know what was not imported.
			Origin = document.Origin is { Notes: { } notes } origin && notes.Any(note => note.Layer is { } of && Is(of))
				? origin with { Notes = [..notes.Select(note => note.Layer is { } of && Is(of) ? note with { Layer = null } : note)] }
				: document.Origin,
		};

		bool Is(string other) => ProfileIds.Comparer.Equals(other, id);

		LayerControlDto? WithoutMode(LayerControlDto control)
		{
			switch (control)
			{
				case HoldLayerDto hold when Is(hold.Layer):
					return null;
				case CycleLayersDto cycle when cycle.Layers.OrEmpty().Any(Is):
					var rest = cycle.Layers.RemoveAll(layer => Is(layer));
					return SwitchesNowhere(rest) ? null : cycle with { Layers = rest };
				default:
					return control;
			}
		}

		MacroActionDto? WithoutStep(MacroActionDto action)
		{
			switch (action)
			{
				case ActivateLayerDto activate when Is(activate.Layer):
				case DeactivateLayerDto deactivate when Is(deactivate.Layer):
					return null;
				case CycleLayersActionDto cycle when cycle.Layers.OrEmpty().Any(Is):
					var rest = cycle.Layers.RemoveAll(layer => Is(layer));
					return SwitchesNowhere(rest) ? null : cycle with { Layers = rest };
				default:
					return action;
			}
		}

		ImmutableArray<MacroActionDto>? WithoutSteps(ImmutableArray<MacroActionDto>? actions) => Keep(actions, WithoutStep);
	}

	/// <summary>Active while the button is held, or each press goes to the next mode of the button.</summary>
	/// <param name="inverted">Active as long as it is not held. Not together with <paramref name="cycle"/>.</param>
	public static ProfileDocument SetHow(ProfileDocument document, string id, string controlId, bool cycle, bool inverted = false)
	{
		var controls = document.LayerControls.OrEmpty();
		var index = controls.IndexOf(controls.FirstOrDefault(control => ProfileIds.Comparer.Equals(control.Id, controlId))!);
		if (index < 0)
		{
			return document;
		}

		switch (controls[index])
		{
			case PreviousLayerDto back:
				return ModeBacks.GoTo(document, id, back, cycle);
			case HoldLayerDto hold when cycle:
				for (var other = 0; other < controls.Length; other++)
				{
					// A button has one list of modes to go through.
					if (controls[other] is CycleLayersDto existing && Equals(existing.Source, hold.Source))
					{
						var modes = existing.Layers.OrEmpty();
						return document with
						{
							LayerControls = controls
								.SetItem(other, existing with { Layers = modes.Contains(id, ProfileIds.Comparer) ? modes : modes.Add(id) })
								.RemoveAt(index),
						};
					}
				}

				// Main has to be in the list. Otherwise no press would ever leave the mode again.
				return document with
				{
					LayerControls = controls.SetItem(index,
						new CycleLayersDto { Id = hold.Id, Source = hold.Source, Layers = [LayerDto.MainId, id] }),
				};
			case CycleLayersDto cycled when !cycle:
				var rest = cycled.Layers.OrEmpty().RemoveAll(layer => ProfileIds.Comparer.Equals(layer, id));
				return document with
				{
					LayerControls = SwitchesNowhere(rest)
						? controls.SetItem(index, new HoldLayerDto { Id = cycled.Id, Source = cycled.Source, Layer = id })
						: controls
							.SetItem(index, cycled with { Layers = rest })
							.Insert(index + 1, new HoldLayerDto { Id = NewId(document, "lc"), Source = cycled.Source, Layer = id }),
				};
			case HoldLayerDto hold when hold.Inverted is true != inverted:
				return document with { LayerControls = controls.SetItem(index, hold with { Inverted = inverted ? true : null }) };
			default:
				return document;
		}
	}

	/// <summary>Another button for a mode. Other modes that the old button also goes through keep it.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="id">The mode.</param>
	/// <param name="controlId">The entry whose button changes. Null adds a button that is held.</param>
	/// <param name="source">The new button.</param>
	public static ProfileDocument SetButton(ProfileDocument document, string id, string? controlId, ButtonSourceDto source)
	{
		var controls = document.LayerControls.OrEmpty();
		var current = controls.FirstOrDefault(control => ProfileIds.Comparer.Equals(control.Id, controlId));
		if (current?.Source == source)
		{
			return document;
		}

		LayerControlDto changed;
		switch (current)
		{
			case HoldLayerDto hold:
				changed = hold with { Source = source };
				break;
			case CycleLayersDto cycle:
				// A button has one list of modes to go through.
				if (controls.OfType<CycleLayersDto>().FirstOrDefault(control => control.Source == source) is { } existing)
				{
					var modes = existing.Layers.OrEmpty();
					document = document with
					{
						LayerControls = controls.Replace(existing, existing with { Layers = modes.Contains(id, ProfileIds.Comparer) ? modes : modes.Add(id) }),
					};
					return RemoveButton(document, id, cycle.Id);
				}

				if (SwitchesNowhere(Without(cycle, id)))
				{
					changed = cycle with { Source = source };
					break;
				}

				document = RemoveButton(document, id, cycle.Id);
				return document with
				{
					// Main has to be in the list, as in SetHow.
					LayerControls = document.LayerControls.OrEmpty()
						.Add(new CycleLayersDto { Id = NewId(document, "lc"), Source = source, Layers = [LayerDto.MainId, id] }),
				};
			default:
				return document with
				{
					LayerControls = controls.Add(new HoldLayerDto { Id = NewId(document, "lc"), Source = source, Layer = id }),
				};
		}

		return document with { LayerControls = controls.Replace(current, changed) };
	}

	/// <summary>
	/// Lets the other of two held modes win, by the profile's order, where later buttons win: the winner's
	/// button goes right before the loser's. Only if a mode would then lose to one it inherits from, the
	/// loser's goes right behind the winner's instead. The buttons between the two keep their order.
	/// </summary>
	public static ProfileDocument SwapWinner(ProfileDocument document, string controlId, string otherId)
	{
		var controls = document.LayerControls.OrEmpty();
		var first = controls.FirstOrDefault(control => control.Id == controlId || control.Id == otherId);
		var last = controls.LastOrDefault(control => control.Id == controlId || control.Id == otherId);
		if (first is null || last is null || ReferenceEquals(first, last))
		{
			return document;
		}

		var layers = document.Layers.OrEmpty();
		var between = controls.Skip(controls.IndexOf(first) + 1).TakeWhile(control => !ReferenceEquals(control, last)).OfType<HoldLayerDto>().ToList();
		bool Inherits(LayerControlDto child, LayerControlDto parent) =>
			child is HoldLayerDto { Layer: var childId } && parent is HoldLayerDto { Layer: var parentId } && !ProfileIds.Comparer.Equals(childId, parentId)
			&& ModeTree.Find(layers, childId) is { } mode && ModeTree.IsUnder(layers, mode, parentId);

		if (between.Any(other => Inherits(last, other)) && !between.Any(other => Inherits(other, first)))
		{
			var without = controls.Remove(first);
			return document with { LayerControls = without.Insert(without.IndexOf(last) + 1, first) };
		}

		return document with { LayerControls = controls.Remove(last).Insert(controls.IndexOf(first), last) };
	}

	/// <summary>The button no longer switches to this mode. It goes if it switches to nothing else.</summary>
	public static ProfileDocument RemoveButton(ProfileDocument document, string id, string controlId) => document with
	{
		LayerControls = Keep(document.LayerControls, control =>
		{
			if (!ProfileIds.Comparer.Equals(control.Id, controlId))
			{
				return control;
			}

			return control is CycleLayersDto cycle && Without(cycle, id) is var rest && !SwitchesNowhere(rest)
				? cycle with { Layers = rest }
				: null;
		}),
	};

	private static ImmutableArray<string> Without(CycleLayersDto cycle, string id) =>
		cycle.Layers.OrEmpty().RemoveAll(layer => ProfileIds.Comparer.Equals(layer, id));

	private static ImmutableArray<LayerDto> Layers(ProfileDocument document) =>
		document.Layers is { IsDefaultOrEmpty: false } layers ? layers : [new() { Id = LayerDto.MainId }];

	// Main is the parent if nothing is set, so it stays out of the file.
	private static string? BaseOf(string parentId) => ProfileIds.IsMain(parentId) ? null : parentId;

	private static bool SwitchesNowhere(ImmutableArray<string> layers) => layers.All(ProfileIds.IsMain);

	// A list that gets empty leaves the file, and one that doesn't change stays the same instance.
	private static ImmutableArray<T>? Keep<T>(ImmutableArray<T>? items, Func<T, T?> change)
		where T : class
	{
		if (items.OrEmpty() is not { Length: > 0 } before)
		{
			return items;
		}

		var after = before.Select(change).OfType<T>().ToImmutableArray();
		return after.IsEmpty ? null : after.SequenceEqual(before) ? items : after;
	}
}
