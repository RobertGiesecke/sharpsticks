using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>What "Hold to test" shows at an output with values of its own: the output as the editor has it, applied or not, and a value.</summary>
public sealed record OutputTest
{
	/// <summary>Its rules don't count, so they are left out.</summary>
	public required ValueOutputDto Output { get; init; }

	public required JsonNode Value { get; init; }

	/// <summary>In one line.</summary>
	public string ToJson() => JsonSerializer.Serialize(this, OutputTestJsonContext.Default.OutputTest);

	/// <summary>Null for something else.</summary>
	public static OutputTest? FromJson(string json)
	{
		try
		{
			return JsonSerializer.Deserialize(json, OutputTestJsonContext.Default.OutputTest) is { Output: { Type: not null, Values: not null }, Value: not null } test ? test : null;
		}
		catch (JsonException)
		{
			return null;
		}
	}
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase, WriteIndented = false,
	DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
[System.Text.Json.Serialization.JsonSerializable(typeof(OutputTest))]
internal sealed partial class OutputTestJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
