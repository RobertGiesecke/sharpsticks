using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The ids of the fields of what an item of a comparison lists, so that the way there can open "Advanced". Only for what can be
/// below it: the settings of a blend and of own code, however deep inside the modifiers of a route.
/// </summary>
internal static class ChangedFields
{
	private const string Steps = "steps";

	/// <param name="document">The profile as the page shows it.</param>
	/// <param name="place">Where the item is.</param>
	/// <param name="changes">All that is different in it.</param>
	public static ImmutableArray<string> Of(ProfileDocument document, Place place, ImmutableArray<ProfileChange> changes)
	{
		var routes = document.Routes.OrEmpty();
		var index = place.Route is null ? -1 : routes.ToList().FindIndex(route => route.Id == place.Route);
		var shown = index < 0 ? null : routes[index];
		return [..changes.SelectMany(StepChanges.Paths).SelectMany(Fields).Distinct()];

		IEnumerable<string> Fields(ImmutableArray<string> path) => path switch
		{
			[ValueOutputEdits.Part, var id, "values", var setting, ..] => [CustomText.FieldId($"{ValueOutputEdits.Path(document, id)}.values.{setting}")],
			["computed", var id, "settings", var setting, ..] => [CustomText.FieldId($"{ComputedInputs.Path(id)}.settings.{setting}")],
			["routes", _, "zones", var zone, "target", "values", var setting, ..] when shown is ZonesRouteDto zones =>
				[CustomText.FieldId(string.Create(CultureInfo.InvariantCulture, $"routes[{index}].zones[{zones.Zones.ToList().FindIndex(other => other.Id == zone)}].target.values.{setting}"))],
			["routes", _, .. var rest] when shown is not null =>
			[
				..Own(string.Create(CultureInfo.InvariantCulture, $"routes[{index}]"), rest),
				..StagePlace.Of(document, shown, Names(rest)) is { } found ? [found.Field] : ImmutableArray<string>.Empty,
			],
			["curves", var id, .. var rest] =>
			[
				..Own($"curves.{id}", rest),
				..InShared(id, Names(rest)) is { } found ? [found.Field] : ImmutableArray<string>.Empty,
			],
			_ => [],
		};

		// In the tab Modifiers it stands for itself, and in a route it is where that uses it.
		StagePlace? InShared(string id, ImmutableArray<string> inside) =>
			ProfileIds.Comparer.Equals(place.Modifier, id) ? StagePlace.In(document, document.Curves?.GetValueOrDefault(id), inside)
			: shown is not null && Find(document, shown, id) is { } used ? StagePlace.Of(document, shown, [..used, ..inside]) : null;
	}

	/// <summary>The settings of own code on the way: a setting can be own code with settings again.</summary>
	/// <param name="path">Where the item is in the file.</param>
	private static IEnumerable<string> Own(string path, ImmutableArray<string> rest)
	{
		for (var at = 0; at < rest.Length; at++)
		{
			path += at > 0 && rest[at - 1] == Steps ? $"[{rest[at]}]" : $".{rest[at]}";
			if (at > 0 && rest[at - 1] == "values")
			{
				yield return CustomText.FieldId(path);
			}
		}
	}

	/// <summary>With the steps called as in <see cref="ModifierSlots.Step"/>.</summary>
	private static ImmutableArray<string> Names(ImmutableArray<string> path)
	{
		var names = ImmutableArray.CreateBuilder<string>(path.Length);
		for (var at = 0; at < path.Length; at++)
		{
			if (path[at] == Steps && at + 1 < path.Length && int.TryParse(path[at + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var step))
			{
				names.Add(ModifierSlots.Step(step));
				at++;
			}
			else
			{
				names.Add(path[at]);
			}
		}

		return names.DrainToImmutable();
	}

	/// <summary>Where a route uses a shared modifier: the first place, which is the one that the page shows.</summary>
	private static ImmutableArray<string>? Find(ProfileDocument document, RouteDto route, string id)
	{
		foreach (var (slot, modifier) in ModifierSlots.Of(route))
		{
			if (In(modifier, 0) is { } path)
			{
				return [..slot.Length > 0 ? [slot, "modifier"] : ImmutableArray.Create("modifier"), ..path];
			}
		}

		return null;

		ImmutableArray<string>? In(ModifierDto? modifier, int depth)
		{
			if (modifier is CurveReferenceDto reference)
			{
				if (ProfileIds.Comparer.Equals(reference.Curve, id))
				{
					return [];
				}

				modifier = document.Curves?.GetValueOrDefault(reference.Curve);
			}

			// Entries that refer to each other in a circle are a problem the validator reports.
			if (depth > 8)
			{
				return null;
			}

			foreach (var (part, inner) in Parts(modifier))
			{
				if (In(inner, depth + 1) is { } rest)
				{
					return rest.Insert(0, part);
				}
			}

			return null;
		}
	}

	private static IEnumerable<(string Part, ModifierDto? Modifier)> Parts(ModifierDto? modifier) => modifier switch
	{
		BlendedCurveDto blend => [("normal", blend.Normal), (ModifierSlots.Precision, blend.Precision)],
		WhenPressedDto pressed => [("notPressed", pressed.NotPressed), (ModifierSlots.Pressed, pressed.Pressed)],
		AxisValueDto axis => [("modifier", axis.Modifier)],
		ModifierChainDto chain => chain.Steps.OrEmpty().Select(static (step, index) => (ModifierSlots.Step(index), (ModifierDto?)step)),
		_ => [],
	};
}