using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A profile has to behave exactly like the same routes written in C#.</summary>
public sealed class ProfileCompilerTests
{
	private static readonly ImmutableArray<Axis> Axes = [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz];

	private sealed class Rig : IDisposable
	{
		private readonly FakeDeviceManager _Fakes = new();

		public Rig()
		{
			Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
			var output = _Fakes.AddOutputDevice();
			foreach (var axis in Axes)
			{
				output.AddAxis(axis);
			}

			Output = output.AddButtons(16).Build();
		}

		public FakeJoystickDevice Stick { get; }
		public FakeOutputDevice Output { get; }
		public FakeInputSynthesizer Synthesizer { get; } = new();
		public IFakesOutputRuntimeContext? Runtime { get; private set; }

		public void Build(IEnumerable<IConfigurableRoute> routes, IEnumerable<Layer>? layers = null, Layer? main = null) =>
			Runtime = _Fakes.BuildRuntime(new()
			{
				Name = "test",
				ConnectedDevices = _Fakes.InputDevices,
				InputSynthesizer = Synthesizer,
				MainLayer = main ?? Layer.Main,
				Layers = [..layers ?? []],
				Routes = [..routes],
			});

		public void Build(string json)
		{
			var profile = Load(json);
			var compiled = ProfileCompiler.Compile(profile, DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows));
			Build(compiled.Routes, compiled.Layers, compiled.MainLayer);
		}

