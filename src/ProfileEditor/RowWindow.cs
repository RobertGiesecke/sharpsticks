namespace SharpSticks.ProfileEditor;

/// <summary>
/// Which rows of a long list are in the page. The others only leave their height. A short list is there as a whole,
/// so that the browser's own search finds everything in it.
/// </summary>
/// <remarks>Not Blazor's Virtualize: that needs rows of one height and draws the selected row too late to scroll to it.</remarks>
public sealed class RowWindow
{
	/// <summary>A list with more rows than this is not in the page as a whole.</summary>
	public const int AllRows = 100;

	/// <summary>The heights are those of .rt-even in routes.css.</summary>
	public const int RowHeight = 28;

	/// <summary>What a row is higher for each line below its first one.</summary>
	public const int LineHeight = 17;

	// Rows this close to the visible part are there too, so that scrolling with the wheel shows no gaps.
	private const double Margin = 300.0;

	// The rows change only when the list was scrolled this far, and not on every event.
	private const double Slack = 150.0;

	// Where each row starts, and where the last one ends.
	private int[] _Tops = [0];
	private double _From;

	public int Count => _Tops.Length - 1;
	public bool IsPart => Count > AllRows;

	/// <summary>The first row in the page.</summary>
	public int First { get; private set; }

	/// <summary>The one after the last row in the page.</summary>
	public int End { get; private set; }

	/// <summary>The height of the rows above and below those in the page.</summary>
	public int Above => _Tops[First];
	public int Below => _Tops[^1] - _Tops[End];

	/// <summary>At least the height of the list on screen.</summary>
	public double Height { get; set; } = 1200.0;

	/// <summary>Takes other rows. The list stays where it is scrolled to.</summary>
	/// <param name="lines">How many lines each row has below its first one.</param>
	public void Measure(IReadOnlyList<int> lines)
	{
		_Tops = new int[lines.Count + 1];
		for (var index = 0; index < lines.Count; index++)
		{
			_Tops[index + 1] = _Tops[index] + RowHeight + lines[index] * LineHeight;
		}

		Set(_From);
	}

	/// <summary>The list was scrolled.</summary>
	/// <returns>Whether other rows are in the page now.</returns>
	public bool Scroll(double top)
	{
		if (!IsPart)
		{
			_From = top;
			return false;
		}

		if (Math.Abs(top - _From) < Slack)
		{
			return false;
		}

		var before = (First, End);
		Set(top);
		return before != (First, End);
	}

	/// <summary>Makes sure that a row is in the page, together with what is on screen when the list is scrolled to it.</summary>
	/// <param name="index">Less than 0 for none.</param>
	public void Show(int index)
	{
		if (index < 0 || index >= Count || index >= First && index < End)
		{
			return;
		}

		// The browser scrolls no further than it has to: a row from above ends up at the top, one from below at the bottom.
		Set(index < First ? _Tops[index] : _Tops[index + 1] - Height);
	}

	private void Set(double from)
	{
		_From = Math.Clamp(from, 0.0, Math.Max(0.0, _Tops[^1] - Height));
		(First, End) = IsPart ? (RowAt(_From - Margin), Math.Min(Count, RowAt(_From + Height + Margin) + 1)) : (0, Count);
	}

	private int RowAt(double y)
	{
		var found = Array.BinarySearch(_Tops, (int)Math.Clamp(y, 0.0, _Tops[^1]));
		return Math.Min(found < 0 ? ~found - 1 : found, Count);
	}
}
