using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SharpSticks.ProfileEditor;

/// <summary>One thing that was said.</summary>
/// <param name="Number">Counts all that were ever said, so that a line stays the same one when older ones are gone.</param>
/// <param name="Source">The profile. Null for SharpSticks itself.</param>
/// <param name="Times">How often it was said in a row.</param>
public sealed record LogLine(long Number, DateTimeOffset At, string? Source, string Text, int Times);

/// <summary>The log as the app sends it, and as text.</summary>
public static class LogLines
{
	public static ImmutableArray<LogLine> Read(JsonElement reply)
	{
		var number = reply.GetProperty("dropped").GetInt64();
		return
		[
			..reply.GetProperty("entries").EnumerateArray().Select(entry => new LogLine(number++, entry.GetProperty("at").GetDateTimeOffset(),
				entry.TryGetProperty("source", out var source) ? source.GetString() : null, entry.GetProperty("text").GetString()!,
				entry.TryGetProperty("times", out var times) ? times.GetInt32() : 1)),
		];
	}

	/// <summary>Only the time for one of today, and the day before it for an older one.</summary>
	public static string Time(DateTimeOffset at, DateTimeOffset now)
	{
		var local = at.ToOffset(now.Offset);
		return local.ToString(local.Date == now.Date ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
	}

	/// <summary>For a message to somebody who helps: the oldest first, each with its day.</summary>
	public static string Whole(ImmutableArray<LogLine> lines, long dropped)
	{
		var text = new StringBuilder();
		if (dropped > 0)
		{
			text.Append(CultureInfo.InvariantCulture, $"({dropped} older lines are gone)\n");
		}

		foreach (var line in lines)
		{
			text.Append(CultureInfo.InvariantCulture, $"{line.At.ToLocalTime():yyyy-MM-dd HH:mm:ss} {line.Source ?? "SharpSticks"}: {line.Text}");
			if (line.Times > 1)
			{
				text.Append(CultureInfo.InvariantCulture, $" ({line.Times} times)");
			}

			text.Append('\n');
		}

		return text.ToString();
	}
}