using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The names of the curves that can change while a profile runs, and a profile that is built for it.</summary>
public sealed class CurveTuneTests : IDisposable
{
	private const string Curves =
		"""
		"c-fine": { "kind": "curve", "max": 0.5 },
		"c-blend": { "kind": "blended", "normal": { "kind": "curve", "max": 0.8 }, "precision": { "kind": "ref", "curve": "c-fine" },
		             "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ], "offsetDecayMs": 200 }
		""";

	private static readonly string _Routes = string.Join(",",
		AxisRoute(extra: """, "modifier": { "kind": "ref", "curve": "c-fine" }"""),
		AxisRoute("pitch", source: "y", target: "y", extra: """, "modifier": { "kind": "curve", "exponent": 2 }"""),
		AxisRoute("yaw", source: "z", target: "z", extra: """, "modifier": { "kind": "ref", "curve": "c-blend" }"""),
		AxisRoute("plain", source: "x", target: "rx"),
		AxisRoute("gated", source: "y", target: "ry", extra:
			"""
			, "modifier": { "kind": "whenPressed", "buttons": [ { "kind": "button", "device": "stick", "button": 6 } ], "pressed": { "kind": "curve", "max": 0.5 } }
			"""));

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private readonly FakeOutputDeviceFactory _Outputs = new();
	private readonly LoadedProfile _Profile = Load(Json(_Routes, curves: Curves));

	public CurveTuneTests()
	{
		// The id that DeviceMatching gives the only alias.
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
		_Output = new(1, [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz], 16);
		_Outputs.Register(_Output);
	}

	public void Dispose()
	{
		_Outputs.Dispose();
		_Fakes.Dispose();
	}

	private static Dictionary<string, double> Values(params (string Name, double Value)[] values) =>
		values.ToDictionary(static value => value.Name, static value => value.Value);

	[Theory]
	[InlineData("c-fine", "max", 0.5)]
	[InlineData("route:pitch", "exponent", 2.0)]
	[InlineData("c-blend/normal", "max", 0.8)]
	[InlineData("route:gated/pressed", "max", 0.5)]
	public void Find_GivesTheCurveOfAName(string id, string property, double expected)
	{
		var curve = Assert.IsType<CurveDto>(CurveTunes.Find(_Profile.Document, id));
		Assert.Equal(expected, property == "max" ? curve.Max : curve.Exponent);
	}

	[Fact]
	public void AStepOfAChain_HasItsPlaceAsItsName()
	{
		const string chain = """{ "kind": "chain", "steps": [ { "kind": "curve", "max": 0.5 }, { "kind": "blended", "normal": { "kind": "curve", "max": 0.8 }, "precision": { "kind": "curve" }, "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ] } ] }""";
		var profile = Load(Json(string.Join(",", AxisRoute("own", extra: $$""", "modifier": {{chain}}"""), AxisRoute("other", source: "y", target: "y", extra: """, "modifier": { "kind": "ref", "curve": "c" }""")), curves: $"\"c\": {chain}"));
		foreach (var id in (string[])["route:own", "c"])
		{
			Assert.Equal(0.5, Assert.IsType<CurveDto>(CurveTunes.Find(profile.Document, id + "/step0")).Max);
			Assert.IsType<BlendedCurveDto>(CurveTunes.Find(profile.Document, id + "/step1"));
			Assert.Equal(0.8, Assert.IsType<CurveDto>(CurveTunes.Find(profile.Document, id + "/step1/normal")).Max);
			Assert.All((string[])["", "/step2", "/step-1", "/step", "/1", "/normal"], other => Assert.Null(CurveTunes.Find(profile.Document, id + other)));
		}

		using var running = ProfileRuntime.Build(profile, _Fakes.InputDeviceFactory, _Outputs, settings: new() { EnableLiveTuning = true });
		_Stick.SetAxisValue(Axis.X, 1);
		_Stick.SetAxisValue(Axis.Y, 1);
		_Stick.SetAxisValue(Axis.Z, 0);
		running.ProcessFrame();
		Assert.Equal((0.4, 0.4), (Math.Round(_Output.GetAxisValue(Axis.X), 9), Math.Round(_Output.GetAxisValue(Axis.Y), 9)));

		Assert.True(running.TryTune("route:own/step0", Values(("max", 1))));
		Assert.True(running.TryTune("c/step1/normal", Values(("max", 0.2))));
		running.ProcessFrame();
		Assert.Equal((0.8, 0.1), (Math.Round(_Output.GetAxisValue(Axis.X), 9), Math.Round(_Output.GetAxisValue(Axis.Y), 9)));
	}

	[Theory]
	// A reference has the name of what it refers to.
	[InlineData("route:roll")]
	[InlineData("c-blend/precision")]
	// No modifier at all, another kind of modifier, and nothing.
	[InlineData("route:plain")]
	[InlineData("route:gated")]
	[InlineData("route:none")]
	[InlineData("c-none")]
	[InlineData("c-fine/normal")]
	public void Find_KnowsNoOtherNames(string id) => Assert.Null(CurveTunes.Find(_Profile.Document, id));

