using System.Collections.Immutable;

namespace SharpSticks.ProfileEditor;

/// <summary>What of a picture is the device, as rows of rectangles. All places are shares of the width of the picture.</summary>
public sealed class DeviceShape
{
	/// <summary>How many rows are as high as the picture is wide, as rowsOf has it in pictures.js.</summary>
	private const double RowsPerWidth = 40.0;

	/// <summary>At this width of the picture a label that somebody has put beside the device doesn't lie on it, and one that lies there was meant to.</summary>
	private const double Large = 800.0;

	public required ImmutableArray<LabelRect> Rows { get; init; }

	/// <param name="rows">For each row from the top: from where to where the device is there, one after the other.</param>
	/// <returns>Null if nobody can tell.</returns>
	public static DeviceShape? Of(double[][] rows) => Array.TrueForAll(rows, static row => row.Length == 0) ? null : new()
	{
		Rows = [..rows.Index().SelectMany(static row => row.Item.Chunk(2).Select(piece => new LabelRect(piece[0], row.Index / RowsPerWidth, piece[1] - piece[0], 1.0 / RowsPerWidth)))],
	};

	/// <summary>Whether the place where the user has put a label is on the device. That doesn't depend on how large the picture is just now.</summary>
	/// <param name="height">That of the picture, as a share of its width.</param>
	internal bool IsUnder(PictureLabel label, double height)
	{
		const double least = 0.2;
		var (left, top) = (label.Pin!.LabelX!.Value, label.Pin!.LabelY!.Value * height);
		var (right, bottom) = (left + Math.Min(label.Width, PictureLabels.MostWidth) / Large, top + label.Height / Large);
		var covered = Rows.Sum(row => Math.Max(Math.Min(row.Right, right) - Math.Max(row.X, left), 0.0) * Math.Max(Math.Min(row.Bottom, bottom) - Math.Max(row.Y, top), 0.0));
		return covered > (right - left) * (bottom - top) * least;
	}
}
