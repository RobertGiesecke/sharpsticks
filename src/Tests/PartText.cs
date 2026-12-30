using System.Collections.Concurrent;
using System.Text;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>
/// Turns steps and sweeps of something open that a test writes as JSON into the messages of a page, and their answers into
/// JSON, with the names of the inputs from the answer to <c>open</c>.
/// </summary>
internal sealed class PartText : IPartAsker
{
	private readonly BlockingCollection<string> _Answers = [];
	private readonly Dictionary<long, ImmutableArray<string>> _Names = [];

	/// <summary>For a session whose <see cref="EditorSession.Parts"/> is one of these.</summary>
	/// <returns>The answer. Empty if the session gives it later: then it goes through <see cref="Learn"/>.</returns>
	public static string Handle(EditorSession session, string request)
	{
		if (session.Parts is not PartText parts)
		{
			return session.Handle(request);
		}

		using var document = JsonDocument.Parse(request);
		if (Question(document.RootElement, parts) is not { } question)
		{
			return parts.Learn(session.Handle(request));
		}

		Assert.True(session.HandlePart(question));
		Assert.True(parts._Answers.TryTake(out var answer, Patience.Limit), "There was no answer.");
		return answer!;
	}

	/// <summary>Takes over the names of inputs.</summary>
	public string Learn(string reply)
	{
		if (reply.Length > 0)
		{
			using var document = JsonDocument.Parse(reply);
			if (document.RootElement.TryGetProperty("inputs", out var names) && document.RootElement.TryGetProperty("instance", out var instance))
			{
				_Names[instance.GetInt64()] = [..names.EnumerateArray().Select(static name => name.GetString()!)];
			}
		}

		return reply;
	}

	private static byte[]? Question(JsonElement request, PartText parts)
	{
		var type = request.GetProperty("type").GetString()!.Split('.');
		SimulatedKind? kind = type[0] switch { "modifier" => SimulatedKind.Modifier, "source" => SimulatedKind.Source, "action" => SimulatedKind.Action, _ => null };
		if (kind is not { } part || type is not [_, "step" or "sweep"])
		{
			return null;
		}

		var instance = request.GetProperty("instance").GetInt64();
		var header = new PartHeader(PartMessageKind.Step, part, (uint)instance, request.GetProperty("id").GetUInt32());
		if (type[1] == "sweep")
		{
			var sweep = request.GetProperty("sweep");
			return PartMessage.Sweep(header with { Kind = PartMessageKind.Sweep }, sweep.GetProperty("from").GetDouble(), sweep.GetProperty("to").GetDouble(), sweep.GetProperty("points").GetInt32());
		}

		var inputs = new SimulatedInputs { Run = request.TryGetProperty("run", out var run) && run.GetBoolean() };
		if (request.TryGetProperty("inputs", out var moved))
		{
			inputs = inputs with
			{
				Value = moved.TryGetProperty("value", out var value) ? value.GetDouble() : null,
				Settings = moved.TryGetProperty("settings", out var settings)
					? settings.EnumerateObject().ToImmutableSortedDictionary(static setting => setting.Name, static setting => setting.Value.ValueKind switch
					{
						JsonValueKind.True => 1.0,
						JsonValueKind.False => 0.0,
						_ => setting.Value.GetDouble(),
					})
					: inputs.Settings,
			};
		}

		return PartMessage.Step(header, inputs, request.TryGetProperty("elapsedMs", out var elapsed) ? elapsed.GetDouble() : 4.0, parts._Names.GetValueOrDefault(instance, []));
	}

	void IPartAsker.Refused(uint question, Exception reason) => _Answers.Add(EditorSession.Refusal(question, reason));

	void IPartAsker.Answered(ReadOnlySpan<byte> answer, uint instance, uint question)
	{
		Assert.True(PartHeader.TryRead(answer, out var header));
		using var stream = new MemoryStream();
		using (var json = new Utf8JsonWriter(stream))
		{
			json.WriteStartObject();
			json.WriteString("type", "reply");
			json.WriteNumber("id", question);
			if (header.Kind == PartMessageKind.Swept)
			{
				json.WriteStartArray("outputs");
				foreach (var output in PartMessage.ReadSwept(answer))
				{
					Number(json, output);
				}

				json.WriteEndArray();
			}
			else
			{
				var step = PartMessage.ReadStepped(answer);
				if (header.Part == SimulatedKind.Action)
				{
					json.WriteBoolean("running", step.IsRunning);
					json.WritePropertyName("waitMs");
					Number(json, step.WaitMs);
					json.WritePropertyName("sent");
					MacroActionJson.ToElement(step.Sent).WriteTo(json);
				}
				else
				{
					json.WritePropertyName("output");
					Number(json, step.Output);
					if (header.Part == SimulatedKind.Modifier)
					{
						json.WritePropertyName("blend");
						Number(json, step.Blend);
					}
				}
			}

			json.WriteEndObject();
		}

		_Answers.Add(Encoding.UTF8.GetString(stream.ToArray()));
	}

	private static void Number(Utf8JsonWriter json, double? number)
	{
		if (number is { } value && double.IsFinite(value))
		{
			json.WriteNumberValue(value);
		}
		else
		{
			json.WriteNullValue();
		}
	}
}
