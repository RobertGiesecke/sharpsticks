using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A round deadzone needs both axes of a stick, so both of their routes should have the same one.</summary>
public static class RoundDeadzones
{
	/// <summary>The routes of the other axis, in the same mode, that can have one.</summary>
	public static ImmutableArray<RouteDto> RoutesOf(ProfileDocument document, RouteDto route, RoundDeadzoneDto deadzone) =>
	[
		..document.Routes.OrEmpty().Where(other => !ReferenceEquals(other, route) && ProfileIds.Comparer.Equals(other.Layer, route.Layer) && (RouteModifier.Has(other) || other is FineAxisRouteDto)
		                                           && RouteReading.InputAxis(other) is { } source && DetailsInput.Key(source) is { Length: > 0 } key && key == DetailsInput.Key(deadzone.Other)),
	];

	/// <summary>Whether a route has the same deadzone already, with this route's input as the other axis.</summary>
	public static bool HasSame(RouteDto other, RouteDto route, RoundDeadzoneDto deadzone) =>
		RouteReading.InputAxis(route) is { } source && Equals(With(other, source, deadzone), other);

	/// <summary>The round deadzone that a route of the other axis has with this route's input. Null if it has none.</summary>
	public static RoundDeadzoneDto? Known(RouteDto other, RouteDto route)
	{
		var key = RouteReading.InputAxis(route) is { } source ? DetailsInput.Key(source) : null;
		return ModifierStages.Get(other, string.Empty) switch
		{
			RoundDeadzoneDto known when Is(known) => known,
			ModifierChainDto { Name: null } chain => chain.Steps.OrEmpty().OfType<RoundDeadzoneDto>().FirstOrDefault(Is),
			_ => null,
		};

		bool Is(RoundDeadzoneDto known) => DetailsInput.Key(known.Other) == key;
	}

	/// <summary>The profile with the same deadzone in the routes of the other axis.</summary>
	public static ProfileDocument ForBoth(ProfileDocument document, string routeId, RoundDeadzoneDto deadzone)
	{
		if (document.Routes.OrEmpty().FirstOrDefault(known => known.Id == routeId) is not { } route || RouteReading.InputAxis(route) is not { } source)
		{
			return document;
		}

		return RoutesOf(document, route, deadzone).Aggregate(document, (now, other) => RouteModifier.Replace(now, other.Id, current => With(current, source, deadzone)));
	}

	/// <summary>Before everything else that the route has: a curve comes after the deadzone.</summary>
	public static ModifierDto First(ModifierDto? modifier, RoundDeadzoneDto deadzone) => modifier switch
	{
		null => deadzone,
		CurveDto plain when plain == new CurveDto() => deadzone,
		ModifierChainDto { Name: null } chain => chain with { Steps = chain.Steps.OrEmpty().Insert(0, deadzone) },
		_ => new ModifierChainDto { Steps = [deadzone, modifier] },
	};

	private static RouteDto With(RouteDto route, AxisSourceDto source, RoundDeadzoneDto deadzone)
	{
		var key = DetailsInput.Key(source);
		var wanted = new RoundDeadzoneDto { Other = Plain(source), Inner = deadzone.Inner, Outer = deadzone.Outer };
		var modifier = ModifierStages.Get(route, string.Empty);
		var changed = modifier switch
		{
			RoundDeadzoneDto known when IsIt(known) => Same(known),
			ModifierChainDto { Name: null } chain when chain.Steps.OrEmpty().Any(static step => step is RoundDeadzoneDto) && chain.Steps.FirstOrDefault(step => step is RoundDeadzoneDto known && IsIt(known)) is RoundDeadzoneDto known =>
				Equals(Same(known), known) ? chain : chain with { Steps = chain.Steps.Replace(known, Same(known)) },
			_ => First(modifier, wanted),
		};
		return ReferenceEquals(changed, modifier) ? route : ModifierStages.Set(route, string.Empty, changed);

		bool IsIt(RoundDeadzoneDto known) => DetailsInput.Key(known.Other) == key;

		RoundDeadzoneDto Same(RoundDeadzoneDto known) => known with { Inner = deadzone.Inner, Outer = deadzone.Outer };
	}

	/// <summary>An axis as the other one of a deadzone. What the route has set for it stays there, except for the range.</summary>
	public static AxisSourceDto Plain(AxisSourceDto source) => source switch
	{
		DeviceAxisSourceDto axis => axis with { Deadzone = null, Invert = null },
		ComputedAxisSourceDto computed => computed with { Deadzone = null, Invert = null },
		_ => source,
	};
}
