using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Where the page shows a value that Undo or Redo has changed: for the question whether the user has seen it change, and for
/// the way there. What isn't known here has no element, and counts as not seen.
/// </summary>
public sealed record UndoneSpot
{
	/// <summary>Where it is, or was if it is gone. Null if no part of the page shows it.</summary>
	public Place? Place { get; init; }

	/// <summary>The id of the element there that shows it.</summary>
	public string? Field { get; init; }

	/// <summary>Selectors of elements that show it wherever the page is, because no other value has the same.</summary>
	public ImmutableArray<string> Elsewhere { get; init; } = [];

	/// <summary>It was added as a whole: whoever sees the place sees it.</summary>
	public bool IsWhole { get; init; }

	/// <summary>It isn't there anymore. <see cref="Place"/> says where it was.</summary>
	public bool IsGone { get; init; }

	/// <summary>The side of a blend that it is in, because the details show one at a time. Null if it is in none.</summary>
	public bool? IsPrecision { get; init; }

	/// <summary>Everything that a step has changed, what most of it is about first.</summary>
	/// <param name="here">What the page shows now.</param>
	public static ImmutableArray<UndoneSpot> Of(Workspace work, UndoneStep step, Place here)
	{
		var changes = ProfileDiff.Compare(step.Before, step.After).AsEnumerable();
		if (step.Library is var (was, now))
		{
			changes = changes.Concat(ProfileDiff.Compare(was, now));
		}

		return
		[
			..changes.Select(change => (change.Path, Spot: new Finder(work, step.Before, here).Of(change)))
				.GroupBy(static found => (Part: found.Path[0], Mode: found.Path[0] == "routes" ? found.Spot.Place?.Mode : null))
				.OrderByDescending(static group => group.Select(static found => found.Path.ElementAtOrDefault(1)).Distinct().Count())
				.SelectMany(static group => group.Select(static found => found.Spot)),
		];
	}

	/// <summary>Whether the page shows it, or has shown it until it was gone.</summary>
	/// <param name="here">What the page shows now.</param>
	/// <param name="before">What it has shown before the step.</param>
	/// <param name="showsPrecision">Which side of a blend the details show.</param>
	/// <param name="isSeen">Whether an element is in the page and not scrolled away, by its selector.</param>
	public bool IsInSight(Place here, Place? before, bool showsPrecision, Func<string, bool> isSeen)
	{
		if (IsGone)
		{
			return before is not null && IsAt(before);
		}

		return Elsewhere.Any(isSeen) || IsAt(here) && (IsPrecision is null || IsPrecision == showsPrecision) && (IsWhole || Field is not null && isSeen(ById(Field)));
	}

	/// <summary>A selector for an id, which can have any letter.</summary>
	public static string ById(string id) => By("id", id);

	private static string By(string attribute, string value) => $"[{attribute}='{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal)}']";

	private bool IsAt(Place shown) => Place is { } place && (place.Route is not null
		// The details of a route are also under those of its input and output.
		? shown.Tab is EditorTab.Routes or EditorTab.Inputs or EditorTab.Outputs && shown.Route == place.Route
		: shown.Tab == place.Tab && place.Tab switch
		{
			EditorTab.Routes => ProfileIds.Comparer.Equals(shown.Mode, place.Mode),
			EditorTab.Inputs or EditorTab.Outputs => shown.Group == place.Group && shown.Origin == place.Origin,
			EditorTab.Modifiers => shown.Modifier == place.Modifier,
			EditorTab.Devices => shown.Device == place.Device,
			_ => place.Extension is null || shown.Extension == place.Extension,
		});

	private sealed class Finder(Workspace work, ProfileDocument before, Place here)
	{
		private readonly ProfileDocument _Now = work.Document;
		private readonly Place _Blank = new() { Profile = here.Profile, Branch = here.Branch, Mode = here.Mode };