		public void Dispose()
		{
			Runtime?.Dispose();
			_Fakes.Dispose();
		}
	}

	private static void AssertSame(string json, Func<Rig, IConfigurableRoute[]> routes, params Layer[] layers)
	{
		using var expected = new Rig();
		using var actual = new Rig();
		expected.Build(routes(expected), layers);
		actual.Build(json);

		var random = new Random(1);
		var changes = 0;
		var last = "";
		for (var frame = 0; frame < 500; frame++)
		{
			var axis = Axes[random.Next(3)];
			var value = random.NextDouble() * 2 - 1;
			var button = random.Next(1, 9);
			var pressed = random.Next(2) == 0;
			foreach (var rig in (ReadOnlySpan<Rig>)[expected, actual])
			{
				rig.Stick.SetAxisValue(axis, value);
				rig.Stick.SetButtonState(button, pressed);
				rig.Runtime!.ProcessWithDefaultFrameTime();
			}

			var state = State(expected);
			Assert.Equal(state, State(actual));
			changes += state == last ? 0 : 1;
			last = state;
		}

		Assert.Equal(expected.Synthesizer.Events, actual.Synthesizer.Events);
		// Two silent runtimes would be equal as well.
		Assert.True(changes + expected.Synthesizer.Events.Count > 20);
	}

	private static string State(Rig rig) => string.Join(' ',
		Axes.Select(axis => rig.Output.GetAxisValue(axis).ToString("R"))
			.Concat(Enumerable.Range(1, 16).Select(button => rig.Output.GetButtonState(button) ? "1" : "0")));

	[Fact]
	public void ButtonsAndAxes() => AssertSame(
		Json(string.Join(",", ButtonRoute,
			"""
			{ "kind": "axis", "id": "roll", "layer": "main", "scale": 0.8, "offset": 0.1,
			  "source": { "kind": "axis", "device": "stick", "axis": "x", "invert": true, "deadzone": 0.1 },
			  "target": { "output": "vjoy", "axis": "rx" }, "modifier": { "kind": "ref", "curve": "soft" } }
			"""), curves: """ "soft": { "kind": "curve", "exponent": 1.8, "max": 0.9, "linearShare": 0.2 } """),
		rig =>
		[
			rig.Stick.BindButton(1).RouteTo(rig.Output.BindButton(1)),
			new AxisRoute
			{
				Source = rig.Stick.BindAxis(Axis.X) with { Invert = true, Deadzone = 0.1 },
				OutputBinding = rig.Output.BindAxis(Axis.Rx),
				Scale = 0.8,
				Offset = 0.1,
				Modifier = new AxisCurve { Exponent = 1.8, Max = 0.9, LinearShare = 0.2 },
			},
		]);

	[Fact]
	public void Layers()
	{
		var landing = new Layer("landing") { HideSameTarget = true };
		AssertSame(
			Json(string.Join(",", AxisRoute(), ButtonRoute, AxisRoute("slow", "landing", "y", "x", """, "scale": 0.5"""),
					"""
					{ "kind": "button", "id": "gear", "layer": "docking",
					  "source": { "kind": "button", "device": "stick", "button": 1 },
					  "target": { "kind": "outputButton", "output": "vjoy", "button": 5 } }
					"""),
				"""{ "id": "landing", "hideSameTarget": true }, { "id": "docking", "base": "landing" }""",
				"""
				{ "kind": "hold", "id": "holdLanding", "layer": "landing", "source": { "kind": "button", "device": "stick", "button": 7 } },
				{ "kind": "cycle", "id": "next", "layers": ["main", "docking"], "source": { "kind": "button", "device": "stick", "button": 8 } }
				"""),
			rig =>
			[
				rig.Stick.BindButton(7).UseLayer("landing"),
				rig.Stick.BindButton(8).CycleLayers("main", "docking"),
				rig.Stick.BindAxis(Axis.X).RouteTo(rig.Output.BindAxis(Axis.X)),
				rig.Stick.BindButton(1).RouteTo(rig.Output.BindButton(1)),
				new AxisRoute { Source = rig.Stick.BindAxis(Axis.Y), OutputBinding = rig.Output.BindAxis(Axis.X), Scale = 0.5, Modifier = null }
					.In("landing"),
				rig.Stick.BindButton(1).RouteTo(rig.Output.BindButton(5)).In("docking"),
			],
			landing, new Layer("docking", "landing"));
	}

	[Fact]
	public void BlendedCurve_WithSwitchAndLever() => AssertSame(
		Json(AxisRoute(extra:
			"""
			, "modifier": { "kind": "whenPressed", "stateful": "none",
			    "buttons": [ { "kind": "button", "device": "stick", "button": 2 } ],
			    "pressed": { "kind": "blended", "stateful": true, "offsetDecayMs": 400,
			      "normal": { "kind": "curve", "exponent": 1.5 }, "precision": { "kind": "curve", "max": 0.2 },
			      "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ] },
			    "notPressed": { "kind": "curve", "exponent": 3 } }
			""")),
		rig =>
		[
			new AxisRoute
			{
				Source = rig.Stick.BindAxis(Axis.X),
				OutputBinding = rig.Output.BindAxis(Axis.X),
				Modifier = new WhenButtonPressedAxisModifier
				{
					Buttons = [rig.Stick.BindButton(2)],
					WhenPressed = new BlendedAxisCurve
					{
						Stateful = true,
						OffsetDecayTime = FromMilliseconds(400),
						NormalCurve = new AxisCurve { Exponent = 1.5 },
						PrecisionCurve = new AxisCurve { Max = 0.2 },
						ModifierAxes = [rig.Stick.BindAxis(Axis.Z)],
					},
					WhenNotPressed = new AxisCurve { Exponent = 3 },
				},
			},
		]);

	[Fact]
	public void ZonesMacrosAndMouse() => AssertSame(
		Json(
			"""
			{ "kind": "zones", "id": "lever", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "z" },
			  "zones": [
			    { "id": "low", "min": -1, "max": -0.5, "target": { "kind": "key", "key": "A" } },
			    { "id": "high", "min": 0.5, "max": 1, "mode": "pulse", "pulseMs": 30, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } } ] },
			{ "kind": "macro", "id": "burst", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 3 },
			  "onPress": [ { "kind": "press", "output": "vjoy", "button": 4 }, { "kind": "wait", "durationMs": 25 },
			    { "kind": "release", "output": "vjoy", "button": 4 }, { "kind": "pressKey", "key": "Space" } ],
			  "onRelease": [ { "kind": "releaseKey", "key": "Space" }, { "kind": "scroll", "direction": "down", "amount": 2 } ] },
			{ "kind": "axisToMouse", "id": "look", "layer": "main", "direction": "x", "sensitivity": 900,
			  "source": { "kind": "axis", "device": "stick", "axis": "x" } },
			{ "kind": "axisToScroll", "id": "zoom", "layer": "main", "axis": "vertical", "sensitivity": 30,
			  "source": { "kind": "axis", "device": "stick", "axis": "y" } }
			"""),
		rig =>
		[
			new AxisZoneRoute { Source = rig.Stick.BindAxis(Axis.Z), Min = -1, Max = -0.5, Target = new KeyTarget(NamedKey.A) },
			new AxisZoneRoute
			{
				Source = rig.Stick.BindAxis(Axis.Z), Min = 0.5, Max = 1, Target = rig.Output.BindButton(9),
				Mode = AxisZoneTriggerMode.Pulse, PulseDuration = FromMilliseconds(30),
			},
			new ButtonMacroRoute
			{
				Binding = rig.Stick.BindButton(3),
				OnPress =
				[
					rig.Output.BindButton(4).Press(), Macros.WaitFor(FromMilliseconds(25)),
					rig.Output.BindButton(4).Release(), Macros.PressKey(NamedKey.Space),
				],
				OnRelease = [Macros.ReleaseKey(NamedKey.Space), Macros.Scroll(ScrollDirection.Down, 2)],
			},
			new AxisToMouseRoute { Source = rig.Stick.BindAxis(Axis.X), Direction = MouseDirection.X, Sensitivity = 900 },
			new AxisToScrollRoute { Source = rig.Stick.BindAxis(Axis.Y), Axis = ScrollAxis.Vertical, Sensitivity = 30 },
		]);

	[Fact]
	public void MergedFineAndRelativeAxes() => AssertSame(
		Json(
			"""
			{ "kind": "mergedAxis", "id": "yaw", "layer": "main", "mode": "sum", "target": { "output": "vjoy", "axis": "rz" },
			  "first": { "source": { "kind": "axis", "device": "stick", "axis": "x" }, "scale": 0.5 },
			  "second": { "source": { "kind": "axis", "device": "stick", "axis": "y" }, "modifier": { "kind": "curve", "exponent": 2 } } },
			{ "kind": "fineAxis", "id": "pitch", "layer": "main", "fineScale": 0.25,
			  "source": { "kind": "axis", "device": "stick", "axis": "y" },
			  "coarse": { "output": "vjoy", "axis": "y" }, "fine": { "output": "vjoy", "axis": "ry" },
			  "switchAxes": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "x" } } ], "switchThreshold": 0.3 },
			{ "kind": "absoluteRelative", "id": "throttle", "layer": "main", "increaseTimeToFullMs": 800, "maxOutput": 0.9,
			  "source": { "kind": "axis", "device": "stick", "axis": "z" },
			  "increase": { "output": "vjoy", "axis": "x" }, "decrease": { "output": "vjoy", "axis": "rx" } }
			"""),
		rig =>
		[
			rig.Stick.BindAxis(Axis.X).MergeWith(rig.Stick.BindAxis(Axis.Y), new()
			{
				OutputBinding = rig.Output.BindAxis(Axis.Rz),
				First = new() { Scale = 0.5 },
				Second = new() { Modifier = new AxisCurve { Exponent = 2 } },
				Mode = MergeMode.Sum,
			}),
			rig.Stick.BindAxis(Axis.Y).RouteWithFineAxis(new()
			{
				CoarseAxis = rig.Output.BindAxis(Axis.Y),
				FineAxis = rig.Output.BindAxis(Axis.Ry),
				FineAxisScale = 0.25,
				SwitchAxes = [rig.Stick.BindAxis(Axis.X)],
				SwitchThreshold = 0.3,
			}),
			rig.Stick.BindAxis(Axis.Z).RouteAbsoluteRelative(new()
			{
				IncreaseAxis = rig.Output.BindAxis(Axis.X),
				DecreaseAxis = rig.Output.BindAxis(Axis.Rx),
				IncreaseTimeToFull = FromMilliseconds(800),
				MaxOutput = 0.9,
			}),
		]);

	[Fact]
	public void MainLayerActions_RunOnceAtTheStart()
	{
		using var rig = new Rig();
		rig.Build(Json(layers: """{ "id": "landing" }""", layerControls:
				"""{ "kind": "hold", "id": "h", "layer": "landing", "source": { "kind": "button", "device": "stick", "button": 1 } }""")
			.Replace("""{ "id": "main" }""", """{ "id": "main", "onActivated": [ { "kind": "pressKey", "key": "M" } ] }"""));
		rig.Runtime!.ProcessWithDefaultFrameTime();
		Assert.Equal(NamedKey.M, Assert.Single(rig.Synthesizer.Events).Key);

		rig.Stick.PressButton(1);
		rig.Runtime!.ProcessWithDefaultFrameTime();
		rig.Stick.ReleaseButton(1);
		rig.Runtime!.ProcessWithDefaultFrameTime();

		// Main is the base of the other layer, so it stays active below it.
		Assert.Single(rig.Synthesizer.Events);
	}

	[Fact]
	public void SynthesizesInput_OnlyIfSomethingNeedsIt()
	{
		Assert.False(Compile(ButtonRoute).SynthesizesInput);
		Assert.True(Compile(ButtonRoute.Replace("""{ "kind": "outputButton", "output": "vjoy", "button": 1 }""",
			"""{ "kind": "key", "key": "A" }""")).SynthesizesInput);
		return;

		static CompiledProfile Compile(string route)
		{
			var profile = Load(Json(route));
			return ProfileCompiler.Compile(profile, DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows));
		}
	}

	[Fact]
	public void HeldInputs_AreReleasedOnce()
	{
		var inner = new FakeInputSynthesizer();
		var tracker = new HeldInputSynthesizer(inner);
		tracker.KeyDown(NamedKey.A);
		tracker.KeyDown(NamedKey.B);
		tracker.KeyUp(NamedKey.B);
		tracker.MouseButtonDown(OutputMouseButton.Left);
		var before = inner.Events.Count;

		tracker.ReleaseAll();
		tracker.ReleaseAll();

		Assert.Equal(
			[FakeInputSynthesizer.EventKind.KeyUp, FakeInputSynthesizer.EventKind.MouseButtonUp],
			inner.Events.Skip(before).Select(static e => e.Kind));
	}

	[Fact]
	public void PressableInputs_CoverRoutesZonesAndMacros()
	{
		var document = ProfileJson.Parse(Json(
			"""
			{ "kind": "button", "id": "a", "layer": "main", "source": { "kind": "key", "key": "Q" }, "target": { "kind": "key", "key": "A" } },
			{ "kind": "zones", "id": "z", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" },
			  "zones": [ { "id": "z1", "min": 0, "max": 1, "target": { "kind": "mouseButton", "button": "right" } } ] },
			{ "kind": "macro", "id": "m", "layer": "main", "source": { "kind": "key", "key": "W" }, "onPress": [ { "kind": "pressKey", "key": "C" } ] }
			"""));

		var inputs = PressableInputs.Of(document);

		Assert.True(inputs.Keys.SetEquals([NamedKey.A, NamedKey.C]));
		Assert.True(inputs.MouseButtons.SetEquals([OutputMouseButton.Right]));
	}
}
