using System.Buffers;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Globals.Extensions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Types with [DeriveConfig] in profiles, with the code that the generator writes for this project.</summary>
public sealed class CustomTypeTests
{
	// ---- The types --------------------------------------------------------------------------------

	internal enum Strength
	{
		Off,
		VeryStrong,
	}

	/// <summary>One setting of each kind. Never run.</summary>
	[DeriveConfig("test.everything")]
	[DisplayName("Everything")]
	[Description("Has it all.")]
	internal sealed record Everything : IAxisModifier
	{
		private readonly double _Refusing;

		[Ratio(Step = 0.05), DisplayName("The ratio"), Description("A tip.")] public double Ratio { get; init; } = 0.5;
		[AxisPosition] public double Position { get; init; }
		[AxisPosition(Unsigned = true)] public double Travel { get; init; }
		[Exponent(Max = 5)] public required double Exponent { get; init; }
		[Factor] public double Factor { get; init; } = 1;
		[MouseCounts] public int Counts { get; init; } = 500;
		[PerSecond] public double? Speed { get; init; }
		[Duration(Max = 2000), AdvancedSetting] public TimeSpan Delay { get; init; } = TimeSpan.FromSeconds(0.25);
		public double Plain { get; init; }
		public int Whole { get; init; } = -3;
		public uint Positive { get; init; }
		public bool Flag { get; init; } = true;
		public string Text { get; init; } = "a \"b\"";
		public Strength Strength { get; init; } = Strength.VeryStrong;
		public Key? Key { get; init; }
		public MouseButton? Mouse { get; init; }
		public InputDeviceRef? Input { get; init; }
		[InputDevice] public int? InputId { get; init; }
		[InputDevice] public string? InputName { get; init; }
		public OutputDeviceRef? Output { get; init; }
		[OutputDevice] public uint? OutputId { get; init; }
		[OutputDevice] public string? OutputName { get; init; }
		[ButtonNumber(nameof(Output))] public int OutputButton { get; init; }
		[LayerName] public string? Layer { get; init; }
		public LayerReference? OtherLayer { get; init; }
		public BlendedAxisCurve? Blended { get; init; }
		public WhenButtonPressedAxisModifier? Switched { get; init; }
		[ProcessName] public string? Program { get; init; }
		public IAxisModifier? Any { get; init; }
		public AxisCurve? Curve { get; init; }
		public ImmutableArray<IAxisModifier> Several { get; init; } = [];
		public AxisBinding? Axis { get; init; }
		[AxisInput(MouseMode = MouseAxisMode.Delta)] public MouseAxisBinding? Movement { get; init; }
		public IButtonSource? Button { get; init; }
		public ButtonTarget? Target { get; init; }
		[Ratio] public ImmutableArray<double> Ratios { get; init; } = [];
		[ConfigName("oldName")] public int Renamed { get; init; }
		[ConfigIgnore] public object? Ignored { get; init; }
		public double Computed => Ratio * 2;

		public double Refusing
		{
			get => _Refusing;
			init => _Refusing = value < 100 ? value : throw new ArgumentException("Too much.");
		}

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => throw new NotSupportedException();
	}

	/// <summary>Presses a button several times, and a key along with it.</summary>
	[DeriveConfig("test.burst")]
	internal sealed record Burst : IMacroAction
	{
		public required OutputButtonBinding Button { get; init; }
		public int Times { get; init; } = 2;
		public TimeSpan Hold { get; init; } = TimeSpan.FromMilliseconds(20);
		public Key? Along { get; init; }

		public void FillOutputs(ICollection<OutputButtonBinding> outputs) => outputs.Add(Button);

		public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext) => new Runtime(this,
			runtimeContext.TryGetOutputStateIndex(Button) ?? throw new InvalidOperationException("The button is not there."),
			runtimeContext.InputSynthesizer);

		private sealed class Runtime(Burst burst, OutputButtonStateIndex button, IInputSynthesizer? synthesizer) : IRuntimeMacroAction
		{
			private int _Step;
			private long _Next;

