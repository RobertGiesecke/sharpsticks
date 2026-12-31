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

	/// <summary>The low end of the arrow of an axis (<see cref="AxisArcs"/>).</summary>
	ArcFrom,

	/// <summary>Its high end.</summary>
	ArcTo,

	/// <summary>The middle of its band, for its size and where on the circle it is.</summary>
	ArcSize,

	/// <summary>The end of the pin that stands on a zone while it is tilted.</summary>
	Pin,

	/// <summary>The inner end of the piece of a split arrow that is for the low half of the axis.</summary>
	GapFrom,

	/// <summary>That of the other piece.</summary>
	GapTo,

	/// <summary>The handle outside of a zone that turns it.</summary>
	Turn,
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

	/// <summary>
	/// The other zones that share the label. It has a line of text for each then, below the name: first that of <see cref="Zone"/>,
	/// then those of these.
	/// </summary>
	public ImmutableArray<PictureZone> Others { get; init; } = [];

	/// <summary>In pixels.</summary>
	public required double Width { get; init; }

	/// <inheritdoc cref="Width"/>
	public required double Height { get; init; }

	/// <summary>
	/// For each zone, which line of text is about it, from 0, or <see cref="Name"/>. <see cref="LeftOut"/> for one whose line isn't there, so no line leads
	/// there either, unless it lies together with one that has a line. Empty if each has its own, or if there is only one zone.
	/// </summary>
	public ImmutableArray<int> Lines { get; init; } = [];

	/// <summary>In <see cref="Lines"/>: the text about a zone isn't wanted.</summary>
	public const int LeftOut = -1;

	/// <summary>In <see cref="Lines"/>: the name is about the zone.</summary>
	public const int Name = -2;

	/// <summary>Its lines have a symbol, which needs room in any case.</summary>
	public bool HasSigns { get; init; }

	/// <summary>Its control does something. Without room for all labels, the others go first.</summary>
	public bool IsRouted { get; init; }

	public bool IsPinned => Pin is not null;

	/// <summary>The zone that has the place of a label that was moved. Null if it places itself.</summary>
	public PictureZone? Pin => Zone is { LabelX: not null, LabelY: not null } ? Zone : Others.FirstOrDefault(static zone => zone is { LabelX: not null, LabelY: not null });
}

/// <summary>Where a label is, and the line from it to its zone.</summary>
/// <param name="Rect">The label.</param>
/// <param name="Zone">Its zone.</param>
/// <param name="IsShown">Without pointing at it. Every other label has a place too, for when it comes up, unless <see cref="HasPlace"/> says no.</param>
/// <param name="IsLeft">In the column on the left, where the text ends at the zone's side.</param>
/// <param name="From">The end of the line at the label, beside its name.</param>
/// <param name="Edge">Where the line comes to the picture. The same as <paramref name="From"/> for a label that is on it.</param>
/// <param name="To">The end of the line at the zone.</param>
public readonly record struct PlacedLabel(LabelRect Rect, LabelRect Zone, bool IsShown, bool IsLeft, (double X, double Y) From, (double X, double Y) Edge, (double X, double Y) To)
{
	/// <summary>No other label can be at its place, so it can come up whenever its zone is in use.</summary>
	public bool HasOwn { get; init; } = true;

	/// <summary>False if it would cover something wherever it was, or if only labels with a route are wanted and it has none. It isn't shown at all then.</summary>
	public bool HasPlace { get; init; } = true;

	/// <summary>False for a zone that lies together with others of its label: one line leads to the nearest of them.</summary>
	public bool HasLine { get; init; } = true;

	/// <summary>
	/// What can be seen of the line from <see cref="Edge"/> to <see cref="To"/>. It passes behind other zones, so that nothing runs across
	/// their symbols. Not behind one that has the end of the line in it: there it says which zone is meant.
	/// </summary>
	public ImmutableArray<((double X, double Y) From, (double X, double Y) To)> Pieces { get => field.IsDefault ? [(Edge, To)] : field; init; }

	/// <summary>The line is that of several zones.</summary>
	public bool IsLineOfSeveral { get; init; }

	/// <summary>The same for each of <see cref="PictureLabel.Others"/>.</summary>
	public ImmutableArray<PlacedLabel> Others { get; init; } = [];
}