		public UndoneSpot Of(ProfileChange change) => change.Path switch
		{
			["name"] => new() { Place = _Blank with { Tab = EditorTab.Profile }, Field = "pf-name" },
			["startsIn", ..] => new() { Place = _Blank with { Tab = EditorTab.Profile }, Field = StartMode.StartsInId },
			["pausedWhile", ..] => new() { Place = _Blank with { Tab = EditorTab.Profile }, Field = StartMode.PausedId },
			["routes", var id, .. var rest] => OfRoute(id, rest),
			["curves", var id, .. var rest] => OfCurve(id, rest),
			["layers", var id, .. var rest] => OfMode(id, rest),
			["layerControls", var id, .. var rest] => OfSwitch(id, rest),
			["computed", var id, .. var rest] => OfComputed(id, rest),
			[ValueOutputEdits.Part, var id, .. var rest] => OfValueOutput(id, rest),
			["devices", var id, .. var rest] => OfDevice(id, rest, change),
			["outputs", var id, .. var rest] => OfOutput(id, rest),
			["packages", var id, .. var rest] => new()
			{
				Place = _Blank with { Tab = EditorTab.Profile, Extension = id }, IsWhole = rest.IsEmpty, IsGone = !_Now.Packages.OrEmpty().Any(package => ProfileIds.Comparer.Equals(package.Id, id)),
			},
			// The order of a list.
			["routes" or "layers" or "layerControls"] => new() { Place = _Blank },
			["devices"] => new() { Place = _Blank with { Tab = EditorTab.Devices } },
			_ => new(),
		};

		private UndoneSpot OfRoute(string id, ImmutableArray<string> rest)
		{
			if (Route(_Now, id) is not { } route)
			{
				return new() { Place = _Blank with { Mode = Route(before, id)?.Layer ?? here.Mode, Route = id }, IsGone = true };
			}

			var place = _Blank with { Mode = route.Layer, Route = route.Id };
			var row = ImmutableArray.Create($"#routes-scroll {By("data-route", route.Id)}");
			var index = _Now.Routes!.Value.IndexOf(route).ToString(CultureInfo.InvariantCulture);
			return rest switch
			{
				[] => new() { Place = place, IsWhole = true, Elsewhere = row },
				["name"] => new() { Place = place, Field = "route-name", Elsewhere = row },
				[StepsRouteDto.MorePath or StepsRouteDto.LessPath, "values", var setting, ..] when OfValue($"routes[{index}].{rest[0]}.values.{setting}", rest) is var field => new() { Place = place, Elsewhere = [ById(field)], Field = field },
				[var ofSteps, .. var inSteps] when route is StepsRouteDto && StepsFields.IdOf(ofSteps) is { } field => new() { Place = place, Field = inSteps is ["amount" or "unit"] ? $"{field}-notches" : field, Elsewhere = row },
				["source"] or ["source", "device" or "axis" or "button" or "hat" or "direction" or "source" or "key" or "kind"] => new() { Place = place, Field = "origin-in", Elsewhere = row },
				["source", "mode"] => new() { Place = place, Field = IsOfMouse(route) ? "p-gives" : "p-range" },
				["source", "countsPerUnit"] => new() { Place = place, Field = "p-counts" },
				["source", "recenter", ..] => new() { Place = place, Field = "p-center" },
				["source", "deadzone"] => new() { Place = place, Field = "p-deadzone" },
				["source", "invert"] => new() { Place = place, Field = "p-invert" },
				["source", "base"] => new() { Place = place, Field = "reads-source" },
				["source", "how" or "ms" or "pulseMs" or "settings"] => new() { Place = place, Field = PressWays.FieldOf("p-when", rest) },
				["source", ..] => new() { Place = place },
				["repeat", "pauseMs" or "settings"] => new() { Place = place, Field = rest[1] == "settings" ? "macro-settings" : "macro-pause" },
				["target", "values", var setting, ..] when OfValue($"routes[{index}].target.values.{setting}", rest) is var field => new() { Place = place, Elsewhere = [ById(field)], Field = field },
			["target", "amount" or "unit"] => new() { Place = place, Field = "p-notches" },
				["target", ..] => new() { Place = place, Field = "origin-out", Elsewhere = row },
				["unit"] => new() { Place = place, Field = "p-fine-steps" },
				["first" or "second", "source"] or ["first" or "second", "source", "device" or "axis"] => new() { Place = place, Field = rest[0] == "first" ? "origin-in" : "origin-in2" },
				["onPress"] => new() { Place = place, Field = "macro-press" },
				["onRelease"] => new() { Place = place, Field = "macro-release" },
				_ when ModifierSlots.OpenedFor(route, rest) is { } opened => OfMerged(place, route, opened, rest, row),
				["modifier"] or ["modifier", "curve" or "kind"] => new() { Place = place, Field = "curve-select", Elsewhere = row },
				["modifier", "values", var setting, ..] when OfValue($"routes[{index}].modifier.values.{setting}", rest) is var field => new() { Place = place, Elsewhere = [ById(field)], Field = field },
				_ when StagePlace.Of(_Now, route, rest) is { } found => new() { Place = place with { Stage = found.Stage }, Field = found.Field },
				["modifier", .. var inside] => OfModifier(place, inside),
				["zones", _] => new() { Place = place, Field = "zone-strip" },
				["zones", var zone, "target", "values", var setting, ..] when route is ZonesRouteDto zoned && zoned.Zones.ToList().FindIndex(other => ProfileIds.Comparer.Equals(other.Id, zone)) is >= 0 and var at
				&& OfValue(string.Create(CultureInfo.InvariantCulture, $"routes[{index}].zones[{at}].target.values.{setting}"), rest) is var field => new() { Place = place, Elsewhere = [ById(field)], Field = field },
			["zones", var zone, var setting, ..] => new() { Place = place, Field = ZoneField(route, zone, setting, rest.ElementAtOrDefault(3)) },
				["switchAxes", ..] => new() { Place = place, Field = "fine-levers" },
				["coarse" or "increase", ..] => new() { Place = place, Field = "origin-out" },
				["fine" or "decrease", ..] => new() { Place = place, Field = "origin-out2" },
				[ModifierSlots.Lower or ModifierSlots.Upper, "modifier", ..] => new() { Place = place, Field = $"stage-select-{rest[0]}" },
				[ModifierSlots.Lower or ModifierSlots.Upper, "invert"] => new() { Place = place, Field = $"s-invert-{rest[0]}" },
				[ModifierSlots.Lower or ModifierSlots.Upper, ..] => new() { Place = place, Field = rest[0] == ModifierSlots.Lower ? "origin-out" : "origin-out2", Elsewhere = row },
				["splitAt"] => new() { Place = place, Field = "s-split" },
				["gap" or "travel"] => new() { Place = place, Field = $"s-{rest[0]}" },
				["scale" or "offset" or "sensitivity"] => new() { Place = place, Field = $"p-{rest[0]}" },
				["fineScale" or "fineDeadzone"] => new() { Place = place, Field = rest[0] == "fineScale" ? "f-scale" : "f-deadzone" },
				["hysteresis"] => new() { Place = place, Field = "f-hysteresis" },
				["switchThreshold"] => new() { Place = place, Field = "f-threshold" },
				[var other] when route is AbsoluteRelativeRouteDto => new() { Place = place, Field = $"r-{other}" },
				_ => new() { Place = place },
			};
		}