			public MacroStatus Step(MacroContext ctx)
			{
				// Not WaitUntil: the macro goes on with its next step after that.
				if (_Step > 0 && ctx.Now < _Next)
				{
					return MacroStatus.RunAgainNextFrame;
				}

				if (_Step == burst.Times * 2)
				{
					_Step = 0;
					return MacroStatus.Done;
				}

				if (_Step++ % 2 == 0)
				{
					ctx.Press(button);
					if (burst.Along is { } key)
					{
						synthesizer!.KeyDown(key);
						synthesizer.KeyUp(key);
					}
				}
				else
				{
					ctx.Release(button);
				}

				_Next = ctx.DeadlineFromNow(burst.Hold);
				return MacroStatus.RunAgainNextFrame;
			}
		}
	}

	/// <summary>Presses a button that none of its settings names.</summary>
	[DeriveConfig("test.hiddenButton")]
	internal sealed record HiddenButton : IMacroAction
	{
		public int Number { get; init; } = 3;
		public void FillOutputs(ICollection<OutputButtonBinding> outputs) => outputs.Add(new(1, Number));

		public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext) => throw new NotSupportedException();
	}

	// ---- Helpers ----------------------------------------------------------------------------------

	private static string Modifier(string type, string values, string more = "") =>
		$$""", "modifier": { "kind": "custom", "type": "{{type}}"{{more}}, "values": { {{values}} } }""";

	private static string Macro(string step) =>
		$$"""
		{ "kind": "macro", "id": "burst", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 }, "onPress": [ {{step}} ] }
		""";

	private static string[] Problems(string json, CustomKinds? kinds = null) =>
		[..ProfileValidator.Validate(Load(json), kinds ?? CustomTypes.All).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	private static CompiledProfile Compile(string json)
	{
		var profile = Load(json);
		return ProfileCompiler.Compile(profile, DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows), CustomTypes.All);
	}

	private static ExportedProfile Export(params IConfigurableRoute[] routes) =>
		ProfileExporter.Export(new() { Name = "Test", Routes = [..routes], CustomTypes = CustomTypes.All });

	private static T ModifierOf<T>(CompiledProfile profile) where T : IAxisModifier =>
		Assert.IsType<T>(Assert.IsType<AxisRoute>(profile.Routes[0]).Modifier);

	private sealed class Rig : IDisposable
	{
		private readonly FakeDeviceManager _Fakes = new();
		private readonly FakeInputSynthesizer _Synthesizer = new();
		private readonly FakeOutputDevice _Output;
		private readonly IFakesOutputRuntimeContext _Runtime;

		public Rig(IEnumerable<IConfigurableRoute> routes)
		{
			Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).Build();
			_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
			_Runtime = _Fakes.BuildRuntime(new()
			{
				Name = "test", ConnectedDevices = _Fakes.InputDevices, InputSynthesizer = _Synthesizer, Routes = [..routes],
			});
		}

		public FakeJoystickDevice Stick { get; }
		public FakeMouse Mouse => _Fakes.HostInput.Mouse;
		public FakeKeyboard Keyboard => _Fakes.HostInput.Keyboard;
		public void Frame() => _Runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));

		public string State() => _Output.GetAxisValue(Axis.X).ToString("R") + " "
			+ string.Concat(Enumerable.Range(1, 16).Select(button => _Output.GetButtonState(button) ? "1" : "0"))
			+ " " + string.Join(',', _Synthesizer.Events);

		public void Dispose()
		{
			_Runtime.Dispose();
			_Fakes.Dispose();
		}
	}

	/// <summary>The routes from code, from a profile written by hand, and from the export of the code.</summary>
	private static void AssertSame(string json, IConfigurableRoute route)
	{
		var exported = Export(route);
		Assert.Empty(exported.Problems.Where(static problem => problem.Severity == ProblemSeverity.Error));
		var again = LoadedProfile.FromDocument(ProfileJson.Parse(ProfileJson.Write(exported.Document)));
		var ids = again.Devices.Keys.ToDictionary(static alias => alias, static _ => 0);

		using var fromCode = new Rig([route]);
		using var fromProfile = new Rig(Compile(json).Routes);
		using var fromExport = new Rig(ProfileCompiler.Compile(again, ids, CustomTypes.All).Routes);
		var random = new Random(1);
		var states = new HashSet<string>();
		for (var frame = 0; frame < 600; frame++)
		{
			var axis = random.NextDouble() * 2 - 1;
			var (button, pressed) = (random.Next(1, 9), random.Next(2) == 0);
			var movement = random.Next(3) == 0 ? random.Next(-200, 201) : 0;
			var reset = random.Next(12) == 0;
			foreach (var rig in (ReadOnlySpan<Rig>)[fromCode, fromProfile, fromExport])
			{
				rig.Stick.SetAxisValue(Axis.X, axis);
				rig.Stick.SetButtonState(button, pressed);
				rig.Mouse.Move(movement, 0);
				rig.Keyboard.SetKey(NamedKey.R, reset);
				rig.Frame();
			}

			Assert.Equal(fromCode.State(), fromProfile.State());
			Assert.Equal(fromCode.State(), fromExport.State());
			states.Add(fromCode.State());
		}

		Assert.True(states.Count > 20, "Hardly anything happened, so the comparison proves nothing.");
	}

	// ---- Faithfulness -----------------------------------------------------------------------------

	[Fact]
	public void AModifier_DoesTheSameAsInCode() => AssertSame(
		Json(AxisRoute(extra: Modifier("globals.mouseAssist",
			"""
			"mouseDelta": { "kind": "mouseAxis", "axis": "x", "mode": "delta", "countsPerUnit": 1500 },
			"limit": 0.5, "stickCurve": { "kind": "curve", "exponent": 1.5 }, "reset": { "kind": "key", "key": "R" }
			"""))),
		new AxisRoute
		{
			Source = new AxisBinding(0, Axis.X, AxisMode.Signed),
			OutputBinding = new(1, Axis.X),
			Modifier = new MouseAssist
			{
				MouseDelta = Mouse.X.AsDelta(1500), Limit = 0.5, StickCurve = new AxisCurve { Exponent = 1.5 }, Reset = new KeyBinding(NamedKey.R),
			},
		});

	[Fact]
	public void AMacroStep_DoesTheSameAsInCode() => AssertSame(
		Json(Macro(
			"""
			{ "kind": "custom", "type": "test.burst",
			  "values": { "button": { "kind": "outputButton", "output": "vjoy", "button": 7 }, "times": 3, "holdMs": 15, "along": "A" } },
			{ "kind": "press", "output": "vjoy", "button": 2 }
			""")),
		new ButtonMacroRoute
		{
			Binding = new ButtonBinding(0, 1),
			OnPress =
			[
				new Burst { Button = new(1, 7), Times = 3, Hold = TimeSpan.FromMilliseconds(15), Along = NamedKey.A },
				Macros.Press(new OutputButtonBinding(1, 2)),
			],
		});

	// ---- Settings ---------------------------------------------------------------------------------

	[Fact]
	public void SettingsThatAreLeftOut_KeepTheirDefaults()
	{
		var modifier = ModifierOf<Everything>(Compile(Json(AxisRoute(extra: Modifier("test.everything", "\"exponent\": 2")))));

		// Lists are compared by reference, and both are the same empty one.
		Assert.Equal(new() { Exponent = 2 }, modifier);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AllSettings_SurviveARoundTrip(bool isChained)
	{
		// As in a program that only has the lists of others.
		var kinds = isChained ? CustomKinds.Create([], [CustomKinds.Create([], [CustomTypes.All]), CustomTypes.All]) : CustomTypes.All;
		Assert.Equal(CustomTypes.All.Count, kinds.Count);
		var original = new Everything
		{
			Ratio = 0.25, Position = -0.5, Travel = 0.75, Exponent = 1.5, Factor = -2, Counts = 700, Speed = 3, Delay = TimeSpan.FromMilliseconds(12.5),
			Plain = 1e6, Whole = 42, Positive = uint.MaxValue, Flag = false, Text = "ü", Strength = Strength.Off, Key = NamedKey.Q,
			Mouse = NamedMouseButton.Right, Input = new(0), InputId = 0, InputName = "Named stick", Output = new(1), OutputId = 1, OutputName = "output1", OutputButton = 4,
			Layer = "Landing gear", Program = "game.exe", Any = new WhenButtonPressedAxisModifier
			{
				Buttons = [new ButtonBinding(0, 2)], WhenPressed = new AxisCurve { Max = 0.5 }, WhenNotPressed = null,
			},
			OtherLayer = "main",
			Blended = new() { NormalCurve = new AxisCurve { Max = 0.7 }, PrecisionCurve = new AxisCurve { Max = 0.2 }, ModifierAxes = [new AxisBinding(0, Axis.Z, AxisMode.Signed)] },
			Switched = new() { Buttons = [new ButtonBinding(0, 3)], WhenPressed = new AxisCurve { Max = 0.6 }, WhenNotPressed = null },
			Curve = new() { Exponent = 3 }, Several = [new AxisCurve { Max = 0.1 }, new Everything { Exponent = 4 }],
			Axis = new(0, Axis.Y, AxisMode.Signed), Movement = Mouse.Y.AsDelta(10), Button = new MouseButtonBinding(NamedMouseButton.Left),
			Target = new KeyTarget(NamedKey.B), Ratios = [0.1, 0.9], Renamed = 5, Ignored = "lost", Refusing = 99,
		};
		var route = new AxisRoute { Source = new AxisBinding(0, Axis.X, AxisMode.Signed), OutputBinding = new(1, Axis.X), Modifier = original };
		var layers = ImmutableArray.Create(new Layer("Landing gear"));

		var first = ProfileExporter.Export(new() { Name = "Test", Routes = [route], Layers = layers, CustomTypes = kinds });
		// The output has no buttons that a route presses, so the profile doesn't know of button 4.
		Assert.Equal(["output.button"], first.Problems.Where(static problem => problem.Severity == ProblemSeverity.Error).Select(static problem => problem.Code));

		var document = first.Document with
		{
			Outputs = first.Document.Outputs!.ToImmutableSortedDictionary(static pair => pair.Key, static pair => pair.Value with { ButtonCount = 8 }),
		};
		var profile = LoadedProfile.FromDocument(ProfileJson.Parse(ProfileJson.Write(document)));
		// The device without an id was only named, so its product name is what comes back.
		var ids = profile.Devices.Keys.Select(static (alias, index) => (alias, index))
			.ToDictionary(static pair => pair.alias, static pair => pair.alias == "namedStick" ? 9 : 0);
		var identified = profile with
		{
			Devices = profile.Devices.ToImmutableSortedDictionary(static pair => pair.Key, static pair => pair.Value with
			{
				Identities = pair.Value.Identities ?? ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty
					.Add(DeviceMatching.CurrentPlatform!, new() { ProductName = "Stick" }),
			}),
		};
		var result = ModifierOf<Everything>(ProfileCompiler.Compile(identified, ids, kinds));

		Assert.Equal(original.Ratios, result.Ratios);
		Assert.Equal(original.Several[0], result.Several[0]);
		Assert.Equal(4, Assert.IsType<Everything>(result.Several[1]).Exponent);
		var switched = Assert.IsType<WhenButtonPressedAxisModifier>(result.Any);
		Assert.Equal(new AxisCurve { Max = 0.5 }, switched.WhenPressed);
		Assert.Equal(
			original with
			{
				Ratios = [], Several = [], Any = null, Blended = null, Switched = null, Ignored = null, Layer = document.Layers!.Value[1].Id,
				// Which device the number was for is known from the profile.
				Input = new(0) { Identity = new() { ProductName = "Stick", ProductGuid = Guid.Empty } },
			},
			result with { Ratios = [], Several = [], Any = null, Blended = null, Switched = null });
		Assert.Equal(new AxisCurve { Max = 0.7 }, result.Blended!.NormalCurve);
		Assert.Equal(new AxisCurve { Max = 0.6 }, result.Switched!.WhenPressed);
		var second = ProfileJson.Write(ProfileExporter.Export(new()
		{
			Name = "Test", Routes = [route with { Modifier = result with { Layer = original.Layer } }], Layers = layers, CustomTypes = kinds,
		}).Document);
		Assert.Equal(ProfileJson.Write(first.Document), second);
	}

	[Theory]
	[InlineData("", "value.missing @ exponent")]
	[InlineData("\"exponent\": null", "value.missing @ exponent")]
	[InlineData("\"exponent\": 0", "value.range @ exponent")]
	[InlineData("\"exponent\": 5.5", "value.range @ exponent")]
	[InlineData("\"exponent\": \"2\"", "value.type @ exponent")]
	[InlineData("\"exponent\": 1, \"Ratio\": 1", "value.unknown @ Ratio")]
	[InlineData("\"exponent\": 1, \"ratio\": 1.01", "value.range @ ratio")]
	[InlineData("\"exponent\": 1, \"travel\": -0.1", "value.range @ travel")]
	[InlineData("\"exponent\": 1, \"counts\": 1.5", "value.type @ counts")]
	[InlineData("\"exponent\": 1, \"positive\": -1", "value.range @ positive")]
	[InlineData("\"exponent\": 1, \"delayMs\": 2001", "value.range @ delayMs")]
	[InlineData("\"exponent\": 1, \"flag\": 1", "value.type @ flag")]
	[InlineData("\"exponent\": 1, \"strength\": \"VeryStrong\"", "value.option @ strength")]
	[InlineData("\"exponent\": 1, \"key\": \"NoSuchKey\"", "value.type @ key")]
	[InlineData("\"exponent\": 1, \"input\": \"nothing\"", "device.unknown @ input")]
	[InlineData("\"exponent\": 1, \"outputId\": \"nothing\"", "output.unknown @ outputId")]
	[InlineData("\"exponent\": 1, \"outputName\": \"nothing\"", "output.unknown @ outputName")]
	[InlineData("\"exponent\": 1, \"outputName\": 1", "value.type @ outputName")]
	[InlineData("\"exponent\": 1, \"output\": \"vjoy\", \"outputButton\": 17", "output.button @ outputButton")]
	[InlineData("\"exponent\": 1, \"layer\": \"nothing\"", "layer.unknown @ layer")]
	[InlineData("\"exponent\": 1, \"ratios\": 1", "value.type @ ratios")]
	[InlineData("\"exponent\": 1, \"ratios\": [ 0, 2 ]", "value.range @ ratios[1]")]
	[InlineData("\"exponent\": 1, \"any\": { \"kind\": \"nothing\" }", "value.type @ any")]
	[InlineData("\"exponent\": 1, \"any\": { \"max\": 1 }", "value.type @ any")]
	[InlineData("\"exponent\": 1, \"any\": { \"kind\": \"curve\", \"exponent\": -1 }", "value.range @ any.exponent")]
	[InlineData("\"exponent\": 1, \"any\": { \"kind\": \"custom\", \"type\": \"test.everything\", \"values\": {} }", "value.missing @ any.values.exponent")]
	[InlineData("\"exponent\": 1, \"any\": { \"kind\": \"ref\", \"curve\": \"nothing\" }", "curve.unknown @ any")]
	[InlineData("\"exponent\": 1, \"curve\": { \"kind\": \"axisValue\", \"source\": { \"kind\": \"axis\", \"device\": \"stick\", \"axis\": \"y\" } }", "value.kind @ curve")]
	[InlineData("\"exponent\": 1, \"movement\": { \"kind\": \"mouseAxis\", \"axis\": \"x\" }", "value.kind @ movement.mode")]
	[InlineData("\"exponent\": 1, \"axis\": { \"kind\": \"mouseAxis\", \"axis\": \"x\" }", "value.kind @ axis")]
	[InlineData("\"exponent\": 1, \"target\": { \"kind\": \"outputButton\", \"output\": \"vjoy\", \"button\": 17 }", "output.button @ target.button")]
	[InlineData("\"exponent\": 1, \"refusing\": 100", "value.refused @ refusing")]
	public void BadSettings_AreReportedWithTheirPath(string values, string expected)
	{
		var problem = Assert.Single(Problems(Json(AxisRoute(extra: Modifier("test.everything", values)))));

		var (code, path) = (expected.Split(" @ ")[0], expected.Split(" @ ")[1]);
		Assert.StartsWith($"{code} @ routes[0].modifier.values.{path}", problem);
		Assert.Throws<ProfileException>(() => Compile(Json(AxisRoute(extra: Modifier("test.everything", values)))));
	}

	[Fact]
	public void AnOutputAsText_IsItsIdInTheProfile() => Assert.Equal("vjoy",
		ModifierOf<Everything>(Compile(Json(AxisRoute(extra: Modifier("test.everything", "\"exponent\": 2, \"outputName\": \"vjoy\""))))).OutputName);

	/// <summary>One that no route uses is in the profile then. One that nothing knows is an error at its setting.</summary>
	[Theory]
	[InlineData("OUTPUT7", "output7", true)]
	[InlineData("gone", "gone", false)]
	public void AnOutputAsTextInCode_BringsTheOutputWithIt(string id, string expected, bool isThere)
	{
		var route = new AxisRoute { Source = new AxisBinding(0, Axis.X, AxisMode.Signed), OutputBinding = new(1, Axis.X), Modifier = new Everything { Exponent = 2, OutputName = id } };
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", Routes = [route], CustomTypes = CustomTypes.All,
			ConnectedOutputs = [new() { DeviceId = 7, Axes = [Axis.X], ButtonCount = 8 }],
		});
		var modifier = Assert.IsType<CustomModifierDto>(Assert.IsType<AxisRouteDto>(Assert.Single(exported.Document.Routes.OrEmpty())).Modifier);
		Assert.Equal(expected, modifier.Values["outputName"]!.GetValue<string>());
		Assert.Equal(isThere, exported.Document.Outputs!.ContainsKey(expected));
		Assert.Equal(isThere ? [] : ["output.unknown"], exported.Problems.Where(static problem => problem.Severity == ProblemSeverity.Error).Select(static problem => problem.Code));
	}

	[Fact]
	public void ARefusalInside_IsReportedOnceAtItsOwnPlace() => Assert.Equal(
		["value.refused @ routes[0].modifier.values.any.values.refusing"],
		Problems(Json(AxisRoute(extra: Modifier("test.everything",
			"""
			"exponent": 1, "any": { "kind": "custom", "type": "test.everything", "values": { "exponent": 1, "refusing": 100 } }
			""")))));

	/// <summary>
	/// An editor checks again with each change, so a source that many others are made from must not be made again for each of
	/// them. That is counted, because the time depends on what else the PC does.
	/// </summary>
	[Theory]
	[InlineData(-1)]
	[InlineData(20)]
	public void SourcesThatReadEachOther_AreMadeTwiceAtMost(int refused)
	{
		const int count = 40;
		var made = 0;
		var kinds = CustomKinds.Create([new()
		{
			Schema = new()
			{
				Type = "test.next", Category = CustomCategories.Source, Output = CustomOutputs.Button,
				Properties = [new() { Name = "button", Value = CustomValueKinds.ButtonSource, Required = true }, new() { Name = "number", Value = CustomValueKinds.Integer }],
			},
			Create = values =>
			{
				made++;
				return values.Get("number").Number() == refused ? throw new ArgumentException("No.") : values.Get("button").ButtonSource<IButtonSource>().Toggled();
			},
		}]);
		var sources = string.Join(", ", Enumerable.Range(0, count).Select(static number =>
			$$"""
			"s{{number}}": { "type": "test.next", "settings": { "number": {{number}}, "button": {{(number == 0
				? """{ "kind": "button", "device": "stick", "button": 1 }"""
				: $$"""{ "kind": "computed", "source": "s{{number - 1}}" }""")}} } }
			"""));

		var problems = ProfileValidator.Validate(Load(Json().Replace("\"curves\": {", $"\"computed\": {{ {sources} }}, \"curves\": {{")), kinds);

		if (refused < 0)
		{
			// Once for the look at it, and once for all that read it. Nothing reads the last one.
			Assert.Empty(problems);
			Assert.Equal(2 * count - 1, made);
			return;
		}

		// Reported once, at the one that refuses.
		Assert.Equal($"computed.s{refused}.settings.number", Assert.Single(problems).Path);
	}
	[Fact]
	public void ACurveInsideItself_IsFound() => Assert.Contains(
		Problems(Json(AxisRoute(extra: """, "modifier": { "kind": "ref", "curve": "loop" }"""), curves:
			"""
			"loop": { "kind": "custom", "type": "test.everything", "values": { "exponent": 1, "any": { "kind": "ref", "curve": "loop" } } }
			""")),
		static problem => problem.StartsWith("curve.", StringComparison.Ordinal));

	// ---- Unknown types ----------------------------------------------------------------------------

	[Fact]
	public void UnknownTypes_AreReportedAndKept()
	{
		var json = Json(string.Join(",", AxisRoute(extra: Modifier("other.thing", """ "a": [ 1, { "b": null } ] """)),
			Macro("""{ "kind": "custom", "type": "other.step", "values": { "c": 1.50 } }""")));

		Assert.Equal(["modifier.custom.unknown @ routes[0].modifier", "action.custom.unknown @ routes[1].onPress[0]"], Problems(json));

		var routes = JsonNode.Parse(ProfileJson.Write(ProfileJson.Parse(json)))!["routes"]!;
		Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "a": [ 1, { "b": null } ] }"""), routes[0]!["modifier"]!["values"]));
		Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "kind": "custom", "type": "other.step", "values": { "c": 1.50 } }"""),
			routes[1]!["onPress"]![0]));
	}

	[Fact]
	public void ATypeInTheWrongPlace_IsUnknown() => Assert.Equal(
		["modifier.custom.unknown @ routes[0].modifier", "action.custom.unknown @ routes[1].onPress[0]"],
		Problems(Json(string.Join(",", AxisRoute(extra: Modifier("test.burst", "")),
			Macro("""{ "kind": "custom", "type": "test.everything", "values": { "exponent": 1 } }""")))));

	[Fact]
	public void Descriptions_AreEnoughToCheckButNotToRun()
	{
		var described = CustomKinds.FromSchemas(CustomTypes.All.Select(static kind => kind.Schema));
		var good = Json(AxisRoute(extra: Modifier("test.everything", "\"exponent\": 1")));
		var bad = Json(AxisRoute(extra: Modifier("test.everything", "\"exponent\": -1")));

		Assert.Empty(Problems(good, described));
		Assert.Equal(["value.range @ routes[0].modifier.values.exponent"], Problems(bad, described));
		var exception = Assert.Throws<ProfileException>(() => ProfileCompiler.Compile(Load(good), new Dictionary<string, int> { ["stick"] = 0 }, described));
		Assert.Equal("modifier.custom.unknown", Assert.Single(exception.Problems).Code);
	}

	[Fact]
	public void Packages_KeepEqualNamesApart()
	{
		var packaged = CustomTypes.All.InPackage("Demo.Everything", "1.2.0");
		CustomKinds both = [..CustomTypes.All, ..packaged];
		var json = Json(AxisRoute(extra: Modifier("test.everything", "\"exponent\": 1", """, "package": "demo.everything" """)))
			.Replace("\"name\": \"Test profile\",", """ "name": "Test profile", "packages": [ { "id": "Demo.Everything", "version": "1.2.0" } ],""");

		Assert.Empty(Problems(json, both));
		Assert.Equal(["modifier.custom.unknown @ routes[0].modifier"], Problems(json, CustomTypes.All));

		// The same type may come twice, but another one with its name may not.
		Assert.Equal(CustomTypes.All.Count, CustomKinds.Create([..CustomTypes.All, ..CustomTypes.All]).Count);
		var kind = CustomTypes.All.Find<Everything>()!;
		var other = CustomTypes.All.Find<HiddenButton>()!;
		var impostor = other with { Schema = other.Schema with { Type = kind.Schema.Type } };
		Assert.Throws<ArgumentException>(() => CustomKinds.Create([kind, impostor]));
		Assert.Throws<ArgumentException>(() => CustomKinds.Create([impostor], [CustomTypes.All]));

		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", CustomTypes = packaged,
			Routes = [new AxisRoute { Source = new AxisBinding(0, Axis.X), OutputBinding = new(1, Axis.X), Modifier = new Everything { Exponent = 1 } }],
		});
		Assert.Equal(new PackageDto { Id = "Demo.Everything", Version = "1.2.0" }, Assert.Single(exported.Document.Packages!.Value));
		Assert.Null(exported.Document.Origin!.Notes);
	}

	// ---- Macro steps ------------------------------------------------------------------------------

	[Fact]
	public void AMacroStep_SaysWhichButtonsItPresses()
	{
		const string step = """{ "kind": "custom", "type": "test.hiddenButton", "values": { "number": 17 } }""";
		Assert.Equal(["output.button @ routes[0].onPress[0]"], Problems(Json(Macro(step))));
		Assert.Empty(Problems(Json(Macro(step.Replace("17", "16")))));

		var exported = Export(new ButtonMacroRoute { Binding = new ButtonBinding(0, 1), OnPress = [new HiddenButton { Number = 12 }] });
		Assert.Empty(exported.Problems.Where(static problem => problem.Severity == ProblemSeverity.Error));
		Assert.Equal(12, Assert.Single(exported.Document.Outputs!).Value.ButtonCount);
		Assert.Equal("type.custom", Assert.Single(exported.Document.Origin!.Notes!.Value).Code);
	}

	[Fact]
	public void AMacroStepsKeys_AreReleasedAfterACrash()
	{
		var document = ProfileJson.Parse(Json(Macro(
			"""
			{ "kind": "custom", "type": "test.burst",
			  "values": { "button": { "kind": "outputButton", "output": "vjoy", "button": 7 }, "along": "A" } }
			""")));

		Assert.Empty(PressableInputs.Of(document).Keys);
		Assert.True(PressableInputs.Of(document, CustomTypes.All).Keys.SetEquals([NamedKey.A]));
	}

	// ---- Export -----------------------------------------------------------------------------------

	[Fact]
	public void WithoutTheList_TheExportLeavesPlaceholders()
	{
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test",
			Routes =
			[
				new AxisRoute { Source = new AxisBinding(0, Axis.X), OutputBinding = new(1, Axis.X), Modifier = new Everything { Exponent = 1 } },
				new ButtonMacroRoute { Binding = new ButtonBinding(0, 1), OnPress = [new HiddenButton()] },
			],
		});

		Assert.Equal(["unsupported", "unsupported"], exported.Problems.Where(static problem => problem.Severity == ProblemSeverity.Error)
			.Select(static problem => problem.Code));
	}

	[Fact]
	public void ASettingThatCantBeStored_LeavesAPlaceholder()
	{
		var exported = Export(new AxisRoute
		{
			Source = new AxisBinding(0, Axis.X), OutputBinding = new(1, Axis.X), Modifier = new Everything { Exponent = 1, Factor = double.NaN },
		});

		var placeholder = Assert.IsType<UnsupportedModifierDto>(Assert.IsType<AxisRouteDto>(exported.Document.Routes!.Value[0]).Modifier);
		Assert.Equal((nameof(Everything), ProfileExporter.NotWritten), (placeholder.Description, placeholder.Reason));
	}

	[Fact]
	public void ACurveSharedWithACustomModifier_IsStoredOnce()
	{
		var shared = new AxisCurve { Exponent = 2 };
		var exported = Export(
			new AxisRoute { Source = new AxisBinding(0, Axis.X), OutputBinding = new(1, Axis.X), Modifier = shared },
			new AxisRoute { Source = new AxisBinding(0, Axis.Y), OutputBinding = new(1, Axis.Y), Modifier = new Everything { Exponent = 1, Any = shared } });

		var id = Assert.Single(exported.Document.Curves!).Key;
		var custom = Assert.IsType<CustomModifierDto>(Assert.IsType<AxisRouteDto>(exported.Document.Routes!.Value[1]).Modifier);
		Assert.True(JsonNode.DeepEquals(JsonNode.Parse($$"""{ "kind": "ref", "curve": "{{id}}" }"""), custom.Values["any"]));
	}

	// ---- Descriptions -----------------------------------------------------------------------------

	[Fact]
	public void Descriptions_SurviveJson()
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(buffer))
		{
			CustomTypes.All.WriteSchemas(writer);
		}

		using var json = JsonDocument.Parse(buffer.WrittenMemory);
		var again = new ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(again))
		{
			CustomKinds.ReadSchemas(json.RootElement).WriteSchemas(writer);
		}

		Assert.Equal(buffer.WrittenSpan, again.WrittenSpan);
		Assert.Throws<JsonException>(() => CustomKinds.ReadSchemas(JsonDocument.Parse("""[ { "category": "modifier" } ]""").RootElement));
	}

	[Fact]
	public void AnAdvancedSetting_IsOneAfterJsonToo_AndNoneFromAnOlderPackage()
	{
		var schema = CustomTypes.All.Find("test.everything")!.Schema;
		Assert.Equal(["delayMs"], Advanced(schema));

		var buffer = new ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(buffer))
		{
			CustomTypes.All.WriteSchemas(writer);
		}

		var json = Encoding.UTF8.GetString(buffer.WrittenSpan);
		// Only written if it is so.
		Assert.Single(Regex.Matches(json, "\"advanced\":"));
		Assert.Equal(["delayMs"], Advanced(Read(json)));
		Assert.Empty(Advanced(Read(json.Replace(",\"advanced\":true", string.Empty, StringComparison.Ordinal))));

		static CustomSchema Read(string json)
		{
			using var document = JsonDocument.Parse(json);
			return CustomKinds.ReadSchemas(document.RootElement).Find("test.everything")!.Schema;
		}

		static IEnumerable<string> Advanced(CustomSchema schema) => schema.Properties.Where(static setting => setting.Advanced).Select(static setting => setting.Name);
	}

	[Fact]
	public void Descriptions_SayWhatTheSettingsMean()
	{
		var schema = CustomTypes.All.Find("test.everything")!.Schema;

		Assert.Equal(("Everything", "Has it all.", CustomCategories.Modifier), (schema.Label, schema.Description, schema.Category));
		Assert.Null(schema.Find("ignored"));
		Assert.Null(schema.Find("computed"));
		Assert.NotNull(schema.Find("oldName"));
		Assert.Equal(["off", "veryStrong"], schema.Find("strength")!.Options);
		Assert.Equal("\"veryStrong\"", schema.Find("strength")!.DefaultJson);
		// For the export, which has to write the names of the code.
		Assert.Equal(("SharpSticks.Tests.CustomTypeTests.Everything", "SharpSticks.Tests.CustomTypeTests.Strength", "Renamed", null), (schema.Code, schema.Find("strength")!.Code, schema.Find("oldName")!.PropertyCode, schema.Find("ratio")!.PropertyCode));
		Assert.Equal("250", schema.Find("delayMs")!.DefaultJson);
		Assert.Equal("output", schema.Find("outputButton")!.Device);
		Assert.Equal(MouseAxisMode.Delta, schema.Find("movement")!.MouseMode);
		Assert.Equal(["curve"], schema.Find("curve")!.Accepts);
		// What its own code does with the value is unknown.
		Assert.Null(schema.Find("refusing")!.DefaultJson);
		var ratio = schema.Find("ratio")!;
		Assert.Equal(("ratio", "0.5", 0d, 1d, 0.05, "The ratio", "A tip."),
			(ratio.Value, ratio.DefaultJson, ratio.Min, ratio.Max, ratio.Step, ratio.Label, ratio.Description));
	}

	[Fact]
	public void TheExamplesForUsers_HaveDescriptions()
	{
		Assert.Equal(["mouseDelta", "limit", "stickCurve", "reset"],
			CustomTypes.All.Find("globals.mouseAssist")!.Schema.Properties.Select(static property => property.Name));
		// Their doc comments, although this project doesn't generate a documentation file.
		foreach (var name in (string[])["mouseAssist", "smooth", "steps", "chord", "randomWait", "buttonAxis", "bothPressed"])
		{
			Assert.False(string.IsNullOrEmpty(CustomTypes.All.Find($"globals.{name}")!.Schema.Description), name);
		}

		Assert.Equal("While it is pressed, only the stick counts.", CustomTypes.All.Find("globals.mouseAssist")!.Schema.Find("reset")!.Description);
		Assert.Equal("100", CustomTypes.All.Find("globals.smooth")!.Schema.Find("delayMs")!.DefaultJson);
		Assert.Equal("10", CustomTypes.All.Find("globals.steps")!.Schema.Find("count")!.DefaultJson);
	}
}
