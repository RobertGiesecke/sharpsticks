using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The field of a setting of <see cref="BlendFields"/>, however deep its part is inside the modifiers of a route.</summary>
/// <param name="Stage">What to open to see it, see <see cref="Place.Stage"/>. Null if it is shown anyway.</param>
/// <param name="Field">The id of its element.</param>
public readonly record struct StagePlace(string? Stage, string Field)
{
	/// <param name="path">In the route: "modifier", "precision", "offsetFadeStart". A step is called as in <see cref="ModifierSlots.Step"/>.</param>
	/// <returns>Null if the path leads to something else.</returns>
	public static StagePlace? Of(ProfileDocument document, RouteDto route, ImmutableArray<string> path) => path switch
	{
		["modifier", .. var inside] when route is MergedAxisRouteDto => In(document, ModifierStages.Get(route, ModifierSlots.Result), inside, ModifierSlots.KeyOf(ModifierSlots.Result), ModifierSlots.Result),
		["modifier", .. var inside] => In(document, ModifierStages.Get(route, string.Empty), inside, string.Empty, null),
		["first", "modifier", .. var inside] => In(document, ModifierStages.Get(route, string.Empty), inside, string.Empty, null),
		["second", "modifier", .. var inside] => In(document, ModifierStages.Get(route, ModifierSlots.Second), inside, $"-{ModifierSlots.Second}", ModifierSlots.Second),
		[ModifierSlots.Lower or ModifierSlots.Upper, "modifier", .. var inside] => In(document, ModifierStages.Get(route, path[0]), inside, ModifierSlots.KeyOf(path[0]), path[0]),
		_ => null,
	};

	/// <summary>The same for a modifier that the route itself uses.</summary>
	/// <param name="inside">The path in it.</param>
	public static StagePlace? In(ProfileDocument document, ModifierDto? modifier, ImmutableArray<string> inside) => In(document, modifier, inside, string.Empty, null);

	internal static ImmutableArray<string> Names(IEnumerable<ProblemPlace.Part> parts) =>
		[..parts.Select(static part => part is { Name: "steps", Index: { } step } ? ModifierSlots.Step(step) : part is { Name: "points", Index: { } point } ? string.Create(CultureInfo.InvariantCulture, $"points[{point}]") : part.Name)];

	private static StagePlace? In(ProfileDocument document, ModifierDto? modifier, ImmutableArray<string> inside, string key, string? stage)
	{
		// Of the curve of a lever, the page shows which one it is, and the numbers of one that is only for this blend.
		var curve = inside.IndexOf(CurveTunes.FactorCurve);
		var point = (int?)null;
		if (curve < 0)
		{
			(inside, point) = AxisModifierFields.Whole(inside);
		}

		var parts = curve >= 0 ? inside[..curve] : inside.IsEmpty ? inside : inside[..^1];
		if (inside.IsEmpty || curve < 0 && !BlendFields.IsName(inside[^1]))
		{
			return null;
		}

		// The path of a change never goes through a reference, but that of a shared modifier in the route that uses it can.
		var (node, _) = ModifierStages.Resolve(document, modifier);
		foreach (var part in parts)
		{
			var (next, name, opens) = Next(node, part);
			if (name is null)
			{
				return null;
			}

			(node, key) = (ModifierStages.Resolve(document, next).Modifier, key + name);
			stage = opens is null ? stage : stage is null ? opens : $"{stage}/{opens}";
		}

		if (curve >= 0)
		{
			return node is not BlendedCurveDto blend ? null
				: new(stage, blend.FactorCurve is CurveDto && inside.Length == curve + 2 && CurveNumbers.IdOf(inside[^1], key + ModifierStages.LeverCurveKey) is { } number ? number : $"blend-lever-curve{key}");
		}

		return BlendFields.Find(node, inside[^1]) is not { } found ? null
			: new(stage, point is { } index && node is PointCurveDto points && index < points.Points.OrEmpty().Length ? string.Create(CultureInfo.InvariantCulture, $"points-in{key}-{index}") : found.Id + key);
	}

	/// <returns>The part, what its ids add to those around it, and its name if it has to be opened.</returns>
	private static (ModifierDto? Modifier, string? Key, string? Opens) Next(ModifierDto? modifier, string part)
	{
		switch (modifier, part)
		{
			case (BlendedCurveDto blend, "normal"):
				return (blend.Normal, ModifierStages.NormalKey, null);
			case (BlendedCurveDto blend, "precision"):
				return (blend.Precision, ModifierStages.PrecisionKey, ModifierSlots.Precision);
			case (WhenPressedDto pressed, "notPressed"):
				return (pressed.NotPressed, ModifierStages.ElseKey, null);
			case (WhenPressedDto pressed, "pressed"):
				return (pressed.Pressed, ModifierStages.HeldKey, ModifierSlots.Pressed);
			case (AxisValueDto axis, "modifier"):
				return (axis.Modifier, ModifierStages.AxisKey, null);
			case (ModifierChainDto chain, _):
				for (var step = 0; step < chain.Steps.OrEmpty().Length; step++)
				{
					if (part == ModifierSlots.Step(step))
					{
						return (chain.Steps[step], ModifierStages.KeyOfStep(string.Empty, step), part);
					}
				}

				break;
		}

		return default;
	}
}