		/// <summary>One of the modifiers of a merged axis, which has to be opened first.</summary>
		private UndoneSpot OfMerged(Place place, RouteDto route, string opened, ImmutableArray<string> rest, ImmutableArray<string> row)
		{
			var slot = opened == ModifierSlots.First ? string.Empty : opened;
			var (key, inside) = (ModifierSlots.KeyOf(slot), rest[(rest.IndexOf("modifier") + 1)..]);
			if (StagePlace.Of(_Now, route, rest) is { } found)
			{
				return new() { Place = place with { Stage = found.Stage ?? opened }, Field = found.Field };
			}

			var there = place with { Stage = opened };
			if (inside is ["values", var setting, ..])
			{
				var field = OfValue($"{ModifierStages.Path(_Now, route, slot)}.values.{setting}", ["modifier", ..inside]);
				return new() { Place = there, Elsewhere = [ById(field)], Field = field };
			}

			return inside switch
			{
				["steps", ..] => new() { Place = there, Field = $"stage-steps{key}" },
				[var number] when CurveNumbers.IdOf(number, key) is { } ofCurve => new() { Place = there, Field = ofCurve },
				_ => new() { Place = there, Field = $"stage-select{key}", Elsewhere = inside.IsEmpty ? row : [] },
			};
		}

		private static bool IsOfMouse(RouteDto route) => (route switch
		{
			FineAxisRouteDto fine => fine.Source,
			ZonesRouteDto zones => zones.Source,
			StepsRouteDto steps => steps.Source,
			_ => RouteModifier.Source(route),
		}) is MouseAxisSourceDto;

