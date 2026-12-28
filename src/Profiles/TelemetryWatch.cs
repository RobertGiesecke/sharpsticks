using System.Buffers;
using System.Text;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>What the tray app wants from a running profile. Without routes and controls, nothing.</summary>
public sealed record TelemetryWatch
{
	public const int MaxHzLimit = 240;

	private const string TypeName = "telemetry.watch";

	public ImmutableArray<string> Routes { get; init; } = [];
	public int MaxHz { get; init; } = 60;

	/// <summary>Also every axis and button of the profile's devices, whether a route uses it or not.</summary>
	public bool Controls { get; init; }

	/// <summary>The revision of the profile that runs. The profile only repeats it.</summary>
	public int Revision { get; init; }

	/// <summary>One line of JSON, plain ASCII.</summary>
	public string ToLine()
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			json.WriteString("type", TypeName);
			json.WriteStartArray("routes");
			foreach (var route in Routes)
			{
				json.WriteStringValue(route);
			}

			json.WriteEndArray();
			json.WriteNumber("maxHz", MaxHz);
			json.WriteNumber("revision", Revision);
			json.WriteBoolean("controls", Controls);
			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}

	/// <summary>Null for every other line.</summary>
	public static TelemetryWatch? FromLine(string line)
	{
		try
		{
			using var document = JsonDocument.Parse(line);
			var root = document.RootElement;
			return root.ValueKind == JsonValueKind.Object
			       && root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.ValueEquals(TypeName)
			       && root.TryGetProperty("routes", out var routes) && routes.ValueKind == JsonValueKind.Array
			       && routes.EnumerateArray().All(static route => route.ValueKind == JsonValueKind.String)
			       && root.TryGetProperty("maxHz", out var maxHz) && maxHz.ValueKind == JsonValueKind.Number && maxHz.TryGetInt32(out var hz)
			       && root.TryGetProperty("revision", out var revision) && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt32(out var number)
				? new()
				{
					Routes = [..routes.EnumerateArray().Select(static route => route.GetString()!)],
					MaxHz = Math.Clamp(hz, 1, MaxHzLimit),
					Revision = number,
					Controls = root.TryGetProperty("controls", out var controls) && controls.ValueKind == JsonValueKind.True,
				}
				: null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	/// <summary>
	/// Whether a line from the profile's process is for the editor. Those are protocol messages already
	/// and start with their type, so nobody has to parse them on the way.
	/// </summary>
	public static bool IsForEditor(string line) => line.StartsWith("{\"type\":", StringComparison.Ordinal);
}
