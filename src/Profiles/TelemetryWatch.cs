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

	/// <summary>Also everything that these extensions offer, whether the profile uses it or not. The ids of their packages.</summary>
	public ImmutableArray<string> Extensions { get; init; } = [];

	/// <summary>The revision of the profile that runs. The profile only repeats it.</summary>
	public int Revision { get; init; }

	/// <summary>
	/// Which question this is, over all profiles. The values that answer it repeat it, so that nobody takes them for those of
	/// another one.
	/// </summary>
	public uint Number { get; init; }

	/// <summary>The id of the profile, which it only repeats too.</summary>
	public string Profile { get; init; } = string.Empty;

	/// <summary>Null for the one that runs.</summary>
	public string? Branch { get; init; }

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
			json.WriteNumber("number", Number);
			json.WriteString("profile", Profile);
			if (Branch is not null)
			{
				json.WriteString("branch", Branch);
			}

			json.WriteBoolean("controls", Controls);
			if (!Extensions.IsEmpty)
			{
				json.WriteStartArray("extensions");
				foreach (var extension in Extensions)
				{
					json.WriteStringValue(extension);
				}

				json.WriteEndArray();
			}

			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}

	/// <summary>The extensions that a question names. Empty for one without any.</summary>
	internal static ImmutableArray<string> ReadExtensions(JsonElement question) =>
		question.TryGetProperty("extensions", out var extensions) && extensions.ValueKind == JsonValueKind.Array
			? [..extensions.EnumerateArray().Where(static extension => extension.ValueKind == JsonValueKind.String).Select(static extension => extension.GetString()!).Distinct(ProfileIds.Comparer)]
			: [];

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
			       && root.TryGetProperty("revision", out var revision) && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt32(out var ofProfile)
			       && root.TryGetProperty("number", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetUInt32(out var question)
			       && root.TryGetProperty("profile", out var profile) && profile.ValueKind == JsonValueKind.String
				? new()
				{
					Routes = [..routes.EnumerateArray().Select(static route => route.GetString()!)],
					MaxHz = Math.Clamp(hz, 1, MaxHzLimit),
					Revision = ofProfile,
					Number = question,
					Profile = profile.GetString()!,
					Branch = root.TryGetProperty("branch", out var branch) && branch.ValueKind == JsonValueKind.String ? branch.GetString() : null,
					Controls = root.TryGetProperty("controls", out var controls) && controls.ValueKind == JsonValueKind.True,
					Extensions = ReadExtensions(root),
				}
				: null;
		}
		catch (JsonException)
		{
			return null;
		}
	}
}