		/// <summary>The field of a setting of own code, or the one in it that has what was changed.</summary>
		/// <param name="path">Where the setting is.</param>
		/// <param name="rest">Up to the change, with "values" or "settings" before the name of the setting.</param>
		private static string OfValue(string path, ImmutableArray<string> rest)
		{
			var inner = rest.ElementAtOrDefault(rest.IndexOf(rest[0] is "modifier" or "target" or "zones" or StepsRouteDto.MorePath or StepsRouteDto.LessPath ? "values" : rest[0]) + 2);
			return CustomText.FieldId(path) + CustomText.PartOf(inner);
		}

		/// <param name="inside">The path in the modifier.</param>
		private static UndoneSpot OfModifier(Place place, ImmutableArray<string> inside) => inside switch
		{
			["normal" or "precision", .. var side] => new() { Place = place, IsPrecision = inside[0] == "precision", Field = side is [var setting] && SettingField(setting) is { } field ? field : "side-select" },
			["steps", ..] => new() { Place = place, Field = "stage-steps" },
			["factors", ..] => new() { Place = place, Field = "blend-lever" },
			[var setting] => new() { Place = place, Field = SettingField(setting) },
			_ => new() { Place = place },
		};

		private static string? SettingField(string setting) => setting switch
		{
			"max" or "exponent" or "saturation" => $"p-{setting}",
			"linearShare" => "p-linear",
			_ => null,
		};

		private static string? ZoneField(RouteDto route, string zone, string setting, string? inner)
		{
			var index = route is ZonesRouteDto zones ? zones.Zones.ToList().FindIndex(other => ProfileIds.Comparer.Equals(other.Id, zone)) : -1;
			var field = ProblemField.OfZone(setting, inner);
			return index < 0 || field is null ? null : string.Create(CultureInfo.InvariantCulture, $"zone-{index}-{field}");
		}

		private UndoneSpot OfCurve(string id, ImmutableArray<string> rest)
		{
			if (_Now.Curves?.ContainsKey(id) != true)
			{
				if (here.Tab == EditorTab.Modifiers)
				{
					return new() { Place = InTab(), IsGone = true };
				}

				// Where it was, if the route is still there.
				return new() { Place = before.Routes.OrEmpty().FirstOrDefault(route => DetailsCurves.IsUsedBy(before, route, id) && Route(_Now, route.Id) is not null) is { } user ? _Blank with { Mode = user.Layer, Route = user.Id } : InTab(), IsGone = true };
			}

			// The details of any route that uses it show it. The one that is open comes first.
			var isOpen = here.Tab != EditorTab.Modifiers && work.Route is { } open && DetailsCurves.IsUsedBy(_Now, open, id);
			if (here.Tab == EditorTab.Modifiers || !isOpen && ProblemPlace.OfCurve(work, id) is null)
			{
				return OfTab(id, rest);
			}

			var place = isOpen ? _Blank with { Route = work.RouteId, Stage = DetailsCurves.StageOf(_Now, work.Route!, id) } : ProblemPlace.OfCurve(work, id) is { } first ? first with { Branch = here.Branch } : null;
			if (place is null || Route(_Now, place.Route!) is not { } route)
			{
				return new();
			}

			var modifier = RouteModifier.Get(route);
			var isDirect = Is(modifier);
			var blend = (modifier is CurveReferenceDto shared ? _Now.Curves.GetValueOrDefault(shared.Curve) : modifier) as BlendedCurveDto;
			bool? isPrecision = isDirect ? null : Is(blend?.Normal) ? false : Is(blend?.Precision) ? true : null;
			var row = isDirect ? ImmutableArray.Create($"#routes-scroll {By("data-route", route.Id)}") : [];
			return rest switch
			{
				[] => new() { Place = place, Field = "curve-select", Elsewhere = row },
				["name"] => new() { Place = place, Field = isDirect ? "shared-name" : "side-name", IsPrecision = isPrecision, Elsewhere = row },
				["values", var setting, ..] when OfValue($"curves.{id}.values.{setting}", rest) is var field => new() { Place = place, Elsewhere = [ById(field)], Field = field },
				_ when isDirect && StagePlace.In(_Now, modifier, rest) is { } found => new() { Place = place with { Stage = found.Stage ?? place.Stage }, Field = found.Field },
				_ when isDirect => OfModifier(place, rest),
				[var setting] when isPrecision is not null => new() { Place = place, Field = SettingField(setting), IsPrecision = isPrecision },
				_ => new() { Place = place },
			};

			bool Is(ModifierDto? other) => other is CurveReferenceDto reference && ProfileIds.Comparer.Equals(reference.Curve, id);

			Place InTab() => _Blank with { Tab = EditorTab.Modifiers, Modifier = id };
		}

		/// <summary>A shared modifier in the tab that lists them.</summary>
		private UndoneSpot OfTab(string id, ImmutableArray<string> rest)
		{
			var place = _Blank with { Tab = EditorTab.Modifiers, Modifier = id };
			var row = ImmutableArray.Create($"#modifiers-scroll {By("data-modifier", id)}");
			return rest switch
			{
				[] => new() { Place = place, IsWhole = true, Elsewhere = row },
				["name"] => new() { Place = place, Field = "shared-name", Elsewhere = row },
				["values", var setting, ..] when OfValue($"curves.{id}.values.{setting}", rest) is var field => new() { Place = place, Elsewhere = [ById(field)], Field = field },
				_ when StagePlace.In(_Now, new CurveReferenceDto { Curve = id }, rest) is { } found => new() { Place = place with { Stage = found.Stage }, Field = found.Field },
				_ => OfModifier(place, rest),
			};
		}

		private UndoneSpot OfMode(string id, ImmutableArray<string> rest)
		{
			if (ModeTree.Find(_Now.Layers ?? [], id) is null && !ProfileIds.IsMain(id))
			{
				return new() { Place = _Blank with { Mode = id }, IsGone = true };
			}

			var place = _Blank with { Mode = id };
			return rest switch
			{
				[] => new() { Place = place, IsWhole = true, Elsewhere = here.Tab == EditorTab.Routes ? [$"#mode-tree {By("data-mode", id)}"] : [] },
				["name"] => new() { Place = place, Field = "mode-name" },
				["base"] => new() { Place = place, Field = "mode-parent" },
				["hideSameSource"] => new() { Place = place, Field = "mode-hide-input" },
				["hideSameTarget"] => new() { Place = place, Field = "mode-hide" },
				["takesOverNothing"] => new() { Place = place, Field = "mode-alone" },
				["onActivated"] => new() { Place = place, Field = "mode-enter" },
				["onDeactivated"] => new() { Place = place, Field = "mode-leave" },
				["blocks"] => OfBlocks(place),
				_ => new() { Place = place },
			};
		}

		/// <summary>What the open route or input says about being blocked.</summary>
		private UndoneSpot OfBlocks(Place place)
		{
			var (was, now) = (Blocks(before), Blocks(_Now));
			var changed = was.Except(now).Concat(now.Except(was)).ToList();
			if (changed is not [var block])
			{
				return new() { Place = place };
			}

			if (block.Route is { } route)
			{
				return Route(_Now, route) is null ? new() { Place = place } : new() { Place = place with { Route = route }, Field = "band" };
			}

			var text = new RouteText(_Now);
			var end = block switch { { Axis: { } axis } => text.Source(axis), { Button: { } button } => text.Source(button), _ => null };
			return end is not null && ControlsModel.Find(work, end) is { } spot
				? new() { Place = place with { Tab = EditorTab.Inputs, Group = spot.Group, Origin = spot.Origin }, Field = "input-block" }
				: new() { Place = place };

			ImmutableArray<BlockDto> Blocks(ProfileDocument document) => (ModeTree.Find(document.Layers ?? [], place.Mode)?.Blocks).OrEmpty();
		}

		private UndoneSpot OfSwitch(string id, ImmutableArray<string> rest)
		{
			var control = Find(_Now);
			var modes = (control ?? Find(before)) switch
			{
				HoldLayerDto hold => [hold.Layer],
				CycleLayersDto cycle => cycle.Layers.OrEmpty(),
				_ => ImmutableArray<string>.Empty,
			};
			var place = _Blank with { Mode = modes.FirstOrDefault(mode => ProfileIds.Comparer.Equals(mode, here.Mode)) ?? modes.FirstOrDefault() ?? LayerDto.MainId };

			// Each button has a line in the setup of its mode, with all there is to say about it.
			return new() { Place = place, IsGone = control is null, Field = control is null ? null : ModeBacks.FieldOf(_Now, place.Mode, control) };

			LayerControlDto? Find(ProfileDocument document) => document.LayerControls.OrEmpty().FirstOrDefault(other => ProfileIds.Comparer.Equals(other.Id, id));
		}

