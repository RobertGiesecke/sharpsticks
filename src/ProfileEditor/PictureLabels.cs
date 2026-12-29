using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Which labels are shown without pointing at anything.</summary>
public enum LabelsShown
{
	All,

	/// <summary>Those of controls that do something in the profile.</summary>
	Routed,

	/// <summary>None: a zone tells what it is while it is pointed at, selected or used.</summary>
	Pointed,
}

/// <summary>What of a zone the pointer has taken.</summary>
public enum ZonePart
{
	Zone,

	/// <summary>The corner that resizes it.</summary>
	Grip,
	Label,
}

/// <summary>A place in pixels, from the upper left corner of the part of the pane that a picture has.</summary>
public readonly record struct LabelRect(double X, double Y, double Width, double Height)
{
	public double Right => X + Width;
	public double Bottom => Y + Height;
	public double CenterX => X + Width / 2.0;
	public double CenterY => Y + Height / 2.0;

	public bool Overlaps(LabelRect other, double gap = 0.0) =>
		X < other.Right + gap && other.X < Right + gap && Y < other.Bottom + gap && other.Y < Bottom + gap;
}

/// <summary>A zone and the size that the text of its label needs.</summary>
public sealed record PictureLabel
{
	/// <summary>Its place, and that of its label if the user has moved that.</summary>
	public required PictureZone Zone { get; init; }

	/// <summary>In pixels.</summary>
	public required double Width { get; init; }

	/// <inheritdoc cref="Width"/>
	public required double Height { get; init; }

	/// <summary>Its control does something. Without room for all labels, the others go first.</summary>
	public bool IsRouted { get; init; }

	public bool IsPinned => Zone is { LabelX: not null, LabelY: not null };
}

/// <summary>Where a label is, and the line from it to its zone.</summary>
/// <param name="Rect">The label.</param>
/// <param name="Zone">Its zone.</param>
/// <param name="IsShown">Without pointing at it. Every other label has a place too, for when it is pointed at.</param>
/// <param name="IsLeft">In the column on the left, where the text ends at the zone's side.</param>
/// <param name="From">The end of the line at the label, beside its name.</param>
/// <param name="Edge">Where the line comes to the picture. The same as <paramref name="From"/> for a label that is on it.</param>
/// <param name="To">The end of the line at the zone.</param>
public readonly record struct PlacedLabel(LabelRect Rect, LabelRect Zone, bool IsShown, bool IsLeft, (double X, double Y) From, (double X, double Y) Edge, (double X, double Y) To);

/// <summary>
/// Places a picture and the labels of its zones so that no label covers a zone, another label or the name of the picture.
/// The labels stand in a column on each side of the zones, in the order of the zones. The text is never scaled: if it needs more
/// room, the picture moves over and then gets smaller, down to half its size.
/// </summary>
public sealed record PictureLabels
{
	/// <summary>The line with the picture's name, above everything else.</summary>
	public const double Top = 32.0;

	/// <summary>Between a label and the edge of the pane.</summary>
	public const double Margin = 6.0;

	/// <summary>Between two labels of a column.</summary>
	public const double Gap = 4.0;

	/// <summary>Between a column and the nearest zone, for the lines.</summary>
	public const double Distance = 14.0;

	/// <summary>A longer text is cut. The card of the zone has all of it.</summary>
	public const double MostWidth = 200.0;

	private const double Bottom = 10.0;
	private const double LeastScale = 0.5;
	private const double LeastWidth = 24.0;

	/// <summary>“Button 4” needs this. In a narrower column many labels would read the same.</summary>
	private const double LeastColumn = 52.0;

	/// <summary>The middle of the first line of a label, which is the name, as pz-label has it in pictures.css.</summary>
	private const double NameMiddle = 7.5;

	public required LabelRect Picture { get; init; }

	/// <summary>In the order of the zones.</summary>
	public required ImmutableArray<PlacedLabel> Labels { get; init; }

	/// <summary>How many labels should be shown and have no room.</summary>
	public int Hidden { get; init; }

