using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Numbers that fit a value, for new comparisons and for the fields of those.</summary>
internal static class ValueNumbers
{
	// For one whose extension doesn't say what is usual.
	private static readonly NumberRange _Any = new(0.0, 10.0);

	/// <summary>The usual range, or any if the extension doesn't say one.</summary>
	public static NumberRange Range(NumberFacts number) => number.UsualRange ?? _Any;

	/// <summary>"1 to 2", "3" for a single number, or "50 to 100 m".</summary>
	public static string Zone(double min, double max, string? unit) => $"{(min == max ? null : $"{ExpressionText.Number(min)} to ")}{ExpressionText.Number(max)}{(unit is null ? null : $" {unit}")}";

	/// <summary>In the middle of the usual range. The number that a new comparison has.</summary>
	public static double Middle(NumberFacts number) => number.IsWhole && (number.UsualRange ?? _Any) is var (from, to) ? Math.Floor((from + to) / 2.0) : At(number, 0.5);

	/// <summary>A number in the usual range, as somebody would write it.</summary>
	/// <param name="number">The value.</param>
	/// <param name="share">0 for the lower end, and 1 for the upper one.</param>
	public static double At(NumberFacts number, double share)
	{
		var (from, to) = number.UsualRange ?? _Any;
		return Math.Round(from + (to - from) * share, number.IsWhole ? 0 : Math.Clamp(2 - (int)Math.Floor(Math.Log10(to - from)), 0, 15), MidpointRounding.AwayFromZero);
	}

	/// <summary>How far one click on the arrows of a field goes, and how far a new limit is from the other one.</summary>
	public static double Step(NumberFacts number) => number.IsWhole || number.UsualRange is not var (from, to) ? 1.0 : Math.Pow(10.0, Math.Floor(Math.Log10((to - from) / 10.0)));

	public static string WithUnit(double value, NumberFacts number) => number.Unit is { } unit ? $"{ExpressionText.Number(value)} {unit}" : ExpressionText.Number(value);

	/// <summary>"0 to 200 m". Null if the extension doesn't say it.</summary>
	public static string? Usual(NumberFacts number) => number.UsualRange is var (from, to) ? $"{ExpressionText.Number(from)} to {WithUnit(to, number)}" : null;
}
