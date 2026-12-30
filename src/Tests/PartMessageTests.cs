using System.Buffers.Binary;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Steps and sweeps of something open, as they go from the page to the program and back.</summary>
public sealed class PartMessageTests
{
	private static readonly PartHeader _Step = new(PartMessageKind.Step, SimulatedKind.Action, 7, uint.MaxValue);
	private static readonly ImmutableArray<string> _Names = ["reset", "factors.0", "mouse"];

	private static byte[] Answer(byte[] question, Func<SimulatedInputs, double, SimulatedStep>? step = null, Func<double, double, int, ImmutableArray<double>>? sweep = null)
	{
		var writer = new PartAnswerWriter();
		writer.Answer(question, _Names, step ?? ((_, _) => throw new InvalidOperationException()), sweep);
		return writer.Written.ToArray();
	}

	[Fact]
	public void AStep_ArrivesAsItWasAsked()
	{
		var settings = ImmutableSortedDictionary<string, double>.Empty.Add("factors[0]", 1).Add("mouse", -0.12345);
		(SimulatedInputs, double)? asked = null;

		Answer(PartMessage.Step(_Step, new() { Value = -1, Run = true, Settings = settings }, 25.5, _Names), (inputs, elapsedMs) =>
		{
			asked = (inputs, elapsedMs);
			return default;
		});

		var (inputs, elapsed) = asked!.Value;
		Assert.Equal((-1.0, true, 25.5), (inputs.Value, inputs.Run, elapsed));
		Assert.Equal([new("factors.0", 1), new("mouse", -0.12345)], inputs.Settings);
		Answer(PartMessage.Step(_Step, new(), 0, _Names), (nothing, _) =>
		{
			Assert.Equal((null, false, 0), (nothing.Value, nothing.Run, nothing.Settings.Count));
			return default;
		});
	}

	/// <summary>The user's code can return anything.</summary>
	[Theory]
	[InlineData(0.25, null, false, null)]
	[InlineData(double.NaN, 1.0, true, null)]
	[InlineData(double.PositiveInfinity, double.NaN, true, 12.5)]
	public void WhatAStepGives_ArrivesAsItIs(double output, double? blend, bool isRunning, double? waitMs)
	{
		ImmutableArray<MacroActionDto> sent = isRunning ? [new PressDto { Output = "vjoy", Button = 3 }] : [];

		var answer = Answer(PartMessage.Step(_Step, new(), 4, _Names), (_, _) => new(output, blend) { IsRunning = isRunning, WaitMs = waitMs, Sent = sent });

		Assert.True(PartHeader.TryRead(answer, out var header));
		Assert.Equal(_Step with { Kind = PartMessageKind.Stepped }, header);
		var step = PartMessage.ReadStepped(answer);
		Assert.Equal((output, blend, isRunning, waitMs), (step.Output, step.Blend, step.IsRunning, step.WaitMs));
		Assert.Equal(sent, step.Sent);
	}

	[Fact]
	public void ASweep_ArrivesAsItWasAsked_WithEveryPoint()
	{
		var answer = Answer(PartMessage.Sweep(_Step with { Kind = PartMessageKind.Sweep }, -0.5, 1, 3), sweep: (from, to, points) => [from, to, points, double.NaN]);

		Assert.Equal([-0.5, 1, 3, double.NaN], PartMessage.ReadSwept(answer));
	}

	[Fact]
	public void OnlyTheNumbersOfAMessage_AreWrittenAnew()
	{
		var message = PartMessage.Step(_Step, new() { Value = 0.5 }, 4, _Names);
		var other = message.ToArray();

		PartHeader.Renumber(other, 1, 2);

		Assert.True(PartHeader.TryRead(other, out var header));
		Assert.Equal(_Step with { Instance = 1, Question = 2 }, header);
		Assert.Equal(message[PartHeader.Size..], other[PartHeader.Size..]);
	}

	[Theory]
	[InlineData(1, -1.0, "request.invalid")]
	[InlineData(1, 60_001.0, "request.invalid")]
	[InlineData(1, double.NaN, "request.invalid")]
	[InlineData(9, 1.5, "request.invalid")]
	[InlineData(9, double.NaN, "request.invalid")]
	public void NumbersThatAreNotPossible_AreRefused(int at, double number, string code)
	{
		var message = PartMessage.Step(_Step, new() { Value = 0 }, 4, _Names);
		BinaryPrimitives.WriteDoubleLittleEndian(message.AsSpan(PartHeader.Size + at), number);

		Assert.Equal(code, Refused(message));
	}

	[Fact]
	public void WhatDoesNotFit_IsRefused()
	{
		var step = PartMessage.Step(_Step, new() { Settings = ImmutableSortedDictionary<string, double>.Empty.Add("mouse", 1) }, 4, _Names);
		var sweep = PartMessage.Sweep(_Step with { Kind = PartMessageKind.Sweep }, -1, 1, 2);
		foreach (var message in new[] { step, sweep })
		{
			for (var length = 0; length < message.Length; length++)
			{
				Assert.Equal("request.invalid", Refused(message[..length]));
			}

			Assert.Equal("request.invalid", Refused([..message, 0]));
		}

		Assert.Equal("request.invalid", Refused(PartMessage.Sweep(_Step with { Kind = PartMessageKind.Sweep }, -1, 1, 1)));
		Assert.Equal("request.invalid", Refused(PartMessage.Sweep(_Step with { Kind = PartMessageKind.Sweep }, -2, 1, 5)));
		Assert.Equal("input.unknown", Refused(PartMessage.Step(_Step, new() { Settings = ImmutableSortedDictionary<string, double>.Empty.Add("other", 1) }, 4, _Names)));
		Assert.Equal("request.invalid", Refused(PartMessage.Step(_Step, new() { Settings = ImmutableSortedDictionary<string, double>.Empty.Add("mouse", double.NaN) }, 4, _Names)));
		// Live values, and an answer.
		Assert.False(PartHeader.TryRead([1, ..step[1..]], out _));
		Assert.Equal("request.invalid", Refused([(byte)PartMessageKind.Stepped, ..step[1..]]));
	}

	private static string Refused(byte[] question) =>
		Assert.Throws<ProfileException>(() => Answer(question, sweep: static (_, _, _) => throw new InvalidOperationException())).Problems[0].Code;

	/// <summary>Both ends name an input by its place in this list.</summary>
	[Fact]
	public void TheInputsOfAPart_AreFoundInAllOfItsSettings()
	{
		var profile = ProfileTestData.Load(ProfileTestData.Json(ProfileTestData.AxisRoute()));
		var modifier = JsonSerializer.Deserialize(
			"""
			{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "ref", "curve": "shared" }, "factors": [
			  { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ] }
			""", ProfileJsonContext.Default.ModifierDto)!;
		profile = LoadedProfile.FromDocument(profile.Document with
		{
			Devices = profile.Devices,
			Curves = ImmutableSortedDictionary<string, ModifierDto>.Empty.Add("shared", JsonSerializer.Deserialize("""{ "kind": "curve", "max": 0.5 }""", ProfileJsonContext.Default.ModifierDto)!),
		});

		using var part = SimulatedPart.Open(ModifierSimulator.Prepare(profile, modifier));

		Assert.Equal(["factors.0", "factors.0.source"], part.Inputs);
		foreach (var name in part.Inputs)
		{
			part.Step(new() { Settings = ImmutableSortedDictionary<string, double>.Empty.Add(name, 0.5) }, 4);
		}
	}
}
