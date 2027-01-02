using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A curve with points, a round deadzone and a trim, as the page and the comparison of versions call them and their settings.</summary>
public static class AxisModifierFields
{
	public const string PointsName = "Curve with points";
	public const string PointsAbout = "goes through the points that you put in the graph";
	public const string RoundName = "Round deadzone";
	public const string RoundAbout = "ignores small moves of a stick in every direction alike";
	public const string TrimName = "Trim";
	public const string TrimAbout = "moves the center of an axis with buttons";

	internal static readonly Trim UsualTrim = new();

	public static readonly ItemField<PointCurveDto> Points = new("Points", static (_, curve) => string.Join(", ", curve.Points.OrEmpty().Select(static point => $"{DetailsText.Short(point.In)} gives {DetailsText.Short(point.Out)}")));
	public static readonly FlagField Rounded = new("Rounded", false);
	public static readonly FlagField SameOnBothSides = new("Same on both sides", false);

	public static readonly ItemField<RoundDeadzoneDto> Other = new("Other axis", static (document, deadzone) => new RouteText(document).Source(deadzone.Other).Full);
	public static readonly ItemField<RoundDeadzoneDto> Inner = new("Nothing moves up to", static (_, deadzone) => Percent(InnerOf(deadzone)));
	public static readonly ItemField<RoundDeadzoneDto> Outer = new("Full travel from", static (_, deadzone) => Percent(OuterOf(deadzone)));

	public static readonly ItemField<TrimDto> Hold = new("Hold this position", static (document, trim) => SettingFields.NameOrNone(document, trim.Hold));
	public static readonly ItemField<TrimDto> More = new("More", static (document, trim) => SettingFields.NameOrNone(document, trim.More));
	public static readonly ItemField<TrimDto> Less = new("Less", static (document, trim) => SettingFields.NameOrNone(document, trim.Less));
	public static readonly ItemField<TrimDto> Reset = new("Back to zero", static (document, trim) => SettingFields.NameOrNone(document, trim.Reset));
	public static readonly ItemField<TrimDto> PerPress = new("Each press", static (_, trim) => OfTravel(PerPressOf(trim)));
	public static readonly ItemField<TrimDto> PerSecond = new("Held, each second", static (_, trim) => OfTravel(PerSecondOf(trim)));
	public static readonly NumberField Change = new("A change takes, ms", UsualTrim.Over.TotalMilliseconds);

	public static double InnerOf(RoundDeadzoneDto deadzone) => deadzone.Inner ?? RoundDeadzoneDto.UsualInner;
	public static double OuterOf(RoundDeadzoneDto deadzone) => deadzone.Outer ?? 1.0;
	public static double PerPressOf(TrimDto trim) => trim.PerPress ?? UsualTrim.Step;
	public static double PerSecondOf(TrimDto trim) => trim.PerSecond ?? UsualTrim.PerSecond;
	public static double ChangeOf(TrimDto trim) => trim.ChangeMs ?? UsualTrim.Over.TotalMilliseconds;

	/// <summary>A setting and the start of the id of its field, as in <see cref="BlendFields.Find"/>.</summary>
	public static (SettingField Field, string Id)? Find(ModifierDto? modifier, string setting) => (modifier, setting) switch
	{
		(PointCurveDto, "points") => (Points, "points-table"),
		(PointCurveDto, "rounded") => (Rounded, "points-rounded"),
		(PointCurveDto, "sameOnBothSides") => (SameOnBothSides, "points-same"),
		(RoundDeadzoneDto, "other") => (Other, "round-other"),
		(RoundDeadzoneDto, "inner") => (Inner, "round-inner"),
		(RoundDeadzoneDto, "outer") => (Outer, "round-outer"),
		(TrimDto, "hold") => (Hold, "trim-hold"),
		(TrimDto, "more") => (More, "trim-more"),
		(TrimDto, "less") => (Less, "trim-less"),
		(TrimDto, "reset") => (Reset, "trim-reset"),
		(TrimDto, "perPress") => (PerPress, "trim-press"),
		(TrimDto, "perSecond") => (PerSecond, "trim-second"),
		(TrimDto, "changeMs") => (Change, "trim-change"),
		_ => null,
	};

	/// <summary>Whether a setting can be one of these, without looking for what has it.</summary>
	internal static bool IsName(string setting) => setting is "points" or "rounded" or "sameOnBothSides" or "other" or "inner" or "outer" or "hold" or "more" or "less" or "reset" or "perPress" or "perSecond" or "changeMs";

	/// <summary>Where one of these is that has something in it, such as the button of a trim. What is in it has no field of its own.</summary>
	/// <param name="inside">A path in the modifiers of a route.</param>
	/// <returns>The path up to the setting, and which point of a curve it is about. Null for the whole of it.</returns>
	internal static (ImmutableArray<string> Path, int? Point) Whole(ImmutableArray<string> inside)
	{
		for (var at = 0; at < inside.Length; at++)
		{
			var part = inside[at];
			if (part is "other" or "hold" or "more" or "less" or "reset")
			{
				return (inside[..(at + 1)], null);
			}

			if (part == "points" || part.StartsWith("points[", StringComparison.Ordinal))
			{
				var number = part == "points" ? inside.ElementAtOrDefault(at + 1) : part[7..^1];
				return ([..inside[..at], "points"], int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var point) ? point : null);
			}
		}

		return (inside, null);
	}

	/// <summary>What one of these is called. Null for every other modifier.</summary>
	public static string? NameOf(ModifierDto modifier) => modifier switch
	{
		PointCurveDto => PointsName,
		RoundDeadzoneDto => RoundName,
		TrimDto => TrimName,
		_ => null,
	};

	/// <summary>The settings in a few words.</summary>
	public static string Say(PointCurveDto curve) =>
		$"{SharedUses.Count(curve.Points.OrEmpty().Length, "point")}{(curve.Rounded == true ? ", rounded" : null)}{(curve.SameOnBothSides == true ? ", the same on both sides" : null)}";

	/// <inheritdoc cref="Say(PointCurveDto)"/>
	public static string Say(RoundDeadzoneDto deadzone, RouteText text) => $"with {text.Source(deadzone.Other).Name}, {Percent(InnerOf(deadzone))} to {Percent(OuterOf(deadzone))}";

	/// <inheritdoc cref="Say(PointCurveDto)"/>
	public static string Say(TrimDto trim, RouteText text)
	{
		string[] buttons = [..new[] { (Hold, trim.Hold), (More, trim.More), (Less, trim.Less), (Reset, trim.Reset) }.Where(static entry => entry.Item2 is not null).Select(entry => $"{entry.Item1.Label.ToLowerInvariant()}: {text.Source(entry.Item2!).Name}")];
		return buttons.Length == 0 ? "no button yet" : string.Join(", ", buttons);
	}

	/// <summary>
	/// A distance on an axis from -1 to 1, in percent of the travel from one end to the other. Everywhere on the page that a percentage is about
	/// how far something moves, this is what it is of.
	/// </summary>
	internal static double TravelPercent(double distance) => Math.Round(distance * 50.0, 2);

	/// <summary>The distance that such a percentage is.</summary>
	internal static double Distance(double percent) => Math.Round(percent / 50.0, 4);

	internal static string OfTravel(double distance) => Percent(distance / 2.0);

	internal static string Percent(double value) => $"{DetailsText.Short(Math.Round(value * 100.0, 2))} %";
}
