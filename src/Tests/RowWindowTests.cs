using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

/// <summary>Which rows of a long list are in the page.</summary>
public sealed class RowWindowTests
{
	private const int Row = RowWindow.RowHeight;

	private static RowWindow Of(int count, int lines = 0)
	{
		var window = new RowWindow { Height = 800.0 };
		window.Measure([..Enumerable.Repeat(lines, count)]);
		return window;
	}

	// The rows in the page and the room for the others are always as high as all rows.
	private static void AssertWhole(RowWindow window, int count, int height = Row) =>
		Assert.Equal(count * height, window.Above + (window.End - window.First) * height + window.Below);

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(RowWindow.AllRows)]
	public void Short_list_is_there_as_a_whole(int count)
	{
		var window = Of(count);
		Assert.False(window.Scroll(500.0));
		Assert.Equal((0, count, 0, 0), (window.First, window.End, window.Above, window.Below));
	}

	[Theory]
	[InlineData(0.0)]
	[InlineData(150.0)]
	[InlineData(5000.0)]
	[InlineData(1e9)]
	public void Scrolled_list_has_what_is_on_screen(double top)
	{
		var window = Of(500);
		window.Scroll(top);
		var seen = Math.Min(top, 500 * Row - 800.0);
		Assert.True(window.Above <= seen);
		Assert.True(500 * Row - window.Below >= seen + 800.0);
		Assert.True(window.End - window.First < 60);
		AssertWhole(window, 500);
	}

	[Fact]
	public void Small_steps_change_nothing_until_they_add_up()
	{
		var window = Of(500);
		window.Scroll(5000.0);
		Assert.False(window.Scroll(5100.0));
		Assert.True(window.Scroll(5200.0));
	}

	[Theory]
	[InlineData(0, 400)]
	[InlineData(499, 0)]
	[InlineData(250, 499)]
	public void Row_that_is_shown_has_a_screen_of_others_around_it(int from, int to)
	{
		var window = Of(500);
		window.Show(from);
		window.Show(to);
		Assert.InRange(to, window.First, window.End - 1);
		var (top, bottom) = (to * Row, (to + 1) * Row);
		Assert.True(to < from ? 500 * Row - window.Below >= Math.Min(top + 800, 500 * Row) : window.Above <= Math.Max(bottom - 800, 0));
		AssertWhole(window, 500);
	}

	[Fact]
	public void Fewer_rows_end_where_the_list_ends()
	{
		var window = Of(2000);
		window.Scroll(40_000.0);
		window.Measure([..Enumerable.Repeat(1, 150)]);
		Assert.Equal(150, window.End);
		AssertWhole(window, 150, Row + RowWindow.LineHeight);
		window.Measure([]);
		Assert.Equal((0, 0), (window.First, window.End));
	}

	[Fact]
	public void No_row_is_nothing_to_show()
	{
		var window = Of(500);
		window.Show(-1);
		window.Show(500);
		Assert.Equal(0, window.First);
	}
}