		private UndoneSpot OfComputed(string id, ImmutableArray<string> rest)
		{
			var isGone = _Now.Computed?.ContainsKey(id) != true;
			var document = isGone ? before : _Now;
			var isState = States.Find(document, id) is not null;
			var place = _Blank with { Tab = EditorTab.Inputs, Group = ComputedInputs.GroupOf(document, id), Origin = ComputedInputs.Origin(id) };
			if (!isGone && isState)
			{
				// One that isn't listed is at its axis.
				place = PickerStates.PlaceOf(work, id) with { Mode = place.Mode, Branch = place.Branch };
			}

			if (isGone || rest.IsEmpty)
			{
				return new() { Place = place, IsGone = isGone, IsWhole = !isGone };
			}

			if (rest is ["name"])
			{
				return new() { Place = place, Field = isState ? "state-name" : "computed-name", Elsewhere = AtRoute(place.Group, place.Origin, isOutput: false) };
			}

			if (rest is not ["settings", var setting, ..])
			{
				return new() { Place = place };
			}

			if (isState && setting is BuiltInSources.Settings.Axis or BuiltInSources.Settings.Button)
			{
				return new() { Place = place, Field = "state-input" };
			}

			var field = OfValue($"{ComputedInputs.Path(id)}.settings.{setting}", rest);
			return new() { Place = place, Field = field, Elsewhere = [ById(field)] };
		}

		private UndoneSpot OfValueOutput(string id, ImmutableArray<string> rest)
		{
			var place = _Blank with { Tab = EditorTab.Outputs, Group = ControlsModel.ExtensionsGroup, Origin = ValueOutputEdits.Origin(id) };
			if (ValueOutputEdits.Find(_Now, id) is not { } output)
			{
				return new() { Place = place, IsGone = true };
			}

			var path = ValueOutputEdits.Path(_Now, id);
			var rule = rest is ["rules", var which, ..] ? output.Rules.OrEmpty().ToList().FindIndex(one => ProfileIds.Comparer.Equals(one.Id, which)).ToString(CultureInfo.InvariantCulture) : null;
			return rest switch
			{
				[] => new() { Place = place, IsWhole = true },
				["name"] => new() { Place = place, Field = "value-output-name" },
				["values", var setting, ..] when OfValue($"{path}.values.{setting}", rest) is var field => new() { Place = place, Field = field, Elsewhere = [ById(field)] },
				["rules", _, "when", ..] => new() { Place = place, Field = $"rule-{rule}-when" },
				["rules", _, "value", ..] => new() { Place = place, Field = CustomText.FieldId($"{path}.rules[{rule}].value") },
				["rules", _] when rule is not "-1" => new() { Place = place, Field = $"rule-{rule}" },
				["rules", ..] => new() { Place = place, Field = "value-rules" },
				_ => new() { Place = place },
			};
		}

		private UndoneSpot OfDevice(string alias, ImmutableArray<string> rest, ProfileChange change)
		{
			var place = _Blank with { Tab = EditorTab.Devices, Device = PlaceText.DeviceKey(alias) };
			if (_Now.Devices?.ContainsKey(alias) != true)
			{
				return new() { Place = place, IsGone = true };
			}

			switch (rest)
			{
				case []:
					return new() { Place = place, IsWhole = true };
				case ["name"]:
					return new() { Place = place, Field = "device-name" };
				case ["identities", ..]:
					return new() { Place = place, Field = "device-assign" };
				case ["groups", var group, ..] when rest is [_, _] or [_, _, "name"]:
					return new() { Place = place, Field = ProblemField.GroupId(group) };
				case ["ui", DevicePictures.Key, ..]:
					return new() { Place = place, Field = "pictures", Elsewhere = ProfileIds.Comparer.Equals(PicturesView.Of(work).Device, alias) ? ["#pictures:not(.hidden)"] : [] };
				case ["axes", var measured, ..] when rest is [_, _, "ends", ..] || rest.Length == 2 && Has(change, "ends"):
					var line = AxisMeasuring.IdOf(alias, measured);
					return new() { Place = place, Field = line, Elsewhere = [ById(line)] };
				case ["axes", var axis, ..] when rest is [_, _, "neutral", ..] || rest.Length == 2 && Has(change, "neutral"):
					var field = ProblemField.RestId(alias, axis);
					return new() { Place = place, Field = field, Elsewhere = [ById(field)] };
			}

			return InputOf(rest) is { } input
				? OfName(EditorTab.Inputs, ControlsModel.DeviceGroup(alias), InputNames.Word(InputNames.Lead(_Now.Devices[alias], input)))
				: new() { Place = place };
		}