	[Fact]
	public void Find_GivesABlendedCurve() => Assert.IsType<BlendedCurveDto>(CurveTunes.Find(_Profile.Document, "c-blend"));

	[Fact]
	public void With_ChangesOnlyWhatIsNamed()
	{
		var curve = CurveTunes.Find(_Profile.Document, "c-fine")!;

		var changed = Assert.IsType<CurveDto>(CurveTunes.With(curve, Values(("exponent", 2), ("saturation", 0.9)), out _));

		Assert.Equal(new CurveDto { Max = 0.5, Exponent = 2, Saturation = 0.9 }, changed);
	}

	[Theory]
	[InlineData("c-fine", "factorLow", 0.2, "curve.value")]
	[InlineData("c-fine", "exponent", 0.0, "curve.value")]
	[InlineData("c-fine", "saturation", 0.0, "curve.value")]
	[InlineData("c-fine", "linearShare", 1.5, "curve.value")]
	[InlineData("c-fine", "max", double.NaN, "curve.value")]
	[InlineData("c-blend", "max", 0.2, "curve.value")]
	[InlineData("c-blend", "offsetDecayMs", -1.0, "curve.value")]
	// Whether the curve needs time to pass is decided when the profile is built.
	[InlineData("c-blend", "offsetDecayMs", 0.0, "curve.needsApply")]
	[InlineData("c-blend", "leverSmoothingMs", 50.0, "curve.needsApply")]
	public void With_Refuses(string id, string name, double value, string code)
	{
		Assert.Null(CurveTunes.With(CurveTunes.Find(_Profile.Document, id)!, Values((name, value)), out var refusal));
		Assert.Equal(code, refusal.Code);
	}

	[Fact]
	public void With_TakesTimesThatStayOnOrOff()
	{
		var blend = CurveTunes.Find(_Profile.Document, "c-blend")!;

		var changed = Assert.IsType<BlendedCurveDto>(CurveTunes.With(blend, Values(("offsetDecayMs", 500), ("leverSmoothingMs", 0), ("factorHigh", 0.9)), out _));

		Assert.Equal((500, 0, 0.9), (changed.OffsetDecayMs, changed.LeverSmoothingMs, changed.FactorHigh));
	}

	private ProfileRuntime<FakeJoystickDevice, FakeOutputDevice> Build(bool isTunable) =>
		ProfileRuntime.Build(_Profile, _Fakes.InputDeviceFactory, _Outputs, settings: new() { EnableLiveTuning = isTunable });

	[Fact]
	public void AProfileBuiltForIt_TakesNewNumbers_ForEveryNameOfACurve()
	{
		using var profile = Build(isTunable: true);
		Assert.True(profile.IsTunable);
		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Y, 0.5);
		_Stick.PressButton(6);
		profile.ProcessFrame();
		Assert.Equal((0.4, 0.25, 0.25), (_Output.GetAxisValue(Axis.X), _Output.GetAxisValue(Axis.Y), _Output.GetAxisValue(Axis.Ry)));

		Assert.True(profile.TryTune("c-fine", Values(("max", 1))));
		Assert.True(profile.TryTune("route:pitch", Values(("exponent", 1))));
		Assert.True(profile.TryTune("route:gated/pressed", Values(("max", 0.2))));
		profile.ProcessFrame();

		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), 1e-9);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Y), 1e-9);
		Assert.Equal(0.1, _Output.GetAxisValue(Axis.Ry), 1e-9);
		// The route that says nothing about a curve stays as it is.
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.Rx), 1e-9);
	}

	[Fact]
	public void LaterNumbers_AddToEarlierOnes()
	{
		using var profile = Build(isTunable: true);
		_Stick.SetAxisValue(Axis.Y, 0.5);

		Assert.True(profile.TryTune("route:pitch", Values(("max", 0.5))));
		Assert.True(profile.TryTune("route:pitch", Values(("exponent", 1))));
		profile.ProcessFrame();

		Assert.Equal(0.25, _Output.GetAxisValue(Axis.Y), 1e-9);
	}

	[Fact]
	public void TryTune_Refuses()
	{
		using var profile = Build(isTunable: true);

		Assert.False(profile.TryTune("c-none", Values(("max", 1))));
		Assert.False(profile.TryTune("route:roll", Values(("max", 1))));
		Assert.False(profile.TryTune("c-fine", Values(("saturation", 0))));
		Assert.False(profile.TryTune("c-blend", Values(("offsetDecayMs", 0))));
		Assert.True(profile.TryTune("c-blend", Values(("offsetDecayMs", 100), ("factorHigh", 0.9))));
	}

	[Fact]
	public void AProfileThatIsNotBuiltForIt_RefusesAndRunsAsAlways()
	{
		using var profile = Build(isTunable: false);
		Assert.False(profile.IsTunable);
		_Stick.SetAxisValue(Axis.X, 0.8);

		Assert.False(profile.TryTune("c-fine", Values(("max", 1))));
		profile.ProcessFrame();

		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 1e-9);
	}
}
