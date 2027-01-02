using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>How bright a picture is in each of its parts, so that what is drawn on it can be seen there.</summary>
/// <param name="cells">For each square from the top and from the left, 0 (black) to 1 (white). Below 0 where the picture is transparent.</param>
public sealed class PictureGround(double[][] cells)
{
	/// <summary>How many squares are next to each other, as lightOf has it in pictures.js.</summary>
	private const double Across = 40.0;

	/// <summary>A light symbol with a dark edge is easier to see up to here, and a dark one above.</summary>
	private const double Light = 0.55;

	/// <summary>The page is seen around the device.</summary>
	public bool IsClear { get; } = cells.Sum(static row => row.Count(static cell => cell < 0.0)) > cells.Sum(static row => row.Length) * 0.1;

	/// <summary>The class of a zone. Null on something dark, which the symbols are made for.</summary>
	public string? Of(PictureZone zone, double ratio)
	{
		// The rows are as high as the columns are wide.
		var (left, right) = (zone.X * Across, (zone.X + zone.Width) * Across);
		var (top, bottom) = (zone.Y / ratio * Across, (zone.Y + zone.Height) / ratio * Across);
		double all = 0.0, seen = 0.0, sum = 0.0;
		for (var row = Math.Max((int)top, 0); row < Math.Min(bottom, cells.Length); row++)
		{
			for (var column = Math.Max((int)left, 0); column < Math.Min(right, cells[row].Length); column++)
			{
				var share = (Math.Min(bottom, row + 1) - Math.Max(top, row)) * (Math.Min(right, column + 1) - Math.Max(left, column));
				all += share;
				if (cells[row][column] is >= 0.0 and var light)
				{
					seen += share;
					sum += share * light;
				}
			}
		}

		return all <= 0.0 ? null : seen < all / 2.0 ? "on-page" : sum / seen > Light ? "on-light" : null;
	}
}
