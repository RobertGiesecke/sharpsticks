using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the preview of a value says: a color or a text.</summary>
/// <param name="Text">Null if it says nothing.</param>
/// <param name="IsKnown">False while the code of the extension is asked.</param>
internal readonly record struct Look(string? Text, bool IsKnown);

/// <summary>How values look, which only the code of their extension knows.</summary>
internal static class Looks
{
	/// <summary>The preview of a value. If nobody knows it yet, it is asked for, and the page is drawn again with the answer.</summary>
	/// <param name="schema">The type that has the value. Null: only what came with <paramref name="setting"/> is known.</param>
	/// <param name="place">See <see cref="CustomPreview"/>.</param>
	public static Look Of(Workspace work, CustomSchema? schema, string place, CustomSettingSchema setting, JsonNode? value)
	{
		if (setting.Preview is null || value is not JsonObject values)
		{
			return new(null, true);
		}

		var look = setting.Previews is not null ? new(setting.Find(values), true)
			: schema is not null && work is { Code: { } code, Custom.Status: CustomBuildStatus.Ok } ? code.Previews.Find(schema, place, values)
			: new Look(null, true);
		return setting.Preview == CustomPreviews.Color && look.Text is { } color && !IsColor(color) ? look with { Text = null } : look;
	}

	/// <summary>
	/// Enough for a strip as wide as the pane, with a tile for each end. None is exactly at a half or a quarter of the way: there, parts with
	/// different steps don't change at the same time, and that would be a stripe of a color that the device only has for a moment.
	/// </summary>
	private const int StepsAlong = 128;

	/// <summary>The previews of what an output shows along an axis, from the low end to the high one. Null while the code of the extension is asked, or if it can't be.</summary>
	public static ImmutableArray<string?>? Along(Workspace work, CustomSchema? schema, JsonNode low, JsonNode high)
	{
		if (schema?.Shown is not { Preview: not null } shown || low is not JsonObject first || high is not JsonObject last)
		{
			return null;
		}

		if (shown.Previews is not null)
		{
			return [..Enumerable.Range(0, StepsAlong).Select(step => shown.Find(AxisValues.Between(shown, first, last, step / (StepsAlong - 1.0))) is { } look && (shown.Preview != CustomPreviews.Color || IsColor(look)) ? look : null)];
		}

		return work is { Code: { } code, Custom.Status: CustomBuildStatus.Ok } ? code.Previews.FindAlong(schema, first, last, StepsAlong) : null;
	}

	/// <summary>What an output shows, in words: what its code calls it, or the parts of it.</summary>
	public static string Said(Workspace work, CustomSchema? schema, JsonNode value) =>
		schema?.Shown is { Preview: CustomPreviews.Text } shown && Of(work, schema, CustomPreview.OfShown, shown, value).Text is { Length: > 0 } text
			? text
			: ValueOutputEdits.Value(work.Document, schema, value);

	/// <summary>It comes from the code of an extension and goes into a style.</summary>
	private static bool IsColor(string text) => text.Length == 7 && text[0] == '#' && !text.AsSpan(1).ContainsAnyExcept("0123456789abcdefABCDEF");
}

/// <summary>Asks for one preview after the other and remembers them.</summary>
/// <param name="ask">Asks the app.</param>
public sealed class PreviewAnswers(Workspace work, Func<GridQuestion, Task<GridAnswer>> ask)
{
	private const int MostKnown = 4096;

	/// <summary>While a slider is dragged, only what is still on the page matters. What is left out is asked for again if the page needs it.</summary>
	private const int MostWaiting = 32;

	private readonly Dictionary<string, ImmutableArray<string?>> _Known = [];
	private readonly List<(string Key, GridQuestion Question)> _Waiting = [];
	private CustomKinds? _Kinds;
	private bool _IsAsking;

	internal Look Find(CustomSchema schema, string place, JsonObject values) =>
		Find($"{schema.Package}\n{schema.Type}\n{place}\n{values.ToJsonString()}", () => new() { Type = schema.Type, Package = schema.Package, Place = place, Values = (JsonObject)values.DeepClone() }) is { } known
			? new(known.FirstOrDefault(), true)
			: new(null, false);

	/// <summary>All of them with one question.</summary>
	internal ImmutableArray<string?>? FindAlong(CustomSchema schema, JsonObject low, JsonObject high, int steps) =>
		Find($"{schema.Package}\n{schema.Type}\n{low.ToJsonString()}\n{high.ToJsonString()}", () => new()
		{
			Type = schema.Type, Package = schema.Package, Place = CustomPreview.OfShown, Values = (JsonObject)low.DeepClone(), HighEnd = (JsonObject)high.DeepClone(), Steps = steps,
		});

	private ImmutableArray<string?>? Find(string key, Func<GridQuestion> make)
	{
		if (!ReferenceEquals(_Kinds, work.Kinds))
		{
			// Other code can say something else.
			_Kinds = work.Kinds;
			_Known.Clear();
			_Waiting.Clear();
		}

		if (_Known.TryGetValue(key, out var texts))
		{
			return texts;
		}

		if (!_Waiting.Exists(waiting => waiting.Key == key))
		{
			if (_Waiting.Count == MostWaiting)
			{
				_Waiting.RemoveAt(0);
			}

			_Waiting.Add((key, make()));
			if (!_IsAsking)
			{
				_ = AskAsync();
			}
		}

		return null;
	}

	private async Task AskAsync()
	{
		_IsAsking = true;
		// This is called while the page is drawn.
		await Task.Yield();
		try
		{
			while (_Waiting is [.., var (key, question)])
			{
				var kinds = _Kinds;
				ImmutableArray<string?> texts = [];
				try
				{
					var answer = await ask(question);
					texts = answer.Texts ?? [..(answer.Colors ?? []).Chunk(4).Select(static color => color is [var blue, var green, var red, > 0] ? $"#{red:X2}{green:X2}{blue:X2}" : null)];
				}
				catch (HostException)
				{
					// It has none then, until there is other code.
				}

				if (!ReferenceEquals(kinds, _Kinds))
				{
					continue;
				}

				_Waiting.RemoveAll(waiting => waiting.Key == key);
				if (_Known.Count >= MostKnown)
				{
					_Known.Clear();
				}

				_Known[key] = texts;
				work.Refresh();
			}
		}
		catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The page says by itself that the connection is gone.
		}
		finally
		{
			_IsAsking = false;
		}
	}
}
