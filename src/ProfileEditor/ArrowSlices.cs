using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The arrow of a zone as a stack of rectangles, for finding out quickly whether a label covers it. Most of the rectangle around it is empty.
/// They are kept as long as the zone is.
/// </summary>
internal static class ArrowSlices
{
	/// <summary>How high one is, as a share of the picture's width.</summary>
	private const double Height = 0.02;

	// One for each way to draw its heads.
	private static readonly ConditionalWeakTable<PictureZone, ImmutableArray<LabelRect>[]> _Known = [];

	/// <summary>In shares of the picture's width, as <see cref="AxisArcs"/> has all places.</summary>
	/// <param name="only">See <see cref="AxisArcs.OnlyHead"/>.</param>
	public static ImmutableArray<LabelRect> Of(PictureZone zone, bool? only)
	{
		ref var known = ref _Known.GetValue(zone, static _ => new ImmutableArray<LabelRect>[3])[only is { } end ? end ? 2 : 1 : 0];
		return known.IsDefault ? known = Cut(AxisArcs.Shapes(zone, only)) : known;
	}

	private static ImmutableArray<LabelRect> Cut(List<List<(double X, double Y)>> shapes)
	{
		var bottom = shapes.Max(static shape => shape.Max(static point => point.Y));
		var slices = ImmutableArray.CreateBuilder<LabelRect>();
		for (var top = shapes.Min(static shape => shape.Min(static point => point.Y)); top < bottom; top += Height)
		{
			var (left, right, end) = (double.MaxValue, double.MinValue, Math.Min(top + Height, bottom));
			foreach (var shape in shapes)
			{
				for (var index = 0; index < shape.Count; index++)
				{
					var (one, other) = (shape[index], shape[(index + 1) % shape.Count]);
					var (high, low) = one.Y < other.Y ? (one, other) : (other, one);
					if (high.Y <= end && low.Y >= top)
					{
						Add(At(Math.Max(high.Y, top)));
						Add(At(Math.Min(low.Y, end)));
					}

					// A flat piece counts with both ends.
					double At(double y) => low.Y - high.Y < 0.0001 ? y > top ? low.X : high.X : high.X + (low.X - high.X) * (y - high.Y) / (low.Y - high.Y);
				}
			}

			if (left <= right)
			{
				slices.Add(new(left, top, right - left, end - top));
			}

			void Add(double x) => (left, right) = (Math.Min(left, x), Math.Max(right, x));
		}

		return slices.DrainToImmutable();
	}
}
