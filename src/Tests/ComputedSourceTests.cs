using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Axes and buttons that are worked out from other inputs, in the runtime and in profiles.</summary>
public sealed class ComputedSourceTests : IDisposable
{
	// ---- The types --------------------------------------------------------------------------------

	/// <summary>An axis from two buttons, which takes some time to get to its end.</summary>
	[DeriveConfig("test.buttonAxis")]
	internal sealed record ButtonAxis : IComputedAxisSource
	{
		public required IButtonSource Left { get; init; }
		public required IButtonSource Right { get; init; }
		[Duration(Min = 0)] public TimeSpan Ramp { get; init; } = TimeSpan.FromMilliseconds(200);

		public void FillDevices(ICollection<int> deviceIds)
		{
			Left.FillDevices(deviceIds);
			Right.FillDevices(deviceIds);
		}

		public IRuntimeAxisSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice =>
			new Runtime(context.RegisterButtonSource(Left), context.RegisterButtonSource(Right), context.TimeSource, Ramp.TotalSeconds);

		private sealed class Runtime(ButtonSourceSlot left, ButtonSourceSlot right, ITimeSource time, double rampSeconds)
			: IRuntimeAxisSource, IContinuousRuntimeModifier, ISuspendableRuntimeModifier
		{
			private double _Value;
			private long _LastTime = time.GetTimestamp();

			public void SkipInactiveTime(long elapsedTicks) => _LastTime += elapsedTicks;

			public double GetValue(InputFrame frame)
			{
				var now = time.GetTimestamp();
				var elapsed = (now - _LastTime) / (double)time.Frequency;
				_LastTime = now;
				var target = (frame.IsButtonPressed(right) ? 1.0 : 0.0) - (frame.IsButtonPressed(left) ? 1.0 : 0.0);
				var step = rampSeconds > 0 ? elapsed / rampSeconds : 2;
				return _Value += Math.Clamp(target - _Value, -step, step);
			}
		}
	}

	/// <summary>A button that is pressed while two others are held.</summary>
	[DeriveConfig("test.bothHeld")]
	internal sealed record BothHeld : IComputedButtonSource
	{
		public required IButtonSource First { get; init; }
		public required IButtonSource Second { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
			First.FillDevices(deviceIds);
			Second.FillDevices(deviceIds);
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice =>
			new Runtime(context.RegisterButtonSource(First), context.RegisterButtonSource(Second));

		private sealed class Runtime(ButtonSourceSlot first, ButtonSourceSlot second) : IRuntimeButtonSource
		{
			public bool IsPressed(InputFrame frame) => frame.IsButtonPressed(first) && frame.IsButtonPressed(second);
		}
	}

	/// <summary>An axis from 0 to 1. Takes any axis, so tests can also give it wrong ones.</summary>
	[DeriveConfig("test.distance")]
	internal sealed record Distance : IUncenteredComputedAxisSource
	{
		public required IAxisSource Axis { get; init; }
		public double Factor { get; init; } = 1;
		public IAxisModifier? Curve { get; init; }

		[ConfigIgnore] public Counter? Calls { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
			Axis.FillDevices(deviceIds);
			Curve?.FillDevices(deviceIds);
		}

		public IRuntimeAxisSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Runtime(context.RegisterAxisSource(Axis), Factor, Calls);

		private sealed class Runtime(AxisSourceSlot axis, double factor, Counter? calls) : IRuntimeAxisSource
		{
			public double GetValue(InputFrame frame)
			{
				calls?.Add();
				return Math.Abs(frame.GetAxisValue(axis)) * factor;
			}
		}
	}

	internal sealed class Counter
	{
		public int Count { get; private set; }
		public void Add() => Count++;
	}

	/// <summary>Without [DeriveConfig].</summary>
	private sealed record Unmarked : IComputedButtonSource
	{
		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => throw new NotSupportedException();
	}

	// ---- Helpers ----------------------------------------------------------------------------------

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public ComputedSourceTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(16).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private const string Left = """{ "kind": "button", "device": "stick", "button": 1 }""";
	private const string Right = """{ "kind": "button", "device": "stick", "button": 2 }""";
	private const string ButtonAxisJson = $$"""{ "type": "test.buttonAxis", "settings": { "left": {{Left}}, "right": {{Right}} } }""";
	private const string BothHeldJson = $$"""{ "type": "test.bothHeld", "settings": { "first": {{Left}}, "second": {{Right}} } }""";

	private const string DistanceJson =
		"""{ "type": "test.distance", "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "x" } } }""";

	private static readonly ButtonAxis _ButtonAxis = new() { Left = new ButtonBinding(0, 1), Right = new ButtonBinding(0, 2) };
	private static readonly BothHeld _BothHeld = new() { First = new ButtonBinding(0, 1), Second = new ButtonBinding(0, 2) };

	private static string Profile(string computed, string routes = "", string layers = "", string layerControls = "", string curves = "") =>
		Json(routes, layers, layerControls, curves).Replace("\"curves\": {", $"\"computed\": {{ {computed} }}, \"curves\": {{");

	private static string FromAxis(string source = "cs", string more = "", string id = "roll", string layer = "main", string target = "x") =>
		$$"""
		{ "kind": "axis", "id": "{{id}}", "layer": "{{layer}}", "source": { "kind": "computed", "source": "{{source}}"{{more}} },
		  "target": { "output": "vjoy", "axis": "{{target}}" } }
		""";