		/// <summary>An axis can come with a name, a range, measured ends or several of them.</summary>
		private static bool Has(ProfileChange change, string part) => new[] { change.Before, change.After }.Any(json => json is not null && JsonNode.Parse(json) is JsonObject axis && axis.ContainsKey(part));

		private static DeviceInput? InputOf(ImmutableArray<string> path) => path switch
		{
			["axes", var name, ..] when path is [_, _] or [_, _, "name"] && Enum.TryParse<Axis>(name, ignoreCase: true, out var axis) => DeviceInput.Of(axis),
			["buttons", var name, ..] when path is [_, _] or [_, _, "name"] && int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var button) => DeviceInput.OfButton(button),
			["hats", var name, "directions", var way, ..] when int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var hat) && HatDto.TryParseDirection(way, out var direction) => DeviceInput.OfHat(hat, direction),
			_ => null,
		};

		private UndoneSpot OfOutput(string id, ImmutableArray<string> rest)
		{
			var place = _Blank with { Tab = EditorTab.Devices, Device = PlaceText.OutputKey(id) };
			if (_Now.Outputs?.ContainsKey(id) != true)
			{
				return new() { Place = place, IsGone = true };
			}

			return rest switch
			{
				[] => new() { Place = place, IsWhole = true },
				["name"] => new() { Place = place, Field = "device-name" },
				["deviceId"] => new() { Place = place, Field = "device-assign" },
				["buttonCount"] => new() { Place = place, Field = "device-buttons" },
				["hatCount"] => new() { Place = place, Field = "device-hat-count" },
				["hatNames", var name, "directions", var way, ..] when int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var hat) && HatDto.TryParseDirection(way, out var direction) =>
					OfName(EditorTab.Outputs, ControlsModel.DeviceGroup(id), RouteText.HatName(hat, direction)),
				["axisNames", var name] when Enum.TryParse<Axis>(name, ignoreCase: true, out var axis) => OfName(EditorTab.Outputs, ControlsModel.DeviceGroup(id), ControlsModel.Label(axis)),
				["buttonNames", var name] when int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var button) => OfName(EditorTab.Outputs, ControlsModel.DeviceGroup(id), ControlsModel.ButtonLabel(button)),
				["atStart", var name] when ControlNames.TryParseAxis(name, out var started) => new()
				{
					Place = _Blank with { Tab = EditorTab.Outputs, Group = ControlsModel.DeviceGroup(id), Origin = ControlsModel.Label(started) }, Field = "at-start",
				},
				["smoothed", var name, .. var number] when ControlNames.TryParseAxis(name, out var smoothed) => new()
				{
					Place = _Blank with { Tab = EditorTab.Outputs, Group = ControlsModel.DeviceGroup(id), Origin = ControlsModel.Label(smoothed) },
					Field = number is [var setting, ..] && SmoothingFields.Find(setting) is { } found ? $"{found.Id}-output" : _Now.Outputs[id].SmoothingOf(smoothed) is null ? "smooth-output" : "smooth-over-output",
				},
				_ => new() { Place = place },
			};
		}

		/// <summary>The name of an input or output. The line of the selected one shows it, and so do the details of a route that uses it.</summary>
		private UndoneSpot OfName(EditorTab tab, string group, string origin) => new()
		{
			Place = _Blank with { Tab = tab, Group = group, Origin = origin }, Field = "control-selected", Elsewhere = AtRoute(group, origin, tab == EditorTab.Outputs),
		};

		private ImmutableArray<string> AtRoute(string? group, string? origin, bool isOutput) =>
			work.Route is { } route && ControlsModel.Find(work, route, isOutput) == (group, origin) ? [isOutput ? "#nmOut" : "#nmIn"] : [];

		private static RouteDto? Route(ProfileDocument document, string id) => document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id));
	}
}