	/// <param name="view">The size of the part of the pane that the picture has.</param>
	/// <param name="ratio">The width of the picture by its height.</param>
	/// <param name="labels">One for each zone.</param>
	/// <param name="shown">Which of them are wanted.</param>
	/// <param name="held">Where the picture is while something is dragged: it holds still then.</param>
	public static PictureLabels Place((double Width, double Height) view, double ratio, IReadOnlyList<PictureLabel> labels, LabelsShown shown, LabelRect? held = null)
	{
		var room = (Width: Math.Max(view.Width - 20.0, 1.0), Height: Math.Max(view.Height - Top - Bottom, 1.0));
		var width = Math.Min(room.Width, room.Height * ratio);
		if (labels.Count == 0)
		{
			return new() { Picture = held ?? At(1.0), Labels = [] };
		}

		var placing = new Placing(view, labels, held ?? At(1.0), held is not null);
		if (held is null)
		{
			for (var scale = 1.0; !placing.HasRoom && scale > LeastScale; scale -= 0.05)
			{
				placing = new(view, labels, At(Math.Max(scale - 0.05, LeastScale)));
			}
		}

		var placed = placing.Run(shown);

		// If there is no room for any label, nothing is gained by a smaller picture.
		return held is null && placing is { IsTooNarrow: true } or { HasAny: false, HasWanted: true } ? new Placing(view, labels, At(1.0)).Run(shown) : placed;

		LabelRect At(double scale) => new((view.Width - width * scale) / 2.0, Top + (room.Height - width * scale / ratio) / 2.0, width * scale, width * scale / ratio);
	}

	/// <summary>Where a label may be dragged to: anywhere in the part of the pane that its picture has.</summary>
	public static LabelRect Inside((double Width, double Height) view, LabelRect label) => label with
	{
		X = Math.Clamp(label.X, Margin, Math.Max(view.Width - label.Width - Margin, Margin)), Y = Math.Clamp(label.Y, Top, Math.Max(view.Height - label.Height - Margin, Top)),
	};

	private sealed class Box(int index, PictureLabel label, LabelRect zone)
	{
		public int Index => index;
		public PictureLabel Label => label;
		public LabelRect Zone { get; set; } = zone;

		/// <summary>What its text needs. In a narrow column it gets less.</summary>
		public double Wanted { get; } = Math.Min(label.Width, MostWidth);

		public double Width { get; set; } = Math.Min(label.Width, MostWidth);
		public LabelRect Rect { get; set; }
		public bool IsLeft { get; set; }

		/// <summary>Above or below its zone, with no other label near it.</summary>
		public bool IsAlone { get; set; }

		/// <summary>Beside the name, at the side of the zone. Anywhere else it could belong to the label above or below as well.</summary>
		public (double X, double Y) From => IsAlone ? (Math.Clamp(Zone.CenterX, Rect.X, Rect.Right), Math.Clamp(Zone.CenterY, Rect.Y, Rect.Bottom)) : (Zone.CenterX < Rect.CenterX ? Rect.X : Rect.Right, Rect.Y + Math.Min(NameMiddle, Rect.Height / 2.0));

		/// <summary>The point of the zone's edge that is nearest to the label.</summary>
		public (double X, double Y) To
		{
			get
			{
				var ((x, y), zone) = (From, Zone);
				if (label.Zone.Shape != PictureZoneShape.Ellipse)
				{
					return (Math.Clamp(x, zone.X, zone.Right), Math.Clamp(y, zone.Y, zone.Bottom));
				}

				var (dx, dy) = ((x - zone.CenterX) / (zone.Width / 2.0), (y - zone.CenterY) / (zone.Height / 2.0));
				var length = Math.Max(Math.Sqrt(dx * dx + dy * dy), 1.0);
				return (zone.CenterX + dx / length * zone.Width / 2.0, zone.CenterY + dy / length * zone.Height / 2.0);
			}
		}

		public void MoveTo(double x, double y) => Rect = new(x, y, Width, label.Height);
	}

	/// <summary>The labels around a picture of one size.</summary>
	private sealed class Placing
	{
		private readonly double _Width;
		private readonly LabelRect _Picture;
		private readonly Box[] _All;
		private Box[] _Pins = [];
		private readonly double _Middle;
		private readonly double _Floor;
		private readonly double _LeftEdge;
		private readonly double _RightEdge;