	private static string FromButton(string source = "cs") =>
		$$"""
		{ "kind": "button", "id": "fire", "layer": "main", "source": { "kind": "computed", "source": "{{source}}" },
		  "target": { "kind": "outputButton", "output": "vjoy", "button": 3 } }
		""";

	private static string[] Problems(string json, CustomKinds? kinds = null) =>
		[..ProfileValidator.Validate(Load(json), kinds ?? CustomTypes.All).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	private static CompiledProfile Compile(LoadedProfile profile) =>
		ProfileCompiler.Compile(profile, profile.Devices.Keys.ToDictionary(static alias => alias, static _ => 0), CustomTypes.All);

	private IFakesOutputRuntimeContext Build(params IConfigurableRoute[] routes) => Build(routes, []);

	private IFakesOutputRuntimeContext Build(IEnumerable<IConfigurableRoute> routes, IEnumerable<Layer> layers) => _Fakes.BuildRuntime(new()
	{
		Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [..routes], Layers = [..layers],
	});

	private static readonly TimeSpan _Frame = TimeSpan.FromMilliseconds(10);

	/// <summary>The route from code, from a profile written by hand, and from the export of the code.</summary>
	private static void AssertSame(string json, IConfigurableRoute route)
	{
		var exported = ProfileExporter.Export(new() { Name = "Test", Routes = [route], CustomTypes = CustomTypes.All });
		Assert.Empty(exported.Problems.Where(static problem => problem.Severity == ProblemSeverity.Error));
		var again = LoadedProfile.FromDocument(ProfileJson.Parse(ProfileJson.Write(exported.Document)));

		using var fromCode = new ComputedSourceTests();
		using var fromProfile = new ComputedSourceTests();
		using var fromExport = new ComputedSourceTests();
		using var codeRuntime = fromCode.Build(route);
		using var profileRuntime = fromProfile.Build([..Compile(Load(json)).Routes]);
		using var exportRuntime = fromExport.Build([..Compile(again).Routes]);

		var random = new Random(1);
		var states = new HashSet<string>();
		for (var frame = 0; frame < 600; frame++)
		{
			var (button, pressed) = (random.Next(1, 3), random.Next(2) == 0);
			foreach (var (rig, runtime) in (ReadOnlySpan<(ComputedSourceTests, IFakesOutputRuntimeContext)>)
			         [(fromCode, codeRuntime), (fromProfile, profileRuntime), (fromExport, exportRuntime)])
			{
				if (frame % 8 == 0)
				{
					rig._Stick.SetButtonState(button, pressed);
				}

				rig._Fakes.HostInput.Mouse.Move(frame % 7 * 5, 0);
				runtime.ProcessFrame(_Frame);
			}

			Assert.Equal(fromCode.State(), fromProfile.State());
			Assert.Equal(fromCode.State(), fromExport.State());
			states.Add(fromCode.State());
		}

		Assert.True(states.Count > (route is ButtonToTargetRoute ? 1 : 20), "Hardly anything happened, so the comparison proves nothing.");
	}

	private string State() => $"{_Output.GetAxisValue(Axis.X):R} {_Output.GetAxisValue(Axis.Y):R} {_Output.GetButtonState(3)}";

	// ---- Faithfulness -----------------------------------------------------------------------------

	[Fact]
	public void AnAxis_DoesTheSameAsInCode() => AssertSame(
		Profile($"\"cs\": {ButtonAxisJson}", FromAxis(more: """, "invert": true, "deadzone": 0.1""")),
		new ComputedAxisBinding { Source = _ButtonAxis, Invert = true, Deadzone = 0.1 }.RouteTo(new OutputAxisBinding(1, Axis.X)));

	[Fact]
	public void AButton_DoesTheSameAsInCode() => AssertSame(
		Profile($"\"cs\": {BothHeldJson}", FromButton()),
		_BothHeld.RouteTo(new OutputButtonBinding(1, 3)));

	private const string LeverJson = """{ "type": "test.distance", "settings": { "axis": { "kind": "computed", "source": "cs" } } }""";
	private const string FromLever = """{ "kind": "computed", "source": "lever" }""";
	private static readonly Distance _Lever = new() { Axis = _ButtonAxis };
	private static readonly OutputAxisBinding _X = new(1, Axis.X);
	private static readonly OutputAxisBinding _Y = new(1, Axis.Y);

	private static string FineRoute(string source, string more = "") =>
		$$"""
		{ "kind": "fineAxis", "id": "fine", "layer": "main", "source": {{source}}, "fineScale": 0.5,
		  "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" }{{more}} }
		""";

	private static string RelativeRoute(string source) =>
		$$"""
		{ "kind": "absoluteRelative", "id": "relative", "layer": "main", "source": {{source}},
		  "increase": { "output": "vjoy", "axis": "x" }, "decrease": { "output": "vjoy", "axis": "y" } }
		""";

	/// <summary>Whatever takes the position of an axis takes a computed one.</summary>
	public static TheoryData<string, string> Positions => new()
	{
		{ "fine", FineRoute("""{ "kind": "computed", "source": "cs", "deadzone": 0.1 }""", $$""", "switchThreshold": 0.4, "switchAxes": [ { "kind": "axisValue", "source": {{FromLever}} } ]""") },
		{ "relative", RelativeRoute(FromLever) },
		{ "value", FromAxis().Replace("\"target\"", """
			"scale": 0.5, "modifier": { "kind": "axisValue", "source": { "kind": "computed", "source": "lever", "invert": true } }, "target"
			""") },
		{ "lever", FromAxis().Replace("\"target\"", $$"""
			"modifier": { "kind": "blended", "normal": { "kind": "curve", "max": 1 }, "precision": { "kind": "curve", "max": 0.25 },
			  "factors": [ { "kind": "axisValue", "source": {{FromLever}}, "modifier": { "kind": "curve", "exponent": 2 } } ] }, "target"
			""") },
	};

	private static IConfigurableRoute InCode(string position) => position switch
	{
		"fine" => new ComputedAxisBinding { Source = _ButtonAxis, Deadzone = 0.1 }.RouteWithFineAxis(new()
		{
			CoarseAxis = _X, FineAxis = _Y, FineAxisScale = 0.5, SwitchThreshold = 0.4, SwitchAxes = [new AxisBindingWithModifier { SourceAxis = _Lever, Modifier = null }],
		}),
		"relative" => _Lever.RouteAbsoluteRelative(new() { IncreaseAxis = _X, DecreaseAxis = _Y }),
		"value" => _ButtonAxis.RouteTo(_X, scale: 0.5, modifier: new AxisBindingWithModifier { SourceAxis = new ComputedAxisBinding { Source = _Lever, Invert = true }, Modifier = null }),
		_ => _ButtonAxis.RouteTo(_X, modifier: new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.25 }, ModifierAxes = [_Lever.WithModifier(new AxisCurve { Exponent = 2 })],
		}),
	};

