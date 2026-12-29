using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What a blended curve does without its lever: the lever's device is pulled out, or lacks the axis.</summary>
public sealed class LostLeverTests
{
	private const string Min = """{ "kind": "min" }""";
	private const string Max = """{ "kind": "max" }""";
	private const string Center = """{ "kind": "center" }""";
	private const string Raw = ", \"base\": \"raw\"";
	private const string Unsigned = ", \"mode\": \"unsigned\"";
	private const string Invert = ", \"invert\": true";

	private const double Input = 0.8;

	/// <summary>X of the stick, blended by an axis of another device. The precision curve gives 0, so what is left of the input tells the blend.</summary>
	private static LoadedProfile Profile(string axis, string? neutral, string source, string blend = "", string another = "") =>
		Load(Json(
			$$"""
			{ "kind": "axis", "id": "roll", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" },
			  "target": { "output": "vjoy", "axis": "x" },
			  "modifier": { "kind": "blended"{{blend}}, "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0 },
			    "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "{{axis}}"{{source}} } }{{another}} ] } }
			""").Replace("\"devices\": {",
			$$"""
			"devices": { "left": { "name": "Left stick"{{(neutral is null ? "" : $$""", "axes": { "{{axis}}": { "neutral": {{neutral}} } }""")}},
			  "identities": { "windows": { "productName": "Left", "productGuid": "00000002-0000-0000-0000-504944564944" } } },
			"""));