		/// <param name="view">The size of the part of the pane that the picture has.</param>
		/// <param name="labels">One for each zone.</param>
		/// <param name="picture">Where the picture is if both columns have room beside it.</param>
		/// <param name="isHeld">It stays there in any case.</param>
		public Placing((double Width, double Height) view, IReadOnlyList<PictureLabel> labels, LabelRect picture, bool isHeld = false)
		{
			(_Width, _Floor) = (view.Width, view.Height - Margin);
			_All = [..labels.Select((label, index) => new Box(index, label, new(picture.X + label.Zone.X * picture.Width, picture.Y + label.Zone.Y * picture.Height,
				label.Zone.Width * picture.Width, label.Zone.Height * picture.Height)))];
			var (first, last) = (_All.Min(static box => box.Zone.X), _All.Max(static box => box.Zone.Right));
			_Middle = (first + last) / 2.0;

			// The columns begin beside the picture, and no nearer to a zone than this.
			_LeftEdge = Math.Min(first - Distance, picture.X - Distance / 2.0);
			_RightEdge = Math.Max(last + Distance, picture.Right + Distance / 2.0);
			Divide(_All);
			var (needLeft, needRight) = (Widest(true), Widest(false));
			var room = view.Width - 2.0 * Margin - (_RightEdge - _LeftEdge);
			HasRoom = needLeft + needRight <= room;

			// If one column needs more than half of the room, the picture moves over. If both do, their texts are cut.
			var leftRoom = HasRoom ? Math.Clamp(_LeftEdge - Margin, needLeft, room - needRight)
				: needLeft <= room / 2.0 ? needLeft
				: needRight <= room / 2.0 ? room - needRight
				: room / 2.0;
			IsTooNarrow = !HasRoom && (leftRoom < Math.Min(needLeft, LeastColumn) || room - leftRoom < Math.Min(needRight, LeastColumn));
			if (IsTooNarrow || isHeld)
			{
				_LeftEdge = Math.Min(first - Distance, Math.Max(_LeftEdge, Margin + needLeft));
				_RightEdge = Math.Max(last + Distance, Math.Min(_RightEdge, view.Width - Margin - needRight));
			}
			else
			{
				var over = Margin + leftRoom - _LeftEdge;
				(_LeftEdge, _RightEdge, _Middle, picture) = (_LeftEdge + over, _RightEdge + over, _Middle + over, picture with { X = picture.X + over });
				foreach (var box in _All)
				{
					box.Zone = box.Zone with { X = box.Zone.X + over };
				}
			}

			_Picture = picture;
			foreach (var pin in _All.Where(static box => box.Label.IsPinned))
			{
				pin.Width = Math.Min(pin.Wanted, Math.Max(view.Width - 2.0 * Margin, LeastWidth));
				pin.Rect = Inside(view, new(picture.X + pin.Label.Zone.LabelX!.Value * picture.Width, picture.Y + pin.Label.Zone.LabelY!.Value * picture.Height, pin.Width, pin.Label.Height));
			}

			double Widest(bool isLeft) => _All.Where(box => box.IsLeft == isLeft && !box.Label.IsPinned).Select(static box => box.Wanted).DefaultIfEmpty(0.0).Max();
		}

		/// <summary>The columns stand beside a picture of this size, and no text has to be cut.</summary>
		public bool HasRoom { get; }

		/// <summary>There is no column that a text could be read in. Only labels that were moved by hand are shown then.</summary>
		public bool IsTooNarrow { get; }

		/// <summary>After <see cref="Run"/>: labels are wanted.</summary>
		public bool HasWanted { get; private set; }

		/// <summary>After <see cref="Run"/>: there was room for at least one.</summary>
		public bool HasAny { get; private set; }

		public PictureLabels Run(LabelsShown shown)
		{
			// If only what is pointed at is shown, the labels still go around each other as if all were: several can be lit at once.
			var wanted = _All.Where(box => shown != LabelsShown.Routed || box.Label.IsRouted).ToList();
			_Pins = [..wanted.Where(static box => box.Label.IsPinned)];
			var placed = IsTooNarrow ? [.._Pins] : wanted.ToList();
			while (Arrange(placed) is { } bad)
			{
				placed.Remove(bad);
			}

			(HasWanted, HasAny) = (wanted.Count > 0, placed.Count > 0);
			foreach (var box in _All.Except(placed).Where(static box => !box.Label.IsPinned))
			{
				if (IsTooNarrow)
				{
					PlaceOver(box, placed);
				}
				else
				{
					PlaceAlone(box, placed);
				}
			}

			var isShown = new bool[_All.Length];
			foreach (var box in placed)
			{
				isShown[box.Index] = shown != LabelsShown.Pointed;
			}

			return new()
			{
				Picture = _Picture,
				Labels = [.._All.Select(box => new PlacedLabel(box.Rect, box.Zone, isShown[box.Index], box.Rect.CenterX < box.Zone.CenterX, box.From, Enter(box.From, box.To), box.To))],
				Hidden = shown == LabelsShown.Pointed ? 0 : wanted.Count - placed.Count,
			};
		}

