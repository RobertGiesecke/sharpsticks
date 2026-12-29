using System.Globalization;

namespace SharpSticks.ProfileEditor;

/// <summary>The numbers of the steps that move the mouse, as typed and as shown.</summary>
public static class StepNumbers
{
	// More than any screen is wide.
	private const double FarthestCounts = 100_000;

	/// <summary>Two numbers with a space, a comma or a semicolon between them. A comma between digits alone is a decimal point.</summary>
	public static (double First, double Second)? Two(string typed)
	{
		var parts = typed.Replace('−', '-').Replace("%", string.Empty).Split([' ', ';', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (parts.Length == 1 && typed.Count(static letter => letter == ',') == 1)
		{
			parts = typed.Replace('−', '-').Replace("%", string.Empty).Split(',', StringSplitOptions.TrimEntries);
		}

		return parts.Length == 2 && Number(parts[0]) is { } first && Number(parts[1]) is { } second ? (first, second) : null;

		static double? Number(string text) =>
			double.TryParse(text.TrimEnd(',').Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
				? value
				: null;
	}

	public static bool IsDistance(double value) => value == Math.Truncate(value) && Math.Abs(value) <= FarthestCounts;

	/// <summary>"40 right, 10 up". The mouse counts down the screen.</summary>
	public static string Distance(int dx, int dy)
	{
		var across = dx == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"{Math.Abs((long)dx)} {(dx > 0 ? "right" : "left")}");
		var down = dy == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"{Math.Abs((long)dy)} {(dy > 0 ? "down" : "up")}");
		return (across, down) switch
		{
			(null, null) => "nowhere",
			(_, null) => across,
			(null, _) => down,
			_ => $"{across}, {down}",
		};
	}

	/// <summary>"50% across, 25% down" of the screen.</summary>
	public static string Place(double x, double y) =>
		string.Create(CultureInfo.InvariantCulture, $"{x * 100.0:0.##}% across, {y * 100.0:0.##}% down");
}
