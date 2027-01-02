using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// A name with what belongs to it behind it, as in "Trigger, held longer". Where both don't fit in one line, the name keeps it, and the
/// rest goes below it, small and gray. Both places are in the page, and which one is seen depends on the room, see names.css.
/// </summary>
/// <param name="Name">"Trigger".</param>
/// <param name="Between">", ", which is only there in one line.</param>
/// <param name="Way">"held longer".</param>
/// <param name="Width">How wide it is in one line, in pixels.</param>
public sealed record NameWay(string Name, string Between, string Way, double Width)
{
	/// <summary>On the element that <see cref="Behind"/> is in, and on the one around <see cref="Inside"/>. Its own width decides.</summary>
	public const string Room = "way-room";

	// The browser rounds, and the letters that a filter has found are a little bolder.
	private const double Slack = 3.0;

	// Before what is small and gray also in one line.
	private const double Gap = 8.0;

	/// <summary>It is small and gray also in one line.</summary>
	public bool IsSmall { get; private init; }

	/// <summary>The width as a style, for <see cref="Room"/>.</summary>
	public string Style { get; } = string.Create(CultureInfo.InvariantCulture, $"--whole:{Math.Ceiling(Width + Slack)}px");

	/// <summary>Null if the text doesn't end with it.</summary>
	/// <param name="text">The whole text.</param>
	/// <param name="way">How the button in it counts, see <see cref="Endpoint.Way"/>. Null for the usual way.</param>
	public static NameWay? Of(string text, string? way)
	{
		if (way is not { Length: > 0 } || !text.EndsWith(way, StringComparison.Ordinal))
		{
			return null;
		}

		var before = text[..^way.Length];
		var name = before.TrimEnd(' ', ',');
		return name.Length == 0 || name.Length == before.Length ? null : new(name, before[name.Length..], way, TextWidth.Of(text));
	}

	/// <summary>A name of the user's, and what it stands for.</summary>
	public static NameWay With(string name, string about) => new(name, string.Empty, about, TextWidth.Of(name) + Gap + TextWidth.Of(about, TextWidth.Small)) { IsSmall = true };

	/// <summary>In the same line as the name, right behind it.</summary>
	/// <param name="hits">The letters that a filter has found in the whole text.</param>
	public RenderFragment Behind(int[]? hits = null) => builder =>
	{
		builder.OpenElement(0, "span");
		builder.AddAttribute(1, "class", IsSmall ? "way-in d small state-about" : "way-in");
		builder.AddContent(2, ControlsFilter.Marked(Between + Way, ControlsFilter.Part(hits, Name.Length, Name.Length + Between.Length + Way.Length)));
		builder.CloseElement();
	};

	/// <summary>Below the name, in the same element.</summary>
	/// <param name="hits">See <see cref="Behind"/>.</param>
	/// <param name="more">Another class.</param>
	public RenderFragment Inside(int[]? hits = null, string? more = null) => builder =>
	{
		builder.OpenElement(0, "span");
		builder.AddAttribute(1, "class", more is null ? "way-below" : $"way-below {more}");
		// It is the same text once more.
		builder.AddAttribute(2, "aria-hidden", "true");
		builder.AddAttribute(3, "title", Way);
		var start = Name.Length + Between.Length;
		builder.AddContent(4, ControlsFilter.Marked(Way, ControlsFilter.Part(hits, start, start + Way.Length)));
		builder.CloseElement();
	};

	/// <summary>A line of its own in the grid of a row. It begins below the name and can go on to the end of the row.</summary>
	/// <param name="hits">See <see cref="Behind"/>.</param>
	/// <param name="more">Another class for the line.</param>
	/// <param name="ofText">Another class for the text.</param>
	public RenderFragment Line(int[]? hits = null, string? more = null, string? ofText = null) => builder =>
	{
		builder.OpenElement(0, "span");
		builder.AddAttribute(1, "class", more is null ? "way-line" : $"way-line {more}");
		builder.AddAttribute(2, "style", Style);
		builder.OpenElement(3, "span");
		builder.AddAttribute(4, "class", Room);
		builder.OpenElement(5, "span");
		builder.AddAttribute(6, "class", "way-space");
		builder.CloseElement();
		builder.AddContent(7, Inside(hits, ofText));
		builder.CloseElement();
		builder.CloseElement();
	};
}