	[Theory]
	[MemberData(nameof(Positions))]
	public void WhereAPositionIsNeeded_ItDoesTheSameAsInCode(string position, string route)
	{
		var json = Profile($"\"cs\": {ButtonAxisJson}, \"lever\": {LeverJson}", route);
		Assert.Empty(Problems(json));
		AssertSame(json, InCode(position));
	}

	/// <summary>It has the value of the same frame there too, and none while its device is gone.</summary>
	[Fact]
	public void AsTheInputOfAFineAxis_ItIsReadInTheSameFrame()
	{
		using var runtime = Build(new Distance { Axis = new AxisBinding(0, Axis.X) }.RouteWithFineAxis(new() { CoarseAxis = _X, FineAxis = _Y, FineAxisScale = 0.5 }));
		_Stick.SetAxisValue(Axis.X, -0.25);
		runtime.ProcessFrame(_Frame);
		Assert.Equal((0.0, 0.5), (_Output.GetAxisValue(Axis.X), _Output.GetAxisValue(Axis.Y)));
		_Stick.SetAxisValue(Axis.X, -0.75);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(0.75, _Output.GetAxisValue(Axis.X), 1e-9);
	}

	[Theory]
	[InlineData("fine")]
	[InlineData("relative")]
	[InlineData("value")]
	[InlineData("lever")]
	public void WhereAPositionIsNeeded_FramesDontAllocate(string position)
	{
		using var runtime = Build(InCode(position));
		_Stick.PressButton(2);
		for (var frame = 0; frame < 50; frame++)
		{
			runtime.ProcessFrame(TimeSpan.FromMilliseconds(1));
		}

		var before = AllocatedBytes.Start();
		for (var frame = 0; frame < 200; frame++)
		{
			runtime.ProcessFrame(TimeSpan.FromMilliseconds(1));
		}

		Assert.Equal(0, AllocatedBytes.Since(before));
	}

	/// <summary>As a script says it: the classes are the user's, the rest is written for them.</summary>
	[Theory]
	[MemberData(nameof(Positions))]
	public void WhereAPositionIsNeeded_TheScriptHasIt(string position, string route)
	{
		var script = ProfileScript.Export(Load(Profile($"\"cs\": {ButtonAxisJson}, \"lever\": {LeverJson}", route)), CustomTypes.All, "1.2.3");
		var routes = CompiledScript.Run(script.Text,
			"""
			namespace SharpSticks.Tests;
			public static class ComputedSourceTests
			{
				public sealed record ButtonAxis : IComputedAxisSource
				{
					public required IButtonSource Left { get; init; }
					public required IButtonSource Right { get; init; }
					public void FillDevices(ICollection<int> deviceIds) { }
					public IRuntimeAxisSource CreateRuntimeSource<T>(IRuntimeContext<T> context) where T : JoystickDevice => null!;
				}
				public sealed record Distance : IUncenteredComputedAxisSource
				{
					public required IAxisSource Axis { get; init; }
					public void FillDevices(ICollection<int> deviceIds) { }
					public IRuntimeAxisSource CreateRuntimeSource<T>(IRuntimeContext<T> context) where T : JoystickDevice => null!;
				}
			}
			""").Routes;

		var source = Assert.Single(routes) switch
		{
			FineAxisRoute fine => Assert.IsType<AxisBindingWithModifier>(Assert.Single(fine.Options.SwitchAxes)).SourceAxis,
			AbsoluteRelativeAxisRoute relative => relative.Binding,
			AxisRoute { Modifier: AxisBindingWithModifier value } => Assert.IsType<ComputedAxisBinding>(value.SourceAxis).Source,
			var other => Assert.IsType<AxisBindingWithModifier>(Assert.Single(Assert.IsType<BlendedAxisCurve>(Assert.IsType<AxisRoute>(other).Modifier).ModifierAxes)).SourceAxis,
		};
		Assert.Equal(("Distance", position), (source.GetType().Name, position));
	}

	/// <summary>An own source that shapes what it reads with a modifier.</summary>
	private sealed class Shaped : IComputedAxisSource
	{
		public IAxisSource Axis { get; init; } = new AxisBinding(0, InputAbstractions.Axis.X);
		public IAxisModifier? Curve { get; set; }

