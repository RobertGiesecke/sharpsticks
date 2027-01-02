using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// Everything in a profile that is of a kind: routes, inputs, outputs, modifiers, steps and what switches modes, also those inside of others. For
/// whoever asks whether a profile has something anywhere. It makes no text of the profile, because every save asks.
/// </summary>
internal static class DocumentParts
{
	/// <returns>The records, and for the settings of custom types and states each object in there that has a kind.</returns>
	public static List<object> Of(ProfileDocument document)
	{
		var found = new List<object>();
		foreach (var route in document.Routes.OrEmpty())
		{
			Add(route, found);
		}

		foreach (var layer in document.Layers.OrEmpty())
		{
			Add(layer.OnActivated, found);
			Add(layer.OnDeactivated, found);
			foreach (var block in layer.Blocks.OrEmpty())
			{
				Add(block.Axis, found);
				Add(block.Button, found);
			}
		}

		foreach (var control in document.LayerControls.OrEmpty())
		{
			found.Add(control);
			Add(control.Source, found);
		}

		foreach (var (_, curve) in document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty)
		{
			Add(curve, found);
		}

		foreach (var (_, source) in document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty)
		{
			found.Add(source);
			Add(source.Settings, found);
		}

		foreach (var output in document.ValueOutputs.OrEmpty())
		{
			foreach (var rule in output.Rules.OrEmpty())
			{
				Add((rule.When as InputConditionDto)?.Source, found);
				Add(rule.Along, found);
			}
		}

		foreach (var mark in document.ReadBack.OrEmpty())
		{
			found.Add(mark);
		}

		Add(document.PausedWhile, found);
		return found;
	}

	private static void Add(RouteDto route, List<object> found)
	{
		found.Add(route);
		switch (route)
		{
			case ButtonRouteDto button:
				Add(button.Source, found);
				Add(button.Target, found);
				break;
			case AxisRouteDto axis:
				Add(axis.Source, found);
				Add(axis.Modifier, found);
				break;
			case ZonesRouteDto zones:
				Add(zones.Source, found);
				foreach (var zone in zones.Zones.OrEmpty())
				{
					found.Add(zone);
					Add(zone.Target, found);
				}

				break;
			case StepsRouteDto steps:
				Add(steps.Source, found);
				Add(steps.More, found);
				Add(steps.Less, found);
				break;
			case AxisToMouseRouteDto mouse:
				Add(mouse.Source, found);
				Add(mouse.Modifier, found);
				break;
			case AxisToScrollRouteDto scroll:
				Add(scroll.Source, found);
				Add(scroll.Modifier, found);
				break;
			case MacroRouteDto macro:
				Add(macro.Source, found);
				Add(macro.OnPress, found);
				Add(macro.OnRelease, found);
				break;
			case MergedAxisRouteDto merged:
				Add(merged.First.Source, found);
				Add(merged.First.Modifier, found);
				Add(merged.Second.Source, found);
				Add(merged.Second.Modifier, found);
				Add(merged.Modifier, found);
				break;
			case FineAxisRouteDto fine:
				Add(fine.Source, found);
				Add(fine.Modifier, found);
				Add(fine.SwitchAxes.OrEmpty(), found);
				break;
			case AbsoluteRelativeRouteDto relative:
				Add(relative.Source, found);
				break;
			case SplitAxisRouteDto split:
				Add(split.Source, found);
				Add(split.Lower.Modifier, found);
				Add(split.Upper.Modifier, found);
				break;
			case UnsupportedRouteDto unsupported:
				Add(unsupported.Axis, found);
				Add(unsupported.Button, found);
				break;
		}
	}

	private static void Add(AxisSourceDto? source, List<object> found)
	{
		if (source is null)
		{
			return;
		}

		found.Add(source);
		if (source is MouseAxisSourceDto mouse)
		{
			Add(mouse.Recenter, found);
		}
	}

	private static void Add(ButtonSourceDto? source, List<object> found)
	{
		if (source is null)
		{
			return;
		}

		found.Add(source);
		switch (source)
		{
			case PressSourceDto press:
				Add(press.Source, found);
				Add(press.While, found);
				break;
			case NotSourceDto not:
				Add(not.Source, found);
				break;
			case GroupSourceDto group:
				foreach (var part in group.Parts.OrEmpty())
				{
					Add(part, found);
				}

				break;
			case CompareSourceDto compare:
				Add(compare.Value, found);
				Add(compare.Other, found);
				break;
			case RangeSourceDto range:
				Add(range.Value, found);
				Add(range.Lower.Other, found);
				Add(range.Upper.Other, found);
				break;
		}
	}

	private static void Add(ButtonTargetDto? target, List<object> found)
	{
		if (target is not null)
		{
			found.Add(target);
			Add((target as CustomButtonTargetDto)?.Values, found);
		}
	}

	private static void Add(ImmutableArray<ModifierDto> modifiers, List<object> found)
	{
		foreach (var modifier in modifiers)
		{
			Add(modifier, found);
		}
	}

	private static void Add(ModifierDto? modifier, List<object> found)
	{
		if (modifier is null)
		{
			return;
		}

		found.Add(modifier);
		switch (modifier)
		{
			case ModifierChainDto chain:
				Add(chain.Steps.OrEmpty(), found);
				break;
			case BlendedCurveDto blended:
				Add(blended.Normal, found);
				Add(blended.Precision, found);
				Add(blended.FactorCurve, found);
				Add(blended.Factors.OrEmpty(), found);
				break;
			case WhenPressedDto whenPressed:
				foreach (var button in whenPressed.Buttons.OrEmpty())
				{
					Add(button, found);
				}

				Add(whenPressed.Pressed, found);
				Add(whenPressed.NotPressed, found);
				break;
			case AxisValueDto axisValue:
				Add(axisValue.Source, found);
				Add(axisValue.Modifier, found);
				break;
			case RoundDeadzoneDto deadzone:
				Add(deadzone.Other, found);
				break;
			case TrimDto trim:
				Add(trim.Hold, found);
				Add(trim.More, found);
				Add(trim.Less, found);
				Add(trim.Reset, found);
				break;
			case CustomModifierDto custom:
				Add(custom.Values, found);
				break;
		}
	}

	private static void Add(ImmutableArray<MacroActionDto>? actions, List<object> found)
	{
		foreach (var action in actions.OrEmpty())
		{
			found.Add(action);
			Add((action as ICustomDto)?.Values, found);
		}
	}

	private static void Add(JsonNode? node, List<object> found)
	{
		switch (node)
		{
			case JsonObject map:
				if (KindOf(map) is not null)
				{
					found.Add(map);
				}

				foreach (var (_, value) in map)
				{
					Add(value, found);
				}

				break;
			case JsonArray list:
				foreach (var item in list)
				{
					Add(item, found);
				}

				break;
		}
	}

	/// <summary>The kind of an object in the settings of a custom type. Null for everything else.</summary>
	public static string? KindOf(object part) =>
		part is JsonObject map && map[ProfileJson.Discriminator] is JsonValue stored && stored.TryGetValue<string>(out var kind) ? kind : null;
}
