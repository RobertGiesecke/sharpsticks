using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Which value of the profile a field of the page is for.</summary>
public static class EditedValue
{
	private const string ValuesPart = "values";

	// What a computed input calls its values.
	private const string SettingsPart = "settings";
	private const string ZoneField = "zone-";

	/// <summary>The path as in <see cref="ProfileChange.Path"/>. Empty for a field that isn't known here.</summary>
	/// <param name="isPrecision">The fields of a blend show its precision curve and not the normal one.</param>
	/// <param name="modifier">The shared modifier whose details are shown. Null if they are those of a route.</param>
	public static ImmutableArray<string> PathOf(Workspace work, string? elementId, bool isPrecision = false, string? modifier = null)
	{
		if (elementId is null)
		{
			return [];
		}

		if (elementId == "pf-name")
		{
			return ["name"];
		}

		var document = work.Document;
		foreach (var id in document.Computed?.Keys ?? [])
		{
			if (Setting(ComputedInputs.Path(id), SettingsPart) is { } setting)
			{
				return ["computed", id, SettingsPart, setting];
			}
		}

		foreach (var id in document.Curves?.Keys ?? [])
		{
			if (Setting($"curves.{id}") is { } setting)
			{
				return ["curves", id, ValuesPart, setting];
			}
		}

		if (work.Step is { } step && elementId.StartsWith(CustomText.FieldId(CustomSteps.Path(document, step)), StringComparison.Ordinal))
		{
			return [step.IsOfMode ? "layers" : "routes", step.Owner, CustomSteps.NameOf(step.List)];
		}

		if (modifier is not null)
		{
			var path = SideOf(new CurveReferenceDto { Curve = modifier }, ["curves", modifier], isPrecision);
			return elementId switch
			{
				"shared-name" => ["curves", modifier, "name"],
				"side-name" => path is ["curves", var side] && !ProfileIds.Comparer.Equals(side, modifier) ? [..path, "name"] : [],
				_ when CurveSetting(elementId) is { } setting => [..path, setting],
				_ when elementId.Contains(ModifierStages.StepKey, StringComparison.Ordinal) => ["curves", modifier, "steps"],
				_ => [],
			};
		}

		if (work.Route is not { } route)
		{
			return [];
		}

		var index = document.Routes.OrEmpty().IndexOf(route).ToString(CultureInfo.InvariantCulture);
		if (Setting($"routes[{index}].modifier") is { } own)
		{
			return ["routes", route.Id, "modifier", ValuesPart, own];
		}

		if (Setting($"routes[{index}].target") is { } ofOutput)
		{
			return ["routes", route.Id, "target", ValuesPart, ofOutput];
		}

		for (var at = 0; route is ZonesRouteDto zoned && at < zoned.Zones.Length; at++)
		{
			if (Setting(string.Create(CultureInfo.InvariantCulture, $"routes[{index}].zones[{at}].target")) is { } ofZone)
			{
				return ["routes", route.Id, "zones", zoned.Zones[at].Id, "target", ValuesPart, ofZone];
			}
		}

		foreach (var part in route is StepsRouteDto ? new[] { StepsRouteDto.MorePath, StepsRouteDto.LessPath } : [])
		{
			if (Setting($"routes[{index}].{part}") is { } ofStep)
			{
				return ["routes", route.Id, part, ValuesPart, ofStep];
			}
		}

		// Steps have no ids, so a list of them only changes as a whole.
		foreach (var list in new[] { StepsOf.Press, StepsOf.Release })
		{
			if (elementId.StartsWith(CustomText.FieldId($"routes[{index}].{CustomSteps.NameOf(list)}["), StringComparison.Ordinal))
			{
				return ["routes", route.Id, CustomSteps.NameOf(list)];
			}
		}

		return elementId switch
		{
			_ when CurveSetting(elementId) is { } ofCurve => Curve(ofCurve),
			"shared-name" => Modifier(route) is ["curves", ..] shared ? [..shared, "name"] : [],
			"side-name" => Side(route, isPrecision) is ["curves", _] shared ? [..shared, "name"] : [],
			"p-deadzone" => ["routes", route.Id, "source", "deadzone"],
			"p-scale" => ["routes", route.Id, "scale"],
			"steps-every" => ["routes", route.Id, "every"],
			"steps-margin" => ["routes", route.Id, "margin"],
			"steps-pulse" => ["routes", route.Id, "pulseMs"],
			"steps-named" => ["routes", route.Id, "settings"],
			"p-offset" => ["routes", route.Id, "offset"],
			"p-sensitivity" => ["routes", route.Id, "sensitivity"],
			// The steps of a list have no ids either.
			_ when elementId.Contains(ModifierStages.StepKey, StringComparison.Ordinal) && ModifierStages.Resolve(document, RouteModifier.Get(route)).Modifier is ModifierChainDto => [..Modifier(route), "steps"],
			_ => route is ZonesRouteDto zones ? Zone(zones, elementId) : [],
		};

		ImmutableArray<string> Curve(string setting) => Side(route, isPrecision) is { IsEmpty: false } side ? [..side, setting] : [];

		// The settings inside a setting, such as the exponent of a curve, belong to it.
		string? Setting(string path, string part = ValuesPart)
		{
			var start = CustomText.FieldId($"{path}.{part}.");
			if (!elementId.StartsWith(start, StringComparison.Ordinal))
			{
				return null;
			}

			var rest = elementId[start.Length..];
			return rest.IndexOf('-') is >= 0 and var end ? rest[..end] : rest;
		}

		// The curve that the fields show: the route's modifier, or one side of it if it is a blend.
		ImmutableArray<string> Side(RouteDto of, bool precision) => SideOf(RouteModifier.Get(of), Modifier(of), precision);

		ImmutableArray<string> SideOf(ModifierDto? whole, ImmutableArray<string> path, bool precision) =>
			(whole is CurveReferenceDto shared ? document.Curves?.GetValueOrDefault(shared.Curve) : whole) is not BlendedCurveDto blend ? path
			: (precision ? blend.Precision : blend.Normal) is CurveReferenceDto side ? ["curves", side.Curve]
			: [..path, precision ? "precision" : "normal"];
	}

	private static string? CurveSetting(string elementId) => elementId switch
	{
		"p-max" => "max",
		"p-exponent" => "exponent",
		"p-linear" => "linearShare",
		"p-saturation" => "saturation",
		_ => null,
	};

	private static ImmutableArray<string> Modifier(RouteDto route) => !RouteModifier.Has(route) ? []
		: RouteModifier.Get(route) is CurveReferenceDto shared ? ["curves", shared.Curve]
		: ["routes", route.Id, "modifier"];

	/// <param name="elementId">Such as <c>zone-0-from</c>.</param>
	private static ImmutableArray<string> Zone(ZonesRouteDto route, string elementId)
	{
		if (!elementId.StartsWith(ZoneField, StringComparison.Ordinal) || elementId[ZoneField.Length..].Split('-', 2) is not [var number, var field]
		    || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= route.Zones.Length)
		{
			return [];
		}

		return field switch
		{
			"from" => ["routes", route.Id, "zones", route.Zones[index].Id, "min"],
			"to" => ["routes", route.Id, "zones", route.Zones[index].Id, "max"],
			"state-name" when route.Zones[index].State is { } state => ["computed", state, "name"],
			_ => [],
		};
	}
}
