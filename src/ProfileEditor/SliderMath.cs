using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>How a number of a custom type is shown: its limits, the step of its slider, and the unit it is typed in.</summary>
/// <param name="Min">The lowest the slider and the arrows go, as it is stored. A typed value can be beyond it.</param>
/// <param name="Max">The highest, as it is stored.</param>
/// <param name="Step">The step as it is shown, before it is made finer.</param>
/// <param name="Scale">What is shown is the stored value times this: 100 for a share that is typed in percent.</param>
/// <param name="HasSlider">Whether the range is small enough for a slider.</param>
/// <param name="IsLog">The slider is logarithmic: the middle is 1, each half a factor of ten.</param>
public sealed record NumberKind(double Min, double Max, double Step, double Scale, string Unit, bool HasSlider, bool IsLog = false)
{
	/// <summary>A position of an axis, which can be taken from where the input is.</summary>
	public bool IsPosition { get; init; }

	/// <summary>It has no decimals.</summary>
	public bool IsWhole { get; init; }

	/// <summary>Where the steps are counted from, as it is shown.</summary>
	public double StepsFrom { get; init; }

	public double Low => Min * Scale;
	public double High => Max * Scale;

	/// <summary>The ends of the slider.</summary>
	public (double Min, double Max) Slider => IsLog ? (-100.0, 100.0) : (Low, High);
}

/// <summary>The numbers of a custom type with a slider or a step that can be made finer.</summary>
public static class SliderMath
{
	/// <summary>The step can be a tenth and a hundredth of the usual one.</summary>
	public const int Levels = 3;

	/// <summary>Null for the kinds that are a plain field: whole numbers without <c>[InRange]</c>, and those the page knows no range for.</summary>
	public static NumberKind? Of(CustomSettingSchema setting)
	{
		var isRanged = setting is { Ranged: true, Min: not null, Max: not null };
		if (setting.Integer && !isRanged)
		{
			return null;
		}

		NumberKind? kind = setting.Value switch
		{
			CustomValueKinds.Ratio => new(0.0, 1.0, 1.0, 100.0, "%", true),
			CustomValueKinds.AxisPosition => new(-1.0, 1.0, 1.0, 100.0, "%", true) { IsPosition = true },
			CustomValueKinds.Exponent => new(0.1, 10.0, 0.1, 1.0, string.Empty, true, IsLog: true),
			CustomValueKinds.Duration => new(0.0, 60000.0, 10.0, 1.0, " ms", false),
			CustomValueKinds.Factor => new(0.0, 1e6, 0.1, 1.0, string.Empty, false),
			CustomValueKinds.Number or CustomValueKinds.Integer => new(-1e9, 1e9, 0.1, 1.0, string.Empty, false),
			_ when isRanged => new(0.0, 0.0, 0.1, 1.0, string.Empty, false),
			_ => null,
		};
		if (kind is null)
		{
			return null;
		}

		if (isRanged && !kind.IsLog)
		{
			var (low, high) = (setting.Min!.Value * kind.Scale, setting.Max!.Value * kind.Scale);
			// A hundred steps or a few more, unless the type says how many.
			kind = kind with { HasSlider = true, IsWhole = setting.Integer, StepsFrom = low, Step = setting.Integer ? 1.0 : Math.Pow(10.0, Math.Floor(Math.Log10(Math.Max(high - low, 1e-6) / 100.0) + 1e-9)) };
		}

		// What the type says about itself counts before what the kind usually has. A logarithmic slider keeps its ends.
		return kind with
		{
			Min = kind.IsLog ? kind.Min : setting.Min ?? setting.MinExclusive ?? kind.Min,
			Max = kind.IsLog ? kind.Max : setting.Max ?? kind.Max,
			Step = setting.Step is { } step and > 0.0 ? step * kind.Scale : kind.Step,
		};
	}

	/// <summary>The step of the slider and the arrow keys, as it is shown.</summary>
	/// <param name="kind">The kind of number.</param>
	/// <param name="level">How often it was made finer.</param>
	public static double Step(NumberKind kind, int level) => Whole(kind, kind.Step / Math.Pow(10.0, Math.Clamp(level, 0, Levels - 1)));

	/// <summary>A tenth of a step, for somebody who holds Shift.</summary>
	public static double Finer(NumberKind kind, double step) => Whole(kind, step / 10.0);

	/// <summary>Whether the step can be made finer at all.</summary>
	public static bool HasFinerSteps(NumberKind kind) => !kind.IsWhole || kind.Step > 1.0;

	private static double Whole(NumberKind kind, double step) => kind.IsWhole ? Math.Max(1.0, Math.Round(step)) : step;

	public static string StepText(NumberKind kind, int level) => $"±{Text(Step(kind, level))}{kind.Unit}";

	public static double Shown(NumberKind kind, double stored) => Math.Round(stored * kind.Scale, 5);

	public static double Stored(NumberKind kind, double shown) => Math.Round(shown / kind.Scale, 7);

	/// <summary>A shown value on the next step, within the limits.</summary>
	public static double Snap(NumberKind kind, double shown, double step)
	{
		var perUnit = 1.0 / step;
		return Math.Clamp(Math.Round(kind.StepsFrom + Math.Round((shown - kind.StepsFrom) * perUnit) / perUnit, 7), kind.Low, kind.High);
	}

	/// <summary>Where the slider is for a shown value.</summary>
	public static double ToSlider(NumberKind kind, double shown) =>
		kind.IsLog ? 100.0 * Math.Log10(Math.Clamp(shown, 0.1, 10.0)) : Math.Clamp(shown, kind.Low, kind.High);

	/// <summary>The shown value for a place of the slider.</summary>
	public static double FromSlider(NumberKind kind, double position) => kind.IsLog ? Math.Pow(10.0, position / 100.0) : position;

	/// <summary>The curve of an exponent from 0 to 1, as an SVG path of 28 by 20.</summary>
	public static string Mini(double exponent)
	{
		const int Points = 16;
		var power = Math.Clamp(exponent, 0.1, 10.0);
		var path = new System.Text.StringBuilder();
		for (var point = 0; point <= Points; point++)
		{
			var x = (double)point / Points;
			_ = path.Append(point == 0 ? 'M' : 'L')
				.Append((1.0 + 26.0 * x).ToString("0.##", CultureInfo.InvariantCulture)).Append(' ')
				.Append((19.0 - 18.0 * Math.Pow(x, power)).ToString("0.##", CultureInfo.InvariantCulture));
		}

		return path.ToString();
	}

	public static string Text(double value) => value.ToString("0.#######", CultureInfo.InvariantCulture);
}

/// <summary>Where the input of the route is that a form of settings belongs to, for "Now". From -1 to 1, or 0 to 1 for an input that is read like that.</summary>
/// <param name="Value">What the route reads: the live value while the profile runs and the page has it, otherwise the simulated one.</param>
public sealed record InputNow(double Value);