		/// <summary>Where a line that ends on the picture comes to it.</summary>
		private (double X, double Y) Enter((double X, double Y) from, (double X, double Y) to)
		{
			var part = Math.Clamp(Math.Max(Part(from.X, to.X, _Picture.X, _Picture.Right), Part(from.Y, to.Y, _Picture.Y, _Picture.Bottom)), 0.0, 1.0);
			return (from.X + (to.X - from.X) * part, from.Y + (to.Y - from.Y) * part);

			static double Part(double start, double end, double low, double high) => start < low && end > start ? (low - start) / (end - start)
				: start > high && end < start ? (high - start) / (end - start)
				: 0.0;
		}

		/// <summary>Gives each label its side: that of its zone, or the shorter column for zones near the middle and for what a full column can't take.</summary>
		private void Divide(IReadOnlyCollection<Box> boxes)
		{
			var most = _Floor - Top + Gap;
			var (left, right) = (0.0, 0.0);

			// The ones near the middle come last, when it is known which column is shorter. Moved ones count too, so that the others keep their sides.
			foreach (var box in boxes.OrderByDescending(box => Math.Abs(box.Zone.CenterX - _Middle)))
			{
				var isLeft = box.Zone.CenterX < _Middle;
				var need = box.Label.Height + Gap;
				var (own, other) = isLeft ? (left, right) : (right, left);
				if ((own + need > most || Math.Abs(box.Zone.CenterX - _Middle) < Distance) && other < own)
				{
					isLeft = !isLeft;
				}

				box.IsLeft = isLeft;
				left += isLeft ? need : 0.0;
				right += isLeft ? 0.0 : need;
			}
		}

		/// <summary>Places these labels beside each other.</summary>
		/// <returns>One that has to go because there is no room for all of them, or null.</returns>
		private Box? Arrange(List<Box> boxes)
		{
			Divide(boxes);
			return Side(true) ?? Side(false);

			Box? Side(bool isLeft)
			{
				var column = boxes.Where(box => box.IsLeft == isLeft && !box.Label.IsPinned).OrderBy(static box => box.Zone.CenterY).ThenBy(static box => box.Index).ToArray();
				if (column.Sum(static box => box.Label.Height + Gap) - Gap > _Floor - Top || !Stack(column))
				{
					// One without a route, also from the other column: that one takes what this one can't hold.
					return Array.FindLast(column, static box => !box.Label.IsRouted) ?? boxes.FindLast(static box => box.Label is { IsRouted: false, IsPinned: false }) ?? column[^1];
				}

				Uncross(column);
				return null;
			}
		}

		/// <summary>Puts the labels of a column at the heights of their zones and apart from each other and from those that were moved by hand.</summary>
		/// <returns>False if there is no room for them.</returns>
		private bool Stack(Box[] column)
		{
			var next = Top;
			foreach (var box in column)
			{
				next = Free(box, Math.Max(next, box.Zone.CenterY - box.Label.Height / 2.0), 1) + box.Label.Height + Gap;
			}

			var end = _Floor;
			for (var index = column.Length - 1; index >= 0; index--)
			{
				var box = column[index];
				if (box.Rect.Bottom > end)
				{
					Free(box, end - box.Label.Height, -1);
				}

				end = box.Rect.Y - Gap;
			}

			return column.Length == 0 || column[0].Rect.Y >= Top - 0.01;
		}

		/// <summary>Puts a label at this height, or at the next one in the direction where none is that was moved by hand.</summary>
		private double Free(Box box, double y, int direction)
		{
			Join(box);
			box.MoveTo(X(box), y);
			for (var tries = 0; tries <= _Pins.Length && _Pins.FirstOrDefault(pin => pin != box && pin.Rect.Overlaps(box.Rect, Gap - 0.01)) is { } pin; tries++)
			{
				box.MoveTo(box.Rect.X, direction > 0 ? pin.Rect.Bottom + Gap : pin.Rect.Y - Gap - box.Label.Height);
			}

			return box.Rect.Y;
		}

		/// <summary>The text is cut where the column ends.</summary>
		private void Join(Box box) => box.Width = Math.Max(Math.Min(box.Wanted, box.IsLeft ? _LeftEdge - Margin : _Width - Margin - _RightEdge), LeastWidth);

		private double X(Box box) => box.IsLeft ? _LeftEdge - box.Width : _RightEdge;

