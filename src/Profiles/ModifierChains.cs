using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>What there is to know about several modifiers one after the other in a profile.</summary>
internal static class ModifierChains
{
	/// <summary>As in the validator: more than that is a shared modifier that uses itself.</summary>
	private const int MostNested = 32;

	/// <summary>
	/// The steps as they run, and as <see cref="LiveSteps"/> counts them: those of a list inside of the list are among the
	/// others, also those of a shared one. A modifier that is no list is one step, and none is no step.
	/// </summary>
	public static ImmutableArray<ModifierDto> StepsThatRun(ProfileDocument document, ModifierDto? modifier)
	{
		var steps = ImmutableArray.CreateBuilder<ModifierDto>();
		Add(modifier, 0);
		return steps.DrainToImmutable();

		void Add(ModifierDto? next, int depth)
		{
			// What a shared one is matters only if it is a list.
			var resolved = next;
			for (; resolved is CurveReferenceDto reference && depth < MostNested; depth++)
			{
				resolved = document.Curves?.GetValueOrDefault(reference.Curve);
			}

			if (resolved is ModifierChainDto chain && depth < MostNested)
			{
				foreach (var step in chain.Steps.OrEmpty())
				{
					Add(step, depth + 1);
				}
			}
			else if (next is not null)
			{
				steps.Add(next);
			}
		}
	}

	/// <summary>Finds out whether there are any, because an app from before can't read that.</summary>
	public static bool IsIn(ProfileDocument document)
	{
		foreach (var route in document.Routes.OrEmpty())
		{
			if (IsIn(route))
			{
				return true;
			}
		}

		foreach (var layer in document.Layers.OrEmpty())
		{
			if (IsIn(layer.OnActivated) || IsIn(layer.OnDeactivated))
			{
				return true;
			}
		}

		if (document.Curves is { } curves)
		{
			foreach (var (_, modifier) in curves)
			{
				if (IsIn(modifier))
				{
					return true;
				}
			}
		}

		if (document.Computed is { } computed)
		{
			foreach (var (_, source) in computed)
			{
				if (IsIn(source.Settings))
				{
					return true;
				}
			}
		}

		return false;
	}

	private static bool IsIn(RouteDto route) => route switch
	{
		AxisRouteDto axis => IsIn(axis.Modifier),
		AxisToMouseRouteDto mouse => IsIn(mouse.Modifier),
		AxisToScrollRouteDto scroll => IsIn(scroll.Modifier),
		MergedAxisRouteDto merged => IsIn(merged.First.Modifier) || IsIn(merged.Second.Modifier),
		FineAxisRouteDto fine => IsIn(fine.Modifier) || IsIn(fine.SwitchAxes.OrEmpty()),
		MacroRouteDto macro => IsIn(macro.OnPress) || IsIn(macro.OnRelease),
		_ => false,
	};

	private static bool IsIn(ImmutableArray<ModifierDto> modifiers)
	{
		foreach (var modifier in modifiers.OrEmpty())
		{
			if (IsIn(modifier))
			{
				return true;
			}
		}

		return false;
	}

	private static bool IsIn(ModifierDto? modifier) => modifier switch
	{
		ModifierChainDto => true,
		BlendedCurveDto blended => IsIn(blended.Normal) || IsIn(blended.Precision) || IsIn(blended.FactorCurve) || IsIn(blended.Factors),
		WhenPressedDto whenPressed => IsIn(whenPressed.Pressed) || IsIn(whenPressed.NotPressed),
		AxisValueDto axisValue => IsIn(axisValue.Modifier),
		CustomModifierDto custom => IsIn(custom.Values),
		_ => false,
	};

	private static bool IsIn(ImmutableArray<MacroActionDto>? actions)
	{
		foreach (var action in actions.OrEmpty())
		{
			if (action is CustomActionDto custom && IsIn(custom.Values))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>The settings of a custom type can have modifiers anywhere. They are written there as everywhere else.</summary>
	private static bool IsIn(JsonNode? node)
	{
		switch (node)
		{
			case JsonObject map:
				foreach (var (name, value) in map)
				{
					if (name == ProfileJson.Discriminator && value is JsonValue kind && kind.TryGetValue<string>(out var text) && text == ModifierChainDto.Kind
					    || IsIn(value))
					{
						return true;
					}
				}

				return false;
			case JsonArray list:
				foreach (var item in list)
				{
					if (IsIn(item))
					{
						return true;
					}
				}

				return false;
			default:
				return false;
		}
	}
}