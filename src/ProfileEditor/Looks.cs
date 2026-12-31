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

	private readonly Dictionary<string, string?> _Known = [];
	private readonly List<(string Key, GridQuestion Question)> _Waiting = [];
	private CustomKinds? _Kinds;
	private bool _IsAsking;

	internal Look Find(CustomSchema schema, string place, JsonObject values)
	{
		if (!ReferenceEquals(_Kinds, work.Kinds))
		{
			// Other code can say something else.
			_Kinds = work.Kinds;
			_Known.Clear();
			_Waiting.Clear();
		}

		var key = $"{schema.Package}\n{schema.Type}\n{place}\n{values.ToJsonString()}";
		if (_Known.TryGetValue(key, out var text))
		{
			return new(text, true);
		}

		if (!_Waiting.Exists(waiting => waiting.Key == key))
		{
			if (_Waiting.Count == MostWaiting)
			{
				_Waiting.RemoveAt(0);
			}

			_Waiting.Add((key, new() { Type = schema.Type, Package = schema.Package, Place = place, Values = (JsonObject)values.DeepClone() }));
			if (!_IsAsking)
			{
				_ = AskAsync();
			}
		}

		return new(null, false);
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
				string? text = null;
				try
				{
					var answer = await ask(question);
					text = answer.Texts is [var said, ..] ? said : answer.Colors is [var blue, var green, var red, > 0, ..] ? $"#{red:X2}{green:X2}{blue:X2}" : null;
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

				_Known[key] = text;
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