		public void FillDevices(ICollection<int> deviceIds) => Axis.FillDevices(deviceIds);

		public IRuntimeAxisSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Runtime(context.RegisterAxisSource(Axis), Curve?.CreateModifierRuntimeContext(context));

		private sealed class Runtime(AxisSourceSlot axis, IRuntimeAxisModifier? curve) : IRuntimeAxisSource
		{
			public double GetValue(InputFrame frame) => curve?.Apply(frame.GetAxisValue(axis), frame) ?? frame.GetAxisValue(axis);
		}
	}

	[Fact]
	public void OneWhoseLeverIsItself_IsRefused()
	{
		var shaped = new Shaped();
		shaped.Curve = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.5 }, ModifierAxes = [shaped.WithModifier(new AxisCurve())],
		};
		Assert.Contains("in a loop", Assert.Throws<InvalidOperationException>(() => Build(shaped.RouteTo(_X))).Message);

		var json = Profile("""
			"cs": { "type": "test.distance", "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "x" }, "curve": { "kind": "ref", "curve": "c" } } }
			""", FromAxis(), curves: """
			"c": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.5 }, "factors": [ { "kind": "axisValue", "source": { "kind": "computed", "source": "cs" } } ] }
			""");
		Assert.Equal(["computed.cycle @ computed.cs"], Problems(json));
	}

	/// <summary>It reads the output that a route moves, and is what that route reads.</summary>
	[Theory]
	[InlineData("fine")]
	[InlineData("switch")]
	[InlineData("relative")]
	[InlineData("value")]
	public void AWayBackThroughTheOutput_IsFound(string position)
	{
		const string source = """{ "kind": "computed", "source": "cs" }""";
		const string button = """{ "kind": "axis", "device": "pedals", "axis": "x" }""";
		var route = position switch
		{
			"fine" => FineRoute(source),
			"switch" => FineRoute(button, $$""", "switchAxes": [ { "kind": "axisValue", "source": {{source}} } ]"""),
			"relative" => RelativeRoute(source),
			_ => AxisRoute(extra: $$""", "modifier": { "kind": "axisValue", "source": {{source}} }""").Replace("\"device\": \"stick\"", "\"device\": \"pedals\""),
		};
		var json = Profile($"\"cs\": {DistanceJson}", route).Replace("00000001-0000-0000-0000-504944564944", "bead1234-0000-0000-0000-504944564944")
			.Replace("\"devices\": {", "\"devices\": { \"pedals\": { },");
		var found = Assert.Single(ProfileValidator.Validate(Load(json), CustomTypes.All), static problem => problem.Code == "cascade.possible");
		Assert.Equal(["cs", "output:vjoy.x"], found.Ids.Order());
	}

	// ---- Runtime ----------------------------------------------------------------------------------

	[Fact]
	public void TheRamp_GoesOnWithoutInput()
	{
		using var runtime = Build(_ButtonAxis.RouteTo(_Output.BindAxis(Axis.X)));
		runtime.ProcessFrame(_Frame);
		_Stick.PressButton(2);

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(50));
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), 1e-6);
		// This is what makes the real loop come back without any input.
		Assert.Equal(4, runtime.ComputeWaitTimeoutMs());

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(50));
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), 1e-6);
	}

	[Fact]
	public void WithoutTime_TheLoopWaitsForInput()
	{
		using var runtime = Build(_BothHeld.RouteTo(_Output.BindButton(3)));
		runtime.ProcessFrame(_Frame);
		Assert.Equal(System.Threading.Timeout.Infinite, runtime.ComputeWaitTimeoutMs());
	}

	/// <summary>A computed source can also be what selects the layer, so it goes on whatever layer is active.</summary>
	[Fact]
	public void TheRamp_GoesOnInALayerWhereNoRouteReadsIt()
	{
		var layer = new Layer("other");
		using var runtime = Build(
			[
				new ButtonBinding(0, 5).UseLayer(layer),
				_ButtonAxis.RouteTo(_Output.BindAxis(Axis.X)),
				_ButtonAxis.RouteTo(_Output.BindAxis(Axis.Y)).In(layer),
				new AxisBinding(0, Axis.X).RouteTo(_Output.BindAxis(Axis.X)).In(layer),
			],
			[layer]);
		_Stick.PressButton(5);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(4, runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void AButton_SelectsALayer_AndStartsAMacro()
	{
		var layer = new Layer("other");
		using var runtime = Build(
			[
				_BothHeld.UseLayer(layer),
				new ButtonBinding(0, 4).RouteTo(_Output.BindButton(1)),
				new ButtonBinding(0, 4).RouteTo(_Output.BindButton(2)).In(layer),
				_BothHeld.PressShortly(_Output.BindButton(3)),
			],
			[layer]);
		_Stick.PressButton(4);
		runtime.ProcessFrame(_Frame);
		Assert.True(_Output.GetButtonState(1));

		_Stick.PressButton(1);
		_Stick.PressButton(2);
		runtime.ProcessFrame(_Frame);
		Assert.False(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(2));
		Assert.True(_Output.GetButtonState(3));
	}

	[Fact]
	public void ItIsUnavailable_WhileAnInputIs()
	{
		var fromKey = _ButtonAxis with { Left = new KeyBinding(NamedKey.A), Ramp = TimeSpan.Zero };
		var both = new BothHeld { First = new KeyBinding(NamedKey.A), Second = new ButtonBinding(0, 2) };
		using var runtime = Build(fromKey.RouteTo(_Output.BindAxis(Axis.X)), both.RouteTo(_Output.BindButton(3)));
		_Fakes.HostInput.Keyboard.Press(NamedKey.A);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(-1, _Output.GetAxisValue(Axis.X));
		_Stick.PressButton(2);
		runtime.ProcessFrame(_Frame);
		Assert.True(_Output.GetButtonState(3));

		// Only the button of the stick is left, and that alone would be a full deflection.
		_Fakes.HostInput.Keyboard.FailWith = "gone";
		runtime.ProcessFrame(_Frame);
		Assert.Equal(0, _Output.GetAxisValue(Axis.X));
		Assert.False(_Output.GetButtonState(3));

		_Fakes.HostInput.Keyboard.FailWith = null;
		_Fakes.HostInput.Keyboard.Release(NamedKey.A);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(1, _Output.GetAxisValue(Axis.X));
	}

	[Fact]
	public void SeveralRoutes_ShareOne_WithSettingsOfTheirOwn()
	{
		var calls = new Counter();
		var distance = new Distance { Axis = new AxisBinding(0, Axis.X), Calls = calls };
		using var runtime = Build(
			new ComputedAxisBinding { Source = distance with { }, Invert = true }.RouteTo(_Output.BindAxis(Axis.X)),
			new ComputedAxisBinding { Source = distance, Deadzone = 0.5 }.RouteTo(_Output.BindAxis(Axis.Y)),
			distance.RouteWhenInRange(0.7, 0.8, _Output.BindButton(1)));
		_Stick.SetAxisValue(Axis.X, -0.75);

		runtime.ProcessFrame(_Frame);

		Assert.Equal(1, calls.Count);
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), 1e-9);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Y), 1e-9);
		Assert.True(_Output.GetButtonState(1));
	}

	[Theory]
	[InlineData(3, 1)]
	[InlineData(-3, 0)]
	[InlineData(double.NaN, 0)]
	public void AWrongResult_DoesNoHarm(double factor, double expected)
	{
		using var runtime = Build(new Distance { Axis = new AxisBinding(0, Axis.X), Factor = factor }.RouteTo(_Output.BindAxis(Axis.X)));
		_Stick.SetAxisValue(Axis.X, 1);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(expected, _Output.GetAxisValue(Axis.X));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void OneThatReadsAnother_GetsItsValueOfTheSameFrame_WhateverComesFirst(bool isInnerFirst)
	{
		var inner = new Distance { Axis = new AxisBinding(0, Axis.X), Factor = 0.5 };
		var innerRoute = inner.RouteTo(_Output.BindAxis(Axis.Y));
		var outerRoute = new Distance { Axis = inner, Factor = 0.5 }.RouteTo(_Output.BindAxis(Axis.X));
		using var runtime = isInnerFirst ? Build(innerRoute, outerRoute) : Build(outerRoute, innerRoute);
		_Stick.SetAxisValue(Axis.X, -1);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Y));
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X));
	}

	/// <summary>In each frame, whichever route comes first, and also while the mouse is away.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AComputedButton_RecentersTheMouse_AsTheButtonItselfDoes(bool isComputedFirst)
	{
		var button = new ButtonBinding(0, 1);
		var plain = Mouse.X.AsVirtualStick(100, button).RouteTo(_Output.BindAxis(Axis.X));
		var computed = Mouse.X.AsVirtualStick(100, new BothHeld { First = button, Second = button }).RouteTo(_Output.BindAxis(Axis.Y));
		using var runtime = isComputedFirst ? Build(computed, plain) : Build(plain, computed);
		var mouse = _Fakes.HostInput.Mouse;
		var random = new Random(3);
		var seen = new HashSet<double>();
		for (var frame = 0; frame < 2000; frame++)
		{
			mouse.Move(random.Next(-40, 41), 0);
			_Stick.SetButtonState(1, random.Next(8) == 0 && frame % 100 >= 10);
			// For a few frames, without a press in them.
			mouse.FailWith = frame % 100 is > 3 and < 8 ? "unplugged" : null;
			runtime.ProcessFrame(_Frame);
			Assert.Equal(_Output.GetAxisValue(Axis.X), _Output.GetAxisValue(Axis.Y));
			seen.Add(_Output.GetAxisValue(Axis.Y));
		}

		Assert.Subset(seen, new HashSet<double> { -1.0, 0.0, 1.0 });
		Assert.True(seen.Count > 50);
	}

	[Fact]
	public void AMouseStick_CanBeRecenteredByAZoneOfAnotherOne()
	{
		var stick = Mouse.X.AsVirtualStick(100, Mouse.X.AsVirtualStick(100, _BothHeld).InZone(0.5, 1));
		using var runtime = Build(stick.RouteTo(_Output.BindAxis(Axis.X)));
		runtime.ProcessFrame(_Frame);
		_Fakes.HostInput.Mouse.Move(40, 0);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 1e-9);
		// The inner one stays in the zone until its own buttons are held.
		_Fakes.HostInput.Mouse.Move(20, 0);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 1e-9);
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		runtime.ProcessFrame(_Frame);
		_Fakes.HostInput.Mouse.Move(-30, 0);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(-0.3, _Output.GetAxisValue(Axis.X), 1e-9);
	}

	[Fact]
	public void AProfile_CanRecenterTheMouse_WithAComputedButton() => AssertSame(
		Profile($"\"button\": {BothHeldJson}",
			AxisRoute().Replace("""{ "kind": "axis", "device": "stick", "axis": "x" }""",
				"""{ "kind": "mouseAxis", "axis": "x", "recenter": { "kind": "computed", "source": "button" } }""")),
		new MouseAxisBinding { Axis = MouseAxis.X, Recenter = _BothHeld }.RouteTo(_Output.BindAxis(Axis.X)));

	[Fact]
	public void Frames_DontAllocate()
	{
		using var runtime = Build(
			new ComputedAxisBinding { Source = _ButtonAxis, Deadzone = 0.1 }.RouteTo(_Output.BindAxis(Axis.X)),
			_BothHeld.RouteTo(_Output.BindButton(3)),
			Mouse.X.AsVirtualStick(100, _BothHeld).RouteTo(_Output.BindAxis(Axis.Y)));
		_Stick.PressButton(2);
		for (var frame = 0; frame < 50; frame++)
		{
			runtime.ProcessFrame(TimeSpan.FromMilliseconds(1));
		}

		var before = AllocatedBytes.Start();
		for (var frame = 0; frame < 200; frame++)
		{
			runtime.ProcessFrame(TimeSpan.FromMilliseconds(1));
		}

		Assert.Equal(0, AllocatedBytes.Since(before));
	}

	/// <summary>The runtime and the editor's report have to agree.</summary>
	[Theory]
	[InlineData("cs")]
	// Another entry with the same settings.
	[InlineData("same")]
	public void ALayer_HidesTheSameSource_WhateverTheRouteSettingsAre(string source)
	{
		var profile = Load(Profile($"\"cs\": {DistanceJson}, \"same\": {DistanceJson.Replace("{ \"type\"", "{ \"name\": \"Same\", \"type\"")}",
			FromAxis() + "," + FromAxis(source, """, "invert": true""", id: "other", layer: "landing", target: "y"),
			"""{ "id": "landing" }""",
			"""{ "kind": "hold", "id": "hold", "layer": "landing", "source": { "kind": "button", "device": "stick", "button": 5 } }"""));
		var compiled = Compile(profile);
		using var runtime = Build(compiled.Routes, compiled.Layers);
		_Stick.SetAxisValue(Axis.X, 0.75);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(0.75, _Output.GetAxisValue(Axis.X), 1e-9);

		_Stick.PressButton(5);
		runtime.ProcessFrame(_Frame);
		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessFrame(_Frame);
		Assert.NotEqual(0.5, _Output.GetAxisValue(Axis.X));
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Y), 1e-9);

		var hidden = Assert.Single(LayerReport.For(profile.Document, profile.Document.Layers!.Value[1]).Routes, static route => !route.IsActive);
		Assert.Equal(("roll", HideKind.SameSource), (hidden.Route.Id, hidden.HiddenBy[0].Kind));
	}

	// ---- Profiles ---------------------------------------------------------------------------------

	[Fact]
	public void RoundTrip()
	{
		var json = Profile(
			"""
			"cs-1": { "name": "Rudder", "type": "someone.else", "package": "Contoso", "settings": { "x": null, "y": [ 1 ] } }
			""",
			FromAxis("cs-1", """, "invert": true, "deadzone": 0.1""") + "," + FromButton("cs-1"));
		var document = ProfileJson.Parse(json);

		var source = document.Computed!["cs-1"];
		Assert.Equal(("Rudder", "someone.else", "Contoso"), (source.Name, source.Type, source.Package));
		var again = ProfileJson.Write(document);
		using var expected = JsonDocument.Parse(json);
		using var actual = JsonDocument.Parse(again);
		foreach (var part in (ReadOnlySpan<string>)["computed", "routes"])
		{
			Assert.True(JsonElement.DeepEquals(expected.RootElement.GetProperty(part), actual.RootElement.GetProperty(part)), again);
		}
	}

	[Fact]
	public void Null_IsStillRefusedOutsideTheSettings() => Assert.Equal("format.null", Assert.Throws<ProfileException>(() =>
		ProfileJson.Parse(Profile("""  "cs": { "type": "a", "package": null, "settings": { } } """))).Problems[0].Code);

	[Theory]
	[InlineData("""{ "type": "nobody.knows", "settings": { } }""", "source.custom.unknown @ computed.cs")]
	[InlineData("""{ "type": "globals.mouseAssist", "settings": { } }""", "source.custom.unknown @ computed.cs")]
	[InlineData("""{ "type": "test.distance", "settings": { } }""", "value.missing @ computed.cs.settings.axis")]
	[InlineData("""{ "type": "test.distance", "settings": { "axis": { "kind": "axis", "device": "nobody", "axis": "x" } } }""",
		"device.unknown @ computed.cs.settings.axis.device")]
	[InlineData("""{ "type": "test.distance", "settings": { "axis": { "kind": "mouseAxis", "axis": "x" }, "what": 1 } }""",
		"value.unknown @ computed.cs.settings.what")]
	[InlineData("""{ "type": "test.distance", "settings": { "axis": { "kind": "computed", "source": "ok" } } }""",
		"computed.output @ computed.cs.settings.axis.source")]
	[InlineData("""{ "type": "test.distance", "settings": { "axis": { "kind": "mouseAxis", "axis": "x" }, "curve": { "kind": "ref", "curve": "c-1" } } }""")]
	[InlineData("""{ "type": "test.distance", "settings": { "axis": { "kind": "mouseAxis", "axis": "x" }, "curve": { "kind": "ref", "curve": "c-2" } } }""")]
	public void TheSourceItself_IsChecked(string source, params string[] problems)
	{
		var json = Profile($"\"cs\": {source}, \"ok\": {BothHeldJson}", curves:
			"""
			"c-1": { "kind": "whenPressed", "buttons": [ { "kind": "computed", "source": "ok" } ] }, "c-2": { "kind": "curve" }
			""");
		Assert.Equal(problems, Problems(json));
	}

	private static string ModifierRoute(string modifier) => AxisRoute(extra: $$""", "modifier": {{modifier}}""");

	public static TheoryData<string, string[]> Uses => new()
	{
		{ FromAxis("axis") + "," + FromButton("button"), [] },
		{ FromAxis("nothing"), ["computed.unknown @ routes[0].source.source"] },
		{ FromAxis("button"), ["computed.output @ routes[0].source.source"] },
		{ FromButton("axis"), ["computed.output @ routes[0].source.source"] },
		{ FromAxis("axis", """, "deadzone": 1"""), ["value.range @ routes[0].source.deadzone"] },
		{ ModifierRoute("""{ "kind": "whenPressed", "buttons": [ { "kind": "computed", "source": "button" } ] }"""), [] },
		{
			ModifierRoute("""{ "kind": "axisValue", "source": { "kind": "computed", "source": "axis" } }"""),
			[]
		},
		{ ModifierRoute("""{ "kind": "axisValue", "source": { "kind": "computed", "source": "button" } }"""), ["computed.output @ routes[0].modifier.source.source"] },
		{ ModifierRoute("""{ "kind": "axisValue", "source": { "kind": "mouseAxis", "axis": "x" } }"""), ["source.no-position @ routes[0].modifier.source"] },
		{ FineRoute("""{ "kind": "computed", "source": "axis" }"""), [] },
		{ RelativeRoute("""{ "kind": "computed", "source": "axis" }"""), [] },
		{ FineRoute("""{ "kind": "mouseAxis", "axis": "x" }"""), ["source.no-position @ routes[0].source"] },
		{ RelativeRoute("""{ "kind": "mouseAxis", "axis": "x" }"""), ["source.no-position @ routes[0].source"] },
		{
			AxisRoute().Replace("""{ "kind": "axis", "device": "stick", "axis": "x" }""",
				"""{ "kind": "mouseAxis", "axis": "x", "recenter": { "kind": "computed", "source": "button" } }"""),
			[]
		},
		{
			AxisRoute().Replace("""{ "kind": "axis", "device": "stick", "axis": "x" }""",
				"""{ "kind": "mouseAxis", "axis": "x", "recenter": { "kind": "computed", "source": "axis" } }"""),
			["computed.output @ routes[0].source.recenter.source"]
		},
	};

	[Theory]
	[MemberData(nameof(Uses))]
	public void EachUse_IsChecked(string routes, string[] problems) =>
		Assert.Equal(problems, Problems(Profile($"\"axis\": {ButtonAxisJson}, \"button\": {BothHeldJson}", routes)));

	[Fact]
	public void IdsAndProblems_BelongToTheSource()
	{
		Assert.Contains(ProfileValidator.Validate(Load(Profile($"\"roll\": {ButtonAxisJson}", AxisRoute())), CustomTypes.All),
			static problem => problem.Code == "id.duplicate");
		var unknown = Assert.Single(ProfileValidator.Validate(Load(Profile($"\"cs\": {ButtonAxisJson}"))));
		Assert.Equal(["cs"], unknown.Ids);
	}

	[Fact]
	public void AProfileWithOne_NeedsCode()
	{
		Assert.True(CustomCodeNeed.UsesCustomTypes(Load(Profile($"\"cs\": {ButtonAxisJson}", FromAxis()))));
		Assert.False(CustomCodeNeed.UsesCustomTypes(Load(Json(AxisRoute()))));
	}

	/// <summary>Nothing reads it for that, so it stays free for the live values.</summary>
	[Fact]
	public void ADeviceThatAModeOnlyBlocks_IsNotUsed()
	{
		var compiled = Compile(Load(Json(layers: """{ "id": "a", "blocks": [ { "button": { "kind": "button", "device": "stick", "button": 1 } } ] }""")));
		Assert.Single(compiled.Layers[0].Blocks);
		Assert.Empty(compiled.UsedDevices);
	}

	[Fact]
	public void OnlyUsedOnes_Run()
	{
		var compiled = Compile(Load(Profile($"\"cs\": {ButtonAxisJson}, \"unused\": {BothHeldJson}", FromAxis())));
		Assert.Equal(["cs"], compiled.ComputedSources.Select(static source => source.Id));
		Assert.Equal(["stick"], compiled.UsedDevices);
		Assert.Empty(Compile(Load(Profile($"\"unused\": {BothHeldJson}"))).UsedDevices);
	}

	[Fact]
	public void Export_WritesEachOnce_AndMarksWhatItCantStore()
	{
		var axis = new OutputAxisBinding(1, Axis.X);
		var nested = new Distance { Axis = new Distance { Axis = new AxisBinding(0, Axis.X) } };
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", CustomTypes = CustomTypes.All,
			Routes =
			[
				_ButtonAxis.RouteTo(axis),
				new ComputedAxisBinding { Source = _ButtonAxis with { }, Invert = true }.RouteTo(axis with { Axis = Axis.Y }),
				(_ButtonAxis with { Ramp = TimeSpan.Zero }).RouteTo(axis with { Axis = Axis.Z }),
				new Unmarked().RouteTo(new OutputButtonBinding(1, 1)),
				nested.RouteTo(axis with { Axis = Axis.Rx }),
			],
		});

		var routes = exported.Document.Routes!.Value;
		Assert.Equal(["test-buttonAxis", "test-buttonAxis-2", "test-distance", "test-distance-2"], exported.Document.Computed!.Keys);
		Assert.Contains("\"source\":\"test-distance\"", exported.Document.Computed["test-distance-2"].Settings.ToJsonString());
		Assert.Equal(new ComputedAxisSourceDto { Source = "test-buttonAxis" }, ((AxisRouteDto)routes[0]).Source);
		Assert.Equal(new ComputedAxisSourceDto { Source = "test-buttonAxis", Invert = true }, ((AxisRouteDto)routes[1]).Source);
		Assert.Equal("Unmarked", Assert.IsType<UnsupportedButtonSourceDto>(((ButtonRouteDto)routes[3]).Source).Description);
		Assert.Single(exported.Problems, static problem => problem.Code == "unsupported");
	}

	[Fact]
	public void TheCurvePreview_KeepsWhatTheModifierReads()
	{
		var modifier = JsonSerializer.Deserialize("""
			{ "kind": "whenPressed", "buttons": [ { "kind": "computed", "source": "cs" } ], "pressed": { "kind": "curve", "max": 0.5 } }
			""", ProfileJsonContext.Default.ModifierDto)!;
		var prepared = ModifierSimulator.Prepare(
			Load(Profile($$"""  "cs": {{BothHeldJson}}, "broken": { "type": "nobody.knows", "settings": { } } """)), modifier);

		Assert.Equal(["cs"], prepared.Document.Computed!.Keys);
		Assert.Equal([-1.0, 1.0], ModifierSimulator.Run(prepared, -1, 1, 2, CustomTypes.All));
	}

	// ---- Description ------------------------------------------------------------------------------

	[Fact]
	public void TheDescription_SaysWhatItGives()
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(buffer))
		{
			CustomTypes.All.WriteSchemas(writer);
		}

		using var json = JsonDocument.Parse(buffer.WrittenMemory);
		var kinds = CustomKinds.ReadSchemas(json.RootElement);
		foreach (var schema in (ReadOnlySpan<CustomKinds>)[CustomTypes.All, kinds])
		{
			Assert.Equal(("source", "axis", true), Of(schema, "test.buttonAxis"));
			Assert.Equal(("source", "axis", false), Of(schema, "test.distance"));
			Assert.Equal(("source", "button", false), Of(schema, "test.bothHeld"));
			Assert.Equal(("modifier", null, false), Of(schema, "globals.mouseAssist"));
		}

		// With the descriptions alone, an editor finds the same problems.
		Assert.Equal(["computed.output @ routes[0].source.source"], Problems(Profile($"\"cs\": {ButtonAxisJson}", FromButton()), kinds));

		static (string, string?, bool) Of(CustomKinds kinds, string type) =>
			kinds.Find(type)!.Schema is var schema ? (schema.Category, schema.Output, schema.Centered) : default;
	}

	// ---- Live values ------------------------------------------------------------------------------

	[Fact]
	public void LiveValues_HaveThem()
	{
		var compiled = Compile(Load(Profile(
			$"\"axis\": {DistanceJson}, \"button\": {BothHeldJson}, \"twin\": {BothHeldJson}, \"unused\": {ButtonAxisJson}",
			FromAxis("axis", """, "invert": true""") + "," + FromButton("button") + ","
			+ FromButton("twin").Replace("\"fire\"", "\"fire2\"").Replace("\"button\": 3", "\"button\": 4"))));
		var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource,
			MainLayer = compiled.MainLayer, Layers = compiled.Layers, Routes = compiled.Routes,
		});
		using var profile = new ProfileRuntime<FakeJoystickDevice, FakeOutputDevice>(runtime, null, compiled.Origins)
		{
			ComputedSources = compiled.ComputedSources,
		};
		var messages = new ConcurrentQueue<string>();
		using var reporter = profile.ReportAsText(messages.Enqueue);
		_Stick.SetAxisValue(Axis.X, 0.25);
		reporter.Watch(new() { Routes = ["roll"], MaxHz = 60, Revision = 1, Controls = true });

		Assert.Equal(
			"""[{"source":"axis","available":true,"value":0.25},{"source":"button","available":true,"pressed":false},{"source":"twin","available":true,"pressed":false}]""",
			NextComputed());
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		Assert.Equal(
			"""[{"source":"button","available":true,"pressed":true},{"source":"twin","available":true,"pressed":true}]""", NextComputed());
		_Stick.SetAxisValue(Axis.X, -1.0 / 3);
		Assert.Equal("""[{"source":"axis","available":true,"value":0.33333}]""", NextComputed());

		// The route shows what it makes of it.
		Assert.Contains(messages.Concat(_Seen), static line => line.Contains("\"normalized\":0.75"));

		string NextComputed()
		{
			var clock = System.Diagnostics.Stopwatch.StartNew();
			while (clock.Elapsed < Patience.Limit)
			{
				while (messages.TryDequeue(out var line))
				{
					_Seen.Add(line);
					using var json = JsonDocument.Parse(line);
					if (json.RootElement.TryGetProperty("computed", out var computed))
					{
						return computed.GetRawText();
					}
				}

				_Fakes.TimeSource.Advance(_Frame);
				runtime.ProcessFrame();
				Thread.Sleep(1);
			}

			throw new TimeoutException("No message came.");
		}
	}

	private readonly List<string> _Seen = [];
}
