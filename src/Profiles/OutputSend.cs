using System.Text.Json;
using System.Text.Json.Serialization;
using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;

namespace SharpSticks.Profiles;

/// <summary>What "Send it in 3 s" presses: one axis, button or direction of a hat of an output of the profile, so that a game can be told what it is for.</summary>
public sealed record OutputSend
{
	/// <summary>More than that is a mistake.</summary>
	public const int MaxTimes = 9;

	/// <summary>The id of the output in the profile.</summary>
	public required string Output { get; init; }

	/// <summary>It goes to both of its ends.</summary>
	public Axis? Axis { get; init; }

	public int? Button { get; init; }

	/// <summary>Together with <see cref="Direction"/>.</summary>
	public int? Hat { get; init; }

	public HatDirection? Direction { get; init; }

	/// <summary>Some games want to see it more than once.</summary>
	public int Times { get; init; } = 1;

	/// <summary>In one line.</summary>
	public string ToJson() => JsonSerializer.Serialize(this, OutputSendJsonContext.Default.OutputSend);

	/// <summary>Null for something else.</summary>
	public static OutputSend? FromJson(string json)
	{
		try
		{
			return JsonSerializer.Deserialize(json, OutputSendJsonContext.Default.OutputSend) is { Output: not null, Times: >= 1 and <= MaxTimes } send && send.IsOne ? send : null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private bool IsOne => (Axis, Button, Hat, Direction) is ({ }, null, null, null) or (null, >= 1, null, null) or (null, null, >= 1, { });

	/// <summary>The same for the runtime, which knows the output by the number of its device.</summary>
	internal SentOutput ToOrder(uint deviceId) => new()
	{
		Control = (Axis, Button, Hat, Direction) switch
		{
			({ } axis, _, _, _) => new OutputAxisBinding(deviceId, axis),
			(_, { } button, _, _) => new OutputButtonBinding(deviceId, button),
			(_, _, { } hat, { } direction) => new OutputHatBinding(deviceId, hat, direction),
			_ => throw new InvalidOperationException("It says nothing that could be sent."),
		},
		Times = Times,
	};
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false, UseStringEnumConverter = true,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(OutputSend))]
internal sealed partial class OutputSendJsonContext : JsonSerializerContext;
