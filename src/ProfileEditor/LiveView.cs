using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The input or output that a row of a list stands for, for its mark.</summary>
/// <param name="Group">The device, as the Inputs and Outputs lists name it.</param>
/// <param name="Line">The control.</param>
/// <param name="IsOutput">Otherwise an input.</param>
public sealed record MarkedControl(string Group, ControlLine Line, bool IsOutput)
{
	/// <summary>The route that the mark gets its values from. Null if it has none, or if the device itself says where the input is.</summary>
	public string? RouteId => !IsOutput && IsReported(Line) ? null : Line.Route?.Id;

	/// <summary>Whether an input is one that its device reports as soon as anybody looks, with a route or without.</summary>
	internal static bool IsReported(ControlLine line) => line.Control is DeviceAxisSourceDto or DeviceButtonSourceDto or HatSourceDto;
}

/// <summary>
/// Which rows of a picker or of the search are on screen. All of their rows are in the page, which can be hundreds, but there
/// are only marks for these: when the list is scrolled, those of the rows that have gone take the place of the ones that come.
/// </summary>
public sealed class LiveView
{
	// Those of .pick-row, .pick-list and .search-list in pickers.css and search.css. A heading is a little lower than a row.
	private const double RowHeight = 28.0;

	// 14 of them fit into the list. The others are above and below, four and four, so that a step of the wheel shows no gaps.
	private const int MostRows = 22;
	private const double Above = 4.0 * RowHeight;

	private readonly List<(MarkedControl? Mark, int Headings)> _Rows = [];
	private double _Top;
	private int _Headings;
	private int _First;

	/// <summary>Other rows are on screen now, or the rows are others.</summary>
	public event Action? Changed;

	/// <summary>Goes up with each change.</summary>
	public int Version { get; private set; }

	/// <summary>How many marks are enough for every place in the list.</summary>
	public int Count => MostRows + _Headings;

	/// <summary>The row of one of the marks. A row keeps its mark for as long as it is on screen, and none is ever idle in a long list, so none is made again.</summary>
	/// <param name="number">From 0 to <see cref="Count"/>.</param>
	/// <returns>What it shows, the row, and how many headings are above that. Nothing is shown if there is no such row or it has no mark.</returns>
	public (MarkedControl? Mark, int Row, int Headings) Of(int number)
	{
		var row = _First + ((number - _First) % Count + Count) % Count;
		return row < _Rows.Count ? (_Rows[row].Mark, row, _Rows[row].Headings) : default;
	}

	/// <summary>The list has other rows.</summary>
	/// <param name="rows">All of them, each with whether there is a heading above it.</param>
	public void Show(IEnumerable<(MarkedControl? Mark, bool HasHeading)> rows)
	{
		_Rows.Clear();
		_Headings = 0;
		foreach (var (mark, hasHeading) in rows)
		{
			_Headings += hasHeading ? 1 : 0;
			_Rows.Add((mark, _Headings));
		}

		Look();
		Tell();
	}

	/// <summary>The list was scrolled.</summary>
	/// <param name="top">How far.</param>
	public void Scroll(double top)
	{
		_Top = top;
		if (Look())
		{
			Tell();
		}
	}

	private void Tell()
	{
		Version++;
		Changed?.Invoke();
	}

	private bool Look()
	{
		var before = _First;
		// Where the headings are doesn't matter: it can be one row less for each of them, and there are as many marks more.
		_First = Math.Max(Math.Min((int)((_Top - Above) / RowHeight) - _Headings, _Rows.Count - Count), 0);
		return before != _First;
	}
}