	/// <summary>The blend, from 0 for the normal curve to 1 for the precision curve, with the lever at both ends and then without it.</summary>
	private static (double Low, double High, double Without) Blends(LoadedProfile profile, Axis axis, double? lacking)
	{
		using var fakes = new FakeDeviceManager();
		var ids = DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows);
		var stick = fakes.AddInputDevice("Stick", ids["stick"]).AddAxis(Axis.X).Build();
		var left = new FakeJoystickDevice(ids["left"], "Left", lacking is null ? [axis] : []) { ReadsTravel = true };
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).Build();
		var compiled = ProfileCompiler.Compile(profile, ids);
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = [stick, left], InputSynthesizer = new FakeInputSynthesizer(),
			MainLayer = compiled.MainLayer, Layers = compiled.Layers, Routes = compiled.Routes,
		});
		stick.SetAxisValue(Axis.X, Input);
		var low = At(-1);
		var high = At(1);
		if (lacking is { } reads)
		{
			return (low, high, At(reads));
		}

		runtime.SetDevice(ids["left"], null);
		return (low, high, Blend());

		double At(double travel)
		{
			left.SetAxisValue(axis, travel);
			return Blend();
		}

		double Blend()
		{
			runtime.ProcessWithDefaultFrameTime();
			return Math.Round(1 - output.GetAxisValue(Axis.X) / Input, 6);
		}
	}

	/// <param name="axis">The lever.</param>
	/// <param name="neutral">Where the profile says that it rests. Null: it doesn't say.</param>
	/// <param name="source">What the blend says about how it is read.</param>
	/// <param name="low">The blend with the lever at the start of its travel.</param>
	/// <param name="high">The blend with it at the end.</param>
	/// <param name="without">The blend without it, which is that of a lever that was let go.</param>
	[Theory]
	// It rests at an end, and the blend starts from there or is told to.
	[InlineData("z", Min, "", 0.0, 1.0, 0.0)]
	[InlineData("z", Max, "", 1.0, 0.0, 0.0)]
	[InlineData("z", Min, Raw + Unsigned, 0.0, 1.0, 0.0)]
	[InlineData("z", Max, Raw + Unsigned + Invert, 1.0, 0.0, 0.0)]
	// It is engaged where it rests, because the blend reads it the other way round. Let go, it asks for the precision curve.
	[InlineData("z", Min, Raw + Invert, 1.0, 0.0, 1.0)]
	[InlineData("z", Min, Raw + Unsigned + Invert, 1.0, 0.0, 1.0)]
	[InlineData("z", Max, Raw, 0.0, 1.0, 1.0)]
	[InlineData("z", Max, Raw + Unsigned, 0.0, 1.0, 1.0)]
	// It rests in the middle: half way, if the blend counts the whole travel.
	[InlineData("z", Center, "", 0.0, 1.0, 0.0)]
	[InlineData("z", Center, Unsigned, 0.0, 1.0, 0.5)]
	// Nobody has said where it rests. A slider is then taken to rest at the start of its travel and every other axis in
	// the middle, see AxisBinding.Neutral. That is a guess, so these can be wrong for the real lever.
	[InlineData("slider1", null, "", 0.0, 1.0, 0.0)]
	[InlineData("slider1", null, Unsigned, 0.0, 1.0, 0.0)]
	[InlineData("slider1", null, Invert, 1.0, 0.0, 1.0)]
	[InlineData("slider1", null, Unsigned + Invert, 1.0, 0.0, 1.0)]
	[InlineData("z", null, "", 0.0, 1.0, 0.0)]
	[InlineData("z", null, Invert, 1.0, 0.0, 0.0)]
	[InlineData("z", null, Unsigned, 0.0, 1.0, 0.5)]
	[InlineData("z", null, Unsigned + Invert, 1.0, 0.0, 0.5)]
	public void WithoutItsLever_ABlendIsAsIfTheLeverWereLetGo(string axis, string? neutral, string source, double low, double high, double without)
	{
		var lever = Enum.Parse<Axis>(axis, ignoreCase: true);
		var profile = Profile(axis, neutral, source);

		// The device goes while the lever is pulled.
		Assert.Equal((low, high, without), Blends(profile, lever, null));
		// The device is there but has no such axis. Windows reads that as the start of the travel and Linux as the middle.
		Assert.Equal((without, without, without), Blends(profile, lever, -1));
		Assert.Equal((without, without, without), Blends(profile, lever, 0));
		// The page works it out for itself while the profile isn't running.
		Assert.Equal(without, PageBlend(profile));
	}

	/// <summary>The blend that the page shows for a lever that it can't read.</summary>
	private static double PageBlend(LoadedProfile profile)
	{
		var document = profile.Document;
		var blend = (BlendedCurveDto)((AxisRouteDto)document.Routes!.Value.Single(static route => route.Id == "roll")).Modifier!;
		var simulated = BlendSimulation.For(document, blend, null)!;
		var lever = BlendLever.AtRest(document, blend, null);
		var output = simulated.Move(Input, lever);

		// The number beside the slider, the one it falls back to and the curve in the graph.
		Assert.Equal(simulated.Share!.Value, DetailsShape.Of(document, blend)!.Share(document, lever)!.Value, 6);
		Assert.Equal(simulated.Share!.Value, 1 - output / Input, 6);
		return Math.Round(simulated.Share!.Value, 6);
	}

	private const string Shaped = ", \"factorLow\": 0.2, \"factorHigh\": 0.9, \"factorCurve\": { \"kind\": \"curve\", \"exponent\": 2 }";

	/// <summary>The same for blends that the page can't take one lever from, or that shape what the lever says.</summary>
	[Theory]
	[InlineData("z", Center, Unsigned, Shaped, "", 0.375)]
	[InlineData("z", Min, Raw + Invert, Shaped, "", 0.9)]
	[InlineData("z", Min, "", Shaped, "", 0.2)]
	[InlineData("z", """{ "kind": "value", "value": 0.5 }""", "", "", "", 0.5)]
	// Another lever beside it, at rest in the middle and read from 0 to 1. The one that is engaged furthest counts.
	[InlineData("z", Min, "", "", """, { "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "y", "mode": "unsigned" } }""", 0.5)]
	[InlineData("z", Min, Raw + Invert, "", """, { "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "y", "mode": "unsigned" } }""", 1.0)]
	public void ThePageShows_WhatTheRuntimeMakesOfALostLever(string axis, string neutral, string source, string blend, string another, double without)
	{
		var profile = Profile(axis, neutral, source, blend, another);

		Assert.Equal(without, Blends(profile, Enum.Parse<Axis>(axis, ignoreCase: true), null).Without);
		Assert.Equal(without, PageBlend(profile));
	}

	/// <summary>What a stateful blend holds goes with the lever, as when it is let go.</summary>
	[Fact]
	public void AStatefulBlend_HoldsNothingAfterTheLeverIsGone() =>
		Assert.Equal(0.0, Blends(Profile("z", Min, "", ", \"stateful\": true"), Axis.Z, null).Without);
}