/// <summary>
/// Places a picture and the labels of its zones so that no label covers a zone, another label or the name of the picture.
/// The labels stand in a column on each side of the zones, in the order of the zones, or in one if there is no room for two and it can hold them all. The text is never scaled: if it needs more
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

	/// <summary>The dark line around the border of a zone, as pz has it in pictures.css.</summary>
	private const double Border = 1.0;
	private const double LeastScale = 0.5;
	private const double LeastWidth = 24.0;

	/// <summary>Without columns, the picture gets no smaller than this for one label above or below it.</summary>
	private const double LeastScaleAlone = 0.75;

	/// <summary>In a narrower column many labels would read the same.</summary>
	private static readonly double LeastColumn = WidthFor("Button 128");

	/// <summary>The middle of the first line of a label, which is the name, as pz-label has it in pictures.css.</summary>
	private const double NameMiddle = 7.5;

	/// <summary>From the middle of one line of a label to that of the next one.</summary>
	public const double LineHeight = 13.0;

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

		var placing = Fitted(null);
		if (placing.IsTooNarrow)
		{
			// One column, if it can hold them all. Without some of them, a readable picture is worth more. While something is dragged, it is where the picture has left room.
			var one = Fitted(held is { } still ? still.CenterX > view.Width / 2.0 : placing.IsMostlyLeft);
			if (!one.IsTooNarrow && one.Run(shown) is var all && one.HasAll)
			{
				return all;
			}
		}

		if (held is null && placing.IsTooNarrow)
		{
			return new Placing(view, labels, Alone()).Run(shown);
		}

		var placed = placing.Run(shown);

		// If there is no room for any label, nothing is gained by a smaller picture.
		return held is null && placing is { HasAny: false, HasWanted: true } ? new Placing(view, labels, At(1.0)).Run(shown) : placed;

		// The largest picture that leaves room, down to the smallest one.
		Placing Fitted(bool? side)
		{
			var fitted = new Placing(view, labels, held ?? At(1.0), held is not null, side);
			for (var scale = 1.0; held is null && !fitted.HasRoom && scale > LeastScale; scale -= 0.05)
			{
				fitted = new(view, labels, At(Math.Max(scale - 0.05, LeastScale)), false, side);
			}

			return fitted;
		}

		// Room for the one label that is pointed at, on the side of the picture where most zones are. It is there all the time: the picture must not jump.
		LabelRect Alone()
		{
			var (full, need) = (At(1.0), labels.Where(label => IsWanted(label, shown)).Select(static label => label.Height).DefaultIfEmpty().Max() + Gap);
			var scale = Math.Min((room.Height - need) / full.Height, 1.0);
			if (scale < LeastScaleAlone || full.Y - Top >= need)
			{
				return full;
			}

			var picture = At(scale);
			return picture with { Y = labels.SelectMany(static label => label.Others.Prepend(label.Zone)).Average(static zone => zone.Y + zone.Height / 2.0) > 0.5 ? Top : Top + room.Height - picture.Height };
		}

		LabelRect At(double scale) => new((view.Width - width * scale) / 2.0, Top + (room.Height - width * scale / ratio) / 2.0, width * scale, width * scale / ratio);
	}

	/// <summary>What a line of a label needs. As pz-label has it in pictures.css: letters of 11 pixels, and what is around them.</summary>
	public static double WidthFor(string text) => Math.Ceiling(TextWidth.Of(text, TextSize)) + 12.0;

	/// <summary>The size of the text in a label, in pixels.</summary>
	public const double TextSize = 11.0;

	/// <summary>The symbol before the text of a line, as part-sign has it in pictures.css.</summary>
	public const double SignWidth = 16.0;

	/// <summary>What is said of a use where this much room is. The device in front of it goes first, then the words of what stands behind it, and that at last: the number of the button says the most.</summary>
	/// <param name="use">What a control does.</param>
	/// <param name="device">How much of that is the device, see <see cref="ControlLine.DeviceIn"/>.</param>
	/// <param name="more">How many more things it does, as " + 1 more". Empty for none.</param>
	/// <param name="width">That of the label.</param>
	public static (string Use, string More) Fitting(string use, int device, string more, double width)
	{
		var (name, few) = (use[device..], more.Replace(" + ", " +", StringComparison.Ordinal).Replace(" more", string.Empty, StringComparison.Ordinal));
		return WidthFor(use + more) <= width ? (use, more)
			: WidthFor(name + more) <= width ? (name, more)
			: WidthFor(name + few) <= width ? (name, few)
			: (name, string.Empty);
	}

	/// <summary>The tooltip of a label, or of one of its lines, while zones are edited. There is no card then, so it has what the label has no room for.</summary>
	/// <param name="text">All of the text.</param>
	/// <param name="width">What there is for it.</param>
	public static string DragTip(double width, params ReadOnlySpan<string> text)
	{
		const string drag = "Drag it to another place. “Arrange: This” lets it place itself again.";
		foreach (var line in text)
		{
			if (WidthFor(line) > width)
			{
				return $"{string.Join('\n', text!)}\n{drag}";
			}
		}

		return drag;
	}

	/// <summary>Where a label may be dragged to: anywhere in the part of the pane that its picture has.</summary>
	public static LabelRect Inside((double Width, double Height) view, LabelRect label) => label with
	{
		X = Math.Clamp(label.X, Margin, Math.Max(view.Width - label.Width - Margin, Margin)), Y = Math.Clamp(label.Y, Top, Math.Max(view.Height - label.Height - Margin, Top)),
	};

	/// <summary>Without a route a label is there only if all of them are wanted, not even for a zone that is pointed at.</summary>
	private static bool IsWanted(PictureLabel label, LabelsShown shown) => shown != LabelsShown.Routed || label.IsRouted;

	private sealed class Box(int index, PictureLabel label, LabelRect[] zones)
	{
		public int Index => index;
		public PictureLabel Label => label;

		private readonly int[] _Together = Together(zones, number => ZoneOf(label, number).Arc is null);

		private static PictureZone ZoneOf(PictureLabel label, int number) => number == 0 ? label.Zone : label.Others[number - 1];

		/// <summary>It is an arrow: only a small part of its rectangle.</summary>
		public bool IsArc(int number) => ZoneOf(label, number).Arc is not null;

		/// <summary>The border of a zone that doesn't lie flat in the picture, as it is seen. Null for all others.</summary>
		public (double X, double Y)[]? TiltedEdge(int number) => ZoneTilts.IsTilted(ZoneOf(label, number)) ? [..EdgeOf(number).Select(point => (zones[number].X + point.X, zones[number].Y + point.Y))] : null;

		/// <summary>What of an arrow the lines of labels shouldn't go across.</summary>
		public List<(double X, double Y)[]> ShapesOf(int number) => AxisArcs.Shapes(ZoneOf(label, number)).ConvertAll(shape => shape.Select(point => OnScreen(number, point)).ToArray());

		/// <summary>Where the line to an arrow can end, and how much longer a line to the outer edge of the band may be to be better: the edges of its band and the sides of its heads, those behind the device last.</summary>
		public IEnumerable<((double X, double Y) Place, double Worse)> EndsOf(int number)
		{
			var stored = ZoneOf(label, number);
			return AxisArcs.Edge(stored).Select(point => (OnScreen(number, point), 0.0))
				.Concat(AxisArcs.HeadSides(stored).Select(side => (OnScreen(number, side.Place), (side.IsBack ? 60.0 : 15.0) + side.ToTip * 25.0)))
				.Concat(AxisArcs.Edge(stored, isOuter: false).Select(point => (OnScreen(number, point), 40.0)));
		}

		// Of a place on the picture, whose width counts for both directions.
		private (double X, double Y) OnScreen(int number, (double X, double Y) point)
		{
			var (stored, zone) = (ZoneOf(label, number), zones[number]);
			var (width, height) = (zone.Width / stored.Width, zone.Height / stored.Height);
			return (zone.X + (point.X - stored.X) * width, zone.Y + point.Y * width - stored.Y * height);
		}

		private readonly Dictionary<int, ImmutableArray<(double X, double Y)>> _Edges = [];

		// In pixels from the corner of its zone, so that it moves with that.
		private ImmutableArray<(double X, double Y)> EdgeOf(int number)
		{
			if (!_Edges.TryGetValue(number, out var edge))
			{
				var (stored, zone) = (ZoneOf(label, number), zones[number]);
				var (width, height) = (zone.Width / stored.Width, zone.Height / stored.Height);
				_Edges.Add(number, edge = stored.Arc is not null
					? [..AxisArcs.Edge(stored).Select(point => ((point.X - stored.X) * width, point.Y * width - stored.Y * height))]
					: [..ZoneTilts.Outline(stored, zone.Width, zone.Height).Select(point => (point.X + zone.Width / 2.0, point.Y + zone.Height / 2.0))]);
			}

			return edge;
		}

		public bool IsRound(int number) => ZoneOf(label, number).Shape == PictureZoneShape.Ellipse;

		/// <summary>That of the label, then those that share it.</summary>
		public LabelRect[] Zones => zones;

		/// <summary>All of them together.</summary>
		public LabelRect Zone { get; private set; } = Around(zones);

		/// <summary>What its text needs. In a narrow column it gets less.</summary>
		public double Wanted { get; } = Math.Min(label.Width, MostWidth);

		public double Width { get; set; } = Math.Min(label.Width, MostWidth);
		public LabelRect Rect { get; set; }
		public bool IsLeft { get; set; }

		/// <summary>How far its zones are to the right of the middle of all. Kept from before the picture moves over: rounded again, one in the middle could change its side.</summary>
		public double Offset { get; set; }

		/// <summary>Above or below its zone, with no other label near it.</summary>
		public bool IsAlone { get; set; }

		/// <summary>See <see cref="PlacedLabel.HasOwn"/>.</summary>
		public bool HasOwn { get; set; } = true;

		/// <summary>See <see cref="PlacedLabel.HasPlace"/>.</summary>
		public bool HasPlace { get; set; } = true;

		/// <summary>How far beside its zone the line of one that is alone begins, to go around other zones.</summary>
		public double Aside { get; set; }

		/// <summary>Beside the name, at the side of the zone. Anywhere else it could belong to the label above or below as well.</summary>
		public (double X, double Y) From => IsAlone ? (Math.Clamp(Zone.CenterX + Aside, Rect.X, Rect.Right), Math.Clamp(Zone.CenterY, Rect.Y, Rect.Bottom)) : (Zone.CenterX < Rect.CenterX ? Rect.X : Rect.Right, Rect.Y + Math.Min(NameMiddle, Rect.Height / 2.0));

		/// <summary>The zone lies together with others of this label.</summary>
		public bool IsTogether(int number) => _Together.Count(set => set == _Together[number]) > 1;

		private int LineOf(int number) => label.Lines.IsEmpty ? number : label.Lines[number];

		/// <summary>
		/// The line to one of its zones, to the nearest point of its edge. It begins beside the name, or beside the text of the zone if several share the label.
		/// Zones that lie together have one from the name to the nearest of them, if any of them has a text: their own lines could not be followed,
		/// and one from the text of a zone would seem to end at the zone in front of it.
		/// </summary>
		/// <returns>Null for the others of those, and for one whose text is left out.</returns>
		public ((double X, double Y) From, (double X, double Y) To)? Line(int number)
		{
			if (zones.Length == 1)
			{
				return LineFrom(From, number);
			}

			var line = LineOf(number);
			if (!IsTogether(number))
			{
				return line == PictureLabel.LeftOut ? null
					: line == PictureLabel.Name ? LineFrom(From, number)
					: LineFrom((Zone.CenterX < Rect.CenterX ? Rect.X : Rect.Right, Rect.Y + Math.Min(NameMiddle + LineHeight * (line + 1), Rect.Height)), number);
			}

			var together = Enumerable.Range(0, zones.Length).Where(other => _Together[other] == _Together[number]).ToArray();
			if (Array.TrueForAll(together, other => LineOf(other) == PictureLabel.LeftOut))
			{
				return null;
			}

			var nearest = together.MinBy(other => LineFrom(From, other) is var (from, to) ? Math.Pow(to.X - from.X, 2.0) + Math.Pow(to.Y - from.Y, 2.0) : 0.0);
			return nearest == number ? LineFrom(From, number) : null;
		}

		private ((double X, double Y) From, (double X, double Y) To) LineFrom((double X, double Y) from, int number)
		{
			var ((x, y), zone) = (from, zones[number]);
			if (IsArc(number) || ZoneTilts.IsTilted(ZoneOf(label, number)))
			{
				var (nearX, nearY) = EdgeOf(number).MinBy(point => Math.Pow(zone.X + point.X - x, 2.0) + Math.Pow(zone.Y + point.Y - y, 2.0));
				return (from, (zone.X + nearX, zone.Y + nearY));
			}

			if (!IsRound(number))
			{
				return (from, (Math.Clamp(x, zone.X, zone.Right), Math.Clamp(y, zone.Y, zone.Bottom)));
			}

			var (dx, dy) = ((x - zone.CenterX) / (zone.Width / 2.0), (y - zone.CenterY) / (zone.Height / 2.0));
			var length = Math.Max(Math.Sqrt(dx * dx + dy * dy), 1.0);
			return (from, (zone.CenterX + dx / length * zone.Width / 2.0, zone.CenterY + dy / length * zone.Height / 2.0));
		}

		/// <summary>Which zones lie together, as the first of those that each belongs to: another one is closer than the size of a zone.</summary>
		private static int[] Together(LabelRect[] zones, Func<int, bool> canBe)
		{
			var sets = Enumerable.Range(0, zones.Length).ToArray();
			for (var one = 0; one < zones.Length; one++)
			{
				for (var other = one + 1; other < zones.Length; other++)
				{
					if (sets[one] != sets[other] && canBe(one) && canBe(other) && AreClose(zones[one], zones[other]))
					{
						var (kept, gone) = (Math.Min(sets[one], sets[other]), Math.Max(sets[one], sets[other]));
						for (var index = 0; index < sets.Length; index++)
						{
							sets[index] = sets[index] == gone ? kept : sets[index];
						}
					}
				}
			}

			return sets;

			// The size is the longer side of the smaller one.
			static bool AreClose(LabelRect first, LabelRect second)
			{
				var (x, y) = (Math.Max(Math.Max(first.X - second.Right, second.X - first.Right), 0.0), Math.Max(Math.Max(first.Y - second.Bottom, second.Y - first.Bottom), 0.0));
				return Math.Sqrt(x * x + y * y) < Math.Min(Math.Max(first.Width, first.Height), Math.Max(second.Width, second.Height));
			}
		}

		public void MoveTo(double x, double y) => Rect = new(x, y, Width, label.Height);

		/// <summary>The picture has moved to the side, and its zones with it.</summary>
		public void Shift(double over)
		{
			for (var number = 0; number < zones.Length; number++)
			{
				zones[number] = zones[number] with { X = zones[number].X + over };
			}

			Zone = Around(zones);
		}

		private static LabelRect Around(LabelRect[] zones)
		{
			var (left, top) = (zones.Min(static zone => zone.X), zones.Min(static zone => zone.Y));
			return new(left, top, zones.Max(static zone => zone.Right) - left, zones.Max(static zone => zone.Bottom) - top);
		}
	}

	/// <summary>The labels around a picture of one size.</summary>
	private sealed class Placing
	{
		private readonly double _Width;
		private readonly LabelRect _Picture;
		private readonly Box[] _All;
		private readonly bool? _Side;
		private readonly bool _IsHeld;
		private Box[] _Pins = [];
		private bool _KeepsOffLines;
		private readonly double _Floor;
		private readonly double _LeftEdge;
		private readonly double _RightEdge;

		/// <param name="view">The size of the part of the pane that the picture has.</param>
		/// <param name="labels">One for each zone.</param>
		/// <param name="picture">Where the picture is if both columns have room beside it.</param>
		/// <param name="isHeld">It stays there in any case.</param>
		/// <param name="side">Where the only column is: true for the left. Null for one on each side.</param>
		public Placing((double Width, double Height) view, IReadOnlyList<PictureLabel> labels, LabelRect picture, bool isHeld = false, bool? side = null)
		{
			(_Width, _Floor, _Side, _IsHeld) = (view.Width, view.Height - Margin, side, isHeld);
			_All = [..labels.Select((label, index) => new Box(index, label, [..label.Others.Prepend(label.Zone).Select(zone => new LabelRect(picture.X + zone.X * picture.Width, picture.Y + zone.Y * picture.Height,
				zone.Width * picture.Width, zone.Height * picture.Height))]))];
			var (first, last) = (_All.Min(static box => box.Zone.X), _All.Max(static box => box.Zone.Right));
			var middle = (first + last) / 2.0;
			foreach (var box in _All)
			{
				box.Offset = box.Zone.CenterX - middle;
			}

			// The signs of an arrow are beyond its zone, and need only a little room.
			var (leftmost, rightmost) = (first - Distance, last + Distance);
			foreach (var zone in labels.SelectMany(static label => label.Others.Prepend(label.Zone)).Where(static zone => zone.Arc is not null))
			{
				var (left, right) = AxisArcs.SignsAcross(zone);
				(leftmost, rightmost) = (Math.Min(leftmost, picture.X + Math.Max(left, 0.0) * picture.Width - Gap), Math.Max(rightmost, picture.X + Math.Min(right, 1.0) * picture.Width + Gap));
			}

			// The columns begin beside the picture, and no nearer to a zone than this.
			_LeftEdge = Math.Min(leftmost, picture.X - Distance / 2.0);
			_RightEdge = Math.Max(rightmost, picture.Right + Distance / 2.0);
			Divide(_All);
			var (needLeft, needRight) = (Widest(true), Widest(false));

			// Where no label is, there is no line that needs room either.
			if (!isHeld)
			{
				_LeftEdge = needLeft > 0.0 ? _LeftEdge : Math.Min(first, picture.X);
				_RightEdge = needRight > 0.0 ? _RightEdge : Math.Max(last, picture.Right);
			}

			var room = view.Width - 2.0 * Margin - (_RightEdge - _LeftEdge);
			HasRoom = needLeft + needRight <= room;

			// If one column needs more than half of the room, the picture moves over. If both do, their texts are cut.
			var leftRoom = HasRoom ? Math.Clamp(_LeftEdge - Margin, needLeft, room - needRight)
				: needLeft <= room / 2.0 ? needLeft
				: needRight <= room / 2.0 ? room - needRight
				: room / 2.0;
			IsTooNarrow = !HasRoom && (leftRoom < Math.Min(needLeft, Least(true)) || room - leftRoom < Math.Min(needRight, Least(false)));
			if (IsTooNarrow || isHeld)
			{
				_LeftEdge = Math.Min(leftmost, Math.Max(_LeftEdge, Margin + needLeft));
				_RightEdge = Math.Max(rightmost, Math.Min(_RightEdge, view.Width - Margin - needRight));
			}
			else
			{
				var over = Margin + leftRoom - _LeftEdge;
				(_LeftEdge, _RightEdge, picture) = (_LeftEdge + over, _RightEdge + over, picture with { X = picture.X + over });
				foreach (var box in _All)
				{
					box.Shift(over);
				}
			}

			_Picture = picture;
			foreach (var pin in _All.Where(static box => box.Label.IsPinned))
			{
				pin.Width = Math.Min(pin.Wanted, Math.Max(view.Width - 2.0 * Margin, LeastWidth));
				pin.Rect = Inside(view, new(picture.X + pin.Label.Pin!.LabelX!.Value * picture.Width, picture.Y + pin.Label.Pin!.LabelY!.Value * picture.Height, pin.Width, pin.Label.Height));
			}

			double Least(bool isLeft) => LeastColumn + (Array.Exists(_All, box => box.IsLeft == isLeft && box.Label is { IsPinned: false, HasSigns: true }) ? SignWidth : 0.0);
			double Widest(bool isLeft) => _All.Where(box => box.IsLeft == isLeft && !box.Label.IsPinned).Select(static box => box.Wanted).DefaultIfEmpty(0.0).Max();
		}

		/// <summary>More zones are on the left.</summary>
		public bool IsMostlyLeft => _All.Count(static box => box.Offset < 0.0) * 2 > _All.Length;

		/// <summary>The columns stand beside a picture of this size, and no text has to be cut.</summary>
		public bool HasRoom { get; }

		/// <summary>There is no column that a text could be read in. Only labels that were moved by hand are shown then.</summary>
		public bool IsTooNarrow { get; }

		/// <summary>After <see cref="Run"/>: labels are wanted.</summary>
		public bool HasWanted { get; private set; }

		/// <summary>After <see cref="Run"/>: there was room for at least one.</summary>
		public bool HasAny { get; private set; }

		/// <summary>After <see cref="Run"/>: there was room for all that are wanted.</summary>
		public bool HasAll { get; private set; }

		public PictureLabels Run(LabelsShown shown)
		{
			// If only what is pointed at is shown, the labels still go around each other as if all were: several can be lit at once.
			var wanted = _All.Where(box => IsWanted(box.Label, shown)).ToList();
			_Pins = [..wanted.Where(static box => box.Label.IsPinned)];
			var placed = IsTooNarrow ? [.._Pins] : wanted.ToList();

			// Off the lines of those that were moved by hand, as long as there is room for all of them.
			_KeepsOffLines = _Pins.Length > 0;
			if (_KeepsOffLines && Arrange(placed) is not null)
			{
				_KeepsOffLines = false;
			}

			while (Arrange(placed) is { } bad)
			{
				placed.Remove(bad);
			}

			Uncross(Column(placed, true));
			Uncross(Column(placed, false));

			(HasWanted, HasAny, HasAll) = (wanted.Count > 0, placed.Count > 0, placed.Count == wanted.Count);
			foreach (var box in _All.Where(box => !IsWanted(box.Label, shown)))
			{
				box.HasPlace = false;
			}

			PlaceHidden(placed);

			var isShown = new bool[_All.Length];
			foreach (var box in placed)
			{
				isShown[box.Index] = shown != LabelsShown.Pointed;
			}

			return new()
			{
				Picture = _Picture,
				Labels = [.._All.Select(box => Placed(box, 0) with { Others = [..Enumerable.Range(1, box.Zones.Length - 1).Select(number => Placed(box, number))] })],
				Hidden = shown == LabelsShown.Pointed ? 0 : wanted.Count - placed.Count,
			};

			PlacedLabel Placed(Box box, int number)
			{
				var (from, to) = box.Line(number) ?? (box.From, box.From);
				to = box.Line(number) is null ? to : Uncovered(from, to, box, number);
				var edge = Enter(from, to);
				return new(box.Rect, box.Zones[number], isShown[box.Index], box.Rect.CenterX < box.Zone.CenterX, from, edge, to)
				{
					HasOwn = box.HasOwn, HasPlace = box.HasPlace, HasLine = box.Line(number) is not null, IsLineOfSeveral = box.IsTogether(number), Pieces = Visible(edge, to, (box, number)),
				};
			}
		}

		/// <summary>Where the line to an arrow ends: at the nearest point of its band that is reached across as few arrows as can be, its own included, and better on the outer edge.</summary>
		private (double X, double Y) BesideArrows((double X, double Y) from, (double X, double Y) to, Box of, int number)
		{
			_Arrows ??= [.._All.SelectMany(static box => Enumerable.Range(0, box.Zones.Length).Where(box.IsArc).SelectMany(box.ShapesOf))];
			var (best, least) = (to, (Crossed: int.MaxValue, Distance: double.MaxValue));
			foreach (var ((x, y), worse) in of.EndsOf(number))
			{
				var distance = double.Hypot(x - from.X, y - from.Y);

				// It ends on the edge, which isn't across it.
				var share = distance < 2.0 ? 0.0 : 1.0 - 1.5 / distance;
				var end = (X: from.X + (x - from.X) * share, Y: from.Y + (y - from.Y) * share);
				var tried = (_Arrows.Count(shape => IsAcross(from, end, shape)), distance + worse);
				if (tried.CompareTo(least) < 0)
				{
					(best, least) = ((x, y), tried);
				}
			}

			return best;

			static bool IsAcross((double X, double Y) from, (double X, double Y) to, (double X, double Y)[] shape)
			{
				for (var index = 0; index < shape.Length; index++)
				{
					var (one, other) = (shape[index], shape[(index + 1) % shape.Length]);
					if (Side(from, to, one) != Side(from, to, other) && Side(one, other, from) != Side(one, other, to))
					{
						return true;
					}
				}

				return false;
			}

			static bool Side((double X, double Y) from, (double X, double Y) to, (double X, double Y) point) => (to.X - from.X) * (point.Y - from.Y) > (to.Y - from.Y) * (point.X - from.X);
		}

		/// <summary>The parts of all arrows on the picture.</summary>
		private List<(double X, double Y)[]>? _Arrows;

		/// <summary>
		/// Where a line ends that would end on a smaller zone, which lies on the edge of the one that is meant: at the nearest point of
		/// the edge that no other zone covers. It would seem to belong to the smaller one.
		/// </summary>
		private (double X, double Y) Uncovered((double X, double Y) from, (double X, double Y) to, Box of, int number)
		{
			const int points = 72;
			const double apart = 4.0;
			var zone = of.Zones[number];
			if (of.IsArc(number))
			{
				return BesideArrows(from, to, of, number);
			}

			if (!IsCovered(to))
			{
				return to;
			}

			var (best, least) = (to, double.MaxValue);
			if (of.TiltedEdge(number) is { } edge)
			{
				return edge.Where(point => !IsCovered(point)).DefaultIfEmpty(to).MinBy(point => Math.Pow(point.X - from.X, 2.0) + Math.Pow(point.Y - from.Y, 2.0));
			}

			for (var point = 0; point < points; point++)
			{
				var (sin, cos) = Math.SinCos(point * 2.0 * Math.PI / points);

				// Around the ellipse, or the same directions up to the sides of the rectangle.
				var reach = of.IsRound(number) ? 1.0 : 1.0 / Math.Max(Math.Abs(sin), Math.Abs(cos));
				var tried = (X: zone.CenterX + cos * reach * zone.Width / 2.0, Y: zone.CenterY + sin * reach * zone.Height / 2.0);
				var distance = Math.Pow(tried.X - from.X, 2.0) + Math.Pow(tried.Y - from.Y, 2.0);
				if (distance < least && !IsCovered(tried))
				{
					(best, least) = (tried, distance);
				}
			}

			return best;

			bool IsCovered((double X, double Y) point)
			{
				foreach (var box in _All)
				{
					foreach (var other in box.Zones)
					{
						if (other.Width * other.Height < zone.Width * zone.Height && point.X > other.X - apart && point.X < other.Right + apart && point.Y > other.Y - apart && point.Y < other.Bottom + apart)
						{
							return true;
						}
					}
				}

				return false;
			}
		}

		/// <summary>The parts of a line that are behind no other zone than the one it leads to.</summary>
		private ImmutableArray<((double X, double Y) From, (double X, double Y) To)> Visible((double X, double Y) from, (double X, double Y) to, (Box Box, int Number) of)
		{
			var hidden = new List<(double Enter, double Leave)>();
			foreach (var box in _All)
			{
				for (var number = 0; number < box.Zones.Length; number++)
				{
					if ((box.Index, number) != (of.Box.Index, of.Number) && !box.IsArc(number) && (box.TiltedEdge(number) is { } edge ? ZoneTilts.Inside(from, to, edge) : Behind(from, to, box.Zones[number], box.IsRound(number))) is { } behind && behind.Leave < 1.0)
					{
						hidden.Add(behind);
					}
				}
			}

			if (hidden.Count == 0)
			{
				return [(from, to)];
			}

			hidden.Sort();
			var pieces = ImmutableArray.CreateBuilder<((double X, double Y), (double X, double Y))>();
			var next = 0.0;
			foreach (var (enter, leave) in hidden)
			{
				if (enter > next)
				{
					pieces.Add((At(next), At(enter)));
				}

				next = Math.Max(next, leave);
			}

			pieces.Add((At(next), to));
			return pieces.DrainToImmutable();

			(double X, double Y) At(double part) => (from.X + (to.X - from.X) * part, from.Y + (to.Y - from.Y) * part);
		}

		/// <summary>From where to where a line is behind a zone, as shares of its length.</summary>
		/// <returns>Null if it passes beside it.</returns>
		private static (double Enter, double Leave)? Behind((double X, double Y) from, (double X, double Y) to, LabelRect zone, bool isRound)
		{
			var (dx, dy) = (to.X - from.X, to.Y - from.Y);
			var (enter, leave) = (0.0, 1.0);
			if (isRound)
			{
				// In a space where the zone is a circle of radius 1 around 0.
				var (radiusX, radiusY) = (zone.Width / 2.0 + Border, zone.Height / 2.0 + Border);
				var (x, y, overX, overY) = ((from.X - zone.CenterX) / radiusX, (from.Y - zone.CenterY) / radiusY, dx / radiusX, dy / radiusY);
				var (a, b, c) = (overX * overX + overY * overY, x * overX + y * overY, x * x + y * y - 1.0);
				var root = b * b - a * c;
				if (a <= 0.0 || root <= 0.0)
				{
					return null;
				}

				(enter, leave) = (Math.Max((-b - Math.Sqrt(root)) / a, 0.0), Math.Min((-b + Math.Sqrt(root)) / a, 1.0));
				return enter < leave ? (enter, leave) : null;
			}

			return Cut(from.X, dx, zone.X - Border, zone.Right + Border) && Cut(from.Y, dy, zone.Y - Border, zone.Bottom + Border) && enter < leave ? (enter, leave) : null;

			bool Cut(double start, double length, double low, double high)
			{
				if (Math.Abs(length) < 0.01)
				{
					return start > low && start < high;
				}

				var (one, other) = ((low - start) / length, (high - start) / length);
				(enter, leave) = (Math.Max(enter, Math.Min(one, other)), Math.Min(leave, Math.Max(one, other)));
				return true;
			}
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
			if (_Side is { } side)
			{
				foreach (var box in boxes)
				{
					box.IsLeft = side;
				}

				return;
			}

			var most = _Floor - Top + Gap;
			var (left, right) = (0.0, 0.0);

			// The ones near the middle come last, when it is known which column is shorter. Moved ones count too, so that the others keep their sides.
			foreach (var box in boxes.OrderByDescending(static box => Math.Abs(box.Offset)))
			{
				var isLeft = box.Offset < 0.0;
				var need = box.Label.Height + Gap;
				var (own, other) = isLeft ? (left, right) : (right, left);
				if ((own + need > most || Math.Abs(box.Offset) < Distance) && other < own)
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
				var column = Column(boxes, isLeft);
				if (column.Sum(static box => box.Label.Height + Gap) - Gap > _Floor - Top || !Stack(column))
				{
					// One without a route, also from the other column: that one takes what this one can't hold.
					return Array.FindLast(column, static box => !box.Label.IsRouted) ?? boxes.FindLast(static box => box.Label is { IsRouted: false, IsPinned: false }) ?? column[^1];
				}

				return null;
			}
		}

		/// <summary>From the top to the bottom. Of zones at the same height, the one nearest to the column comes first, so that no line has to pass the others.</summary>
		private static Box[] Column(List<Box> boxes, bool isLeft) => [..boxes.Where(box => box.IsLeft == isLeft && !box.Label.IsPinned)
			.OrderBy(static box => box.Zone.CenterY).ThenBy(box => isLeft ? box.Zone.X : -box.Zone.Right).ThenBy(static box => box.Index)];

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
			for (var tries = 0; tries <= _Pins.Sum(static pin => pin.Zones.Length + 1) && Blocked(box) is var (top, bottom); tries++)
			{
				box.MoveTo(box.Rect.X, direction > 0 ? bottom + Gap : top - Gap - box.Label.Height);
			}

			return box.Rect.Y;
		}

		/// <summary>From where to where a label that was moved by hand, or its line, is in the way of this one. Null if none is.</summary>
		private (double Top, double Bottom)? Blocked(Box box)
		{
			foreach (var pin in _Pins)
			{
				if (pin == box)
				{
					continue;
				}

				if (pin.Rect.Overlaps(box.Rect, Gap - 0.01))
				{
					return (pin.Rect.Y, pin.Rect.Bottom);
				}

				for (var number = 0; _KeepsOffLines && number < pin.Zones.Length; number++)
				{
					if (pin.Line(number) is not var (from, to))
					{
						continue;
					}

					// The part of the line that is as far to the left or right as this label.
					var (low, high) = (Math.Max(Math.Min(from.X, to.X), box.Rect.X), Math.Min(Math.Max(from.X, to.X), box.Rect.Right));
					if (low >= high)
					{
						continue;
					}

					var (first, last) = (At(low), At(high));
					var (top, bottom) = (Math.Min(first, last), Math.Max(first, last));
					if (top < box.Rect.Bottom + Gap - 0.01 && box.Rect.Y < bottom + Gap - 0.01)
					{
						return (top, bottom);
					}

					double At(double x) => from.Y + (to.Y - from.Y) * (x - from.X) / (to.X - from.X);
				}
			}

			return null;
		}

		/// <summary>The text is cut where the column ends.</summary>
		private void Join(Box box) => box.Width = Math.Max(Math.Min(box.Wanted, box.IsLeft ? _LeftEdge - Margin : _Width - Margin - _RightEdge), LeastWidth);

		private double X(Box box) => box.IsLeft ? _LeftEdge - box.Width : _RightEdge;

		/// <summary>Lets neighbors change places as long as fewer lines cross each other or run through other zones then.</summary>
		private void Uncross(Box[] column)
		{
			var faults = Faults(column);
			for (var round = 0; faults > 0 && round < column.Length; round++)
			{
				var before = faults;
				for (var index = 0; index + 1 < column.Length && faults > 0; index++)
				{
					if (Hits(column[index]) + Hits(column[index + 1]) == 0 && !Cross(column[index], column[index + 1]))
					{
						continue;
					}

					(column[index], column[index + 1]) = (column[index + 1], column[index]);
					if (Stack(column) && Faults(column) is var now && now < faults)
					{
						faults = now;
						continue;
					}

					(column[index], column[index + 1]) = (column[index + 1], column[index]);
					Stack(column);
				}

				if (faults == before)
				{
					return;
				}
			}
		}

		private int Faults(Box[] column)
		{
			var count = 0;
			for (var first = 0; first < column.Length; first++)
			{
				count += Hits(column[first]);
				for (var second = first + 1; second < column.Length; second++)
				{
					count += Cross(column[first], column[second]) ? 1 : 0;
				}
			}

			return count;
		}

		private static bool Cross(Box first, Box second)
		{
			for (var one = 0; one < first.Zones.Length; one++)
			{
				if (first.Line(one) is not var (a, b))
				{
					continue;
				}

				for (var other = 0; other < second.Zones.Length; other++)
				{
					if (second.Line(other) is var (c, d) && Side(a, b, c) * Side(a, b, d) < 0.0 && Side(c, d, a) * Side(c, d, b) < 0.0)
					{
						return true;
					}
				}
			}

			return false;

			static double Side((double X, double Y) from, (double X, double Y) to, (double X, double Y) point) =>
				(to.X - from.X) * (point.Y - from.Y) - (to.Y - from.Y) * (point.X - from.X);
		}

		/// <summary>Through how many zones of other labels the lines of a label run. Those that share it are beside each other wherever it stands.</summary>
		private int Hits(Box box)
		{
			var count = 0;
			for (var number = 0; number < box.Zones.Length; number++)
			{
				if (box.Line(number) is not var (from, to))
				{
					continue;
				}

				foreach (var other in _All)
				{
					if (other.Index == box.Index)
					{
						continue;
					}

					foreach (var zone in other.Zones)
					{
						count += Runs(from, to, zone) ? 1 : 0;
					}
				}
			}

			return count;

			// The part of the line that is between the sides of the zone and between its top and its bottom.
			static bool Runs((double X, double Y) from, (double X, double Y) to, LabelRect zone)
			{
				var (x, y) = from;
				var (first, last) = (0.0, 1.0);
				return Cut(x, to.X, zone.X, zone.Right) && Cut(y, to.Y, zone.Y, zone.Bottom) && first < last;

				bool Cut(double start, double end, double low, double high)
				{
					if (Math.Abs(end - start) < 0.01)
					{
						return start > low && start < high;
					}

					var (enter, leave) = ((low - start) / (end - start), (high - start) / (end - start));
					(first, last) = (Math.Max(first, Math.Min(enter, leave)), Math.Min(last, Math.Max(enter, leave)));
					return true;
				}
			}
		}

		/// <summary>
		/// Places the labels that only come up. None covers one that is shown. In a column they keep off each other too, so any number of them can be there at once.
		/// The others can have the same place, and only one of those is there at a time.
		/// </summary>
		private void PlaceHidden(List<Box> placed)
		{
			// From here on also those with a place in a column.
			var taken = placed.ToList();
			var hidden = _All.Except(placed).Where(static box => box.HasPlace).OrderBy(static box => !box.Label.IsPinned).ThenBy(static box => !box.Label.IsRouted).ToList();
			hidden.RemoveAll(box =>
			{
				// While something is dragged, one that was moved stays under the pointer.
				box.HasOwn = box.Label.IsPinned ? !IsTaken(box.Rect) || _IsHeld : !IsTooNarrow && PlaceBeside(box, taken);
				if (box.HasOwn)
				{
					taken.Add(box);
				}

				return box.HasOwn;
			});
			foreach (var box in hidden)
			{
				box.HasPlace = PlaceOver(box, taken);
			}

			bool IsTaken(LabelRect rect) => taken.Exists(other => other.Rect.Overlaps(rect));
		}

		/// <summary>In a column, at the free place that is nearest to its zone.</summary>
		/// <returns>False if there is none.</returns>
		private bool PlaceBeside(Box box, List<Box> taken)
		{
			var wanted = Math.Clamp(box.Zone.CenterY - box.Label.Height / 2.0, Top, Math.Max(_Floor - box.Label.Height, Top));
			foreach (var isLeft in _Side is { } side ? (bool[])[side] : [box.Offset < 0.0, box.Offset >= 0.0])
			{
				box.IsLeft = isLeft;
				Join(box);
				var x = X(box);
				foreach (var y in taken.SelectMany(other => (double[])[other.Rect.Bottom + Gap, other.Rect.Y - Gap - box.Label.Height]).Prepend(wanted).Append(Top).Append(_Floor - box.Label.Height)
					         .Where(y => y >= Top && y + box.Label.Height <= _Floor).OrderBy(y => Math.Abs(y - wanted)))
				{
					if (IsFree(new(x, y, box.Width, box.Label.Height), taken))
					{
						box.MoveTo(x, y);
						return true;
					}
				}
			}

			return false;
		}

		/// <summary>With all of its text above or below the picture, or else on it near its zone, where it covers no other zone.</summary>
		/// <returns>False if it would cover something anywhere.</returns>
		private bool PlaceOver(Box box, List<Box> taken)
		{
			const double step = 8.0;
			var (zone, height) = (box.Zone, box.Label.Height);
			box.IsAlone = true;
			box.IsLeft = box.Offset < 0.0;
			box.Width = Math.Min(box.Wanted, Math.Max(_Width - 2.0 * Margin, LeastWidth));
			var (last, floor) = (Math.Max(_Width - Margin - box.Width, Margin), _Floor - height);
			var x = Math.Clamp(zone.CenterX - box.Width / 2.0, Margin, last);
			var isPlaced = TryNear(_Picture.Y - Gap - height, _Picture.Bottom + Gap) || Search(isOnPicture: false) || TryNear(zone.Y - Distance - height, zone.Bottom + Distance) || Search(isOnPicture: true);
			if (!isPlaced)
			{
				box.MoveTo(x, Math.Max(floor, Top));
				return false;
			}

			for (var aside = 0.0; box.Zones.Length == 1 && Hits(box) > 0 && aside < box.Width; aside = aside > 0.0 ? -aside : 4.0 - aside)
			{
				box.Aside = aside;
			}

			box.Aside = Hits(box) > 0 ? 0.0 : box.Aside;
			return true;

			bool TryNear(double above, double below) => zone.CenterY - above - height < below - zone.CenterY ? Try(above) || Try(below) : Try(below) || Try(above);

			bool Try(double y)
			{
				if (y < Top || y > floor || !IsFree(new(x, y, box.Width, height), taken))
				{
					return false;
				}

				box.MoveTo(x, y);
				return true;
			}

			// The free place that is nearest to the zone.
			bool Search(bool isOnPicture)
			{
				(double X, double Y)? best = null;
				var least = double.MaxValue;
				foreach (var y in Enumerable.Range(0, (int)Math.Max((floor - Top) / step + 1.0, 0.0)).Select(static row => Top + row * step).OrderBy(Down))
				{
					var down = Down(y);
					if (down * down >= least)
					{
						// All further rows are as far away at least.
						break;
					}

					if (!isOnPicture && y + height > _Picture.Y && y < _Picture.Bottom)
					{
						continue;
					}

					for (var left = Margin; left <= last; left += step)
					{
						var sideways = Math.Max(Math.Max(left - zone.Right, zone.X - left - box.Width), 0.0);
						var distance = sideways * sideways + down * down;
						if (distance < least && (isOnPicture || left < _Picture.Right && left + box.Width > _Picture.X) && IsFree(new(left, y, box.Width, height), taken))
						{
							(best, least) = ((left, y), distance);
						}
					}
				}

				if (best is var (bestX, bestY))
				{
					box.MoveTo(bestX, bestY);
				}

				return best is not null;
			}

			double Down(double y) => Math.Max(Math.Max(y - zone.Bottom, zone.Y - y - height), 0.0);
		}
		private bool IsFree(LabelRect rect, List<Box> taken) =>
			!taken.Exists(other => other.Rect.Overlaps(rect)) && !Array.Exists(_All, other => Array.Exists(other.Zones, zone => zone.Overlaps(rect)));
	}
}