		/// <summary>Lets neighbors change places as long as fewer lines cross each other then.</summary>
		private void Uncross(Box[] column)
		{
			var crossings = Crossings(column);
			for (var round = 0; crossings > 0 && round < column.Length; round++)
			{
				var before = crossings;
				for (var index = 0; index + 1 < column.Length && crossings > 0; index++)
				{
					if (!Cross(column[index], column[index + 1]))
					{
						continue;
					}

					(column[index], column[index + 1]) = (column[index + 1], column[index]);
					if (Stack(column) && Crossings(column) is var now && now < crossings)
					{
						crossings = now;
						continue;
					}

					(column[index], column[index + 1]) = (column[index + 1], column[index]);
					Stack(column);
				}

				if (crossings == before)
				{
					return;
				}
			}
		}

		private static int Crossings(Box[] column)
		{
			var count = 0;
			for (var first = 0; first < column.Length; first++)
			{
				for (var second = first + 1; second < column.Length; second++)
				{
					count += Cross(column[first], column[second]) ? 1 : 0;
				}
			}

			return count;
		}

		private static bool Cross(Box first, Box second)
		{
			var (a, b, c, d) = (first.From, first.To, second.From, second.To);
			return Side(a, b, c) * Side(a, b, d) < 0.0 && Side(c, d, a) * Side(c, d, b) < 0.0;

			static double Side((double X, double Y) from, (double X, double Y) to, (double X, double Y) point) =>
				(to.X - from.X) * (point.Y - from.Y) - (to.Y - from.Y) * (point.X - from.X);
		}

		/// <summary>Without columns, a label that is only shown while its zone is pointed at has the whole width: above or below the picture, or on it if it is not high enough there, if possible on no other zone.</summary>
		private void PlaceOver(Box box, List<Box> placed)
		{
			var (zone, height) = (box.Zone, box.Label.Height);
			box.IsAlone = true;
			box.Width = Math.Min(box.Wanted, Math.Max(_Width - 2.0 * Margin, LeastWidth));
			var x = Math.Clamp(zone.CenterX - box.Width / 2.0, Margin, Math.Max(_Width - Margin - box.Width, Margin));
			var rects = Near(_Picture.Y - Gap - height, _Picture.Bottom + Gap).Concat(Near(Top, _Floor - height)).Concat(Near(zone.Y - Distance - height, zone.Bottom + Distance))
				.Where(y => y >= Top && y + height <= _Floor)
				.Select(y => new LabelRect(x, y, box.Width, height)).ToList();
			var free = rects.FindIndex(rect => !placed.Exists(other => other.Rect.Overlaps(rect)) && !Array.Exists(_All, other => other.Zone.Overlaps(rect)));
			box.MoveTo(x, rects.Count == 0 ? Math.Max(_Floor - height, Top) : free >= 0 ? rects[free].Y : rects[^1].Y);

			IEnumerable<double> Near(double above, double below) => zone.CenterY - above - height < below - zone.CenterY ? [above, below] : [below, above];
		}

		/// <summary>A label that is only shown while its zone is pointed at: in the free place that is nearest to its zone, or over the others if there is none.</summary>
		private void PlaceAlone(Box box, List<Box> placed)
		{
			var wanted = Math.Clamp(box.Zone.CenterY - box.Label.Height / 2.0, Top, Math.Max(_Floor - box.Label.Height, Top));
			LabelRect? best = null;
			foreach (var isLeft in (bool[])[box.Zone.CenterX < _Middle, box.Zone.CenterX >= _Middle])
			{
				box.IsLeft = isLeft;
				Join(box);
				var x = X(box);
				foreach (var y in placed.SelectMany(other => (double[])[other.Rect.Bottom + Gap, other.Rect.Y - Gap - box.Label.Height]).Prepend(wanted)
					         .Where(y => y >= Top && y + box.Label.Height <= _Floor).OrderBy(y => Math.Abs(y - wanted)))
				{
					var rect = new LabelRect(x, y, box.Width, box.Label.Height);
					if (!placed.Exists(other => other.Rect.Overlaps(rect)))
					{
						best ??= rect;
						break;
					}
				}

				if (best is not null)
				{
					break;
				}
			}

			if (best is { } free)
			{
				box.Rect = free;
				return;
			}

			box.IsLeft = box.Zone.CenterX < _Middle;
			Join(box);
			box.MoveTo(X(box), wanted);
		}
	}
}
