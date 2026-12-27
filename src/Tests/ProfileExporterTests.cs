using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>An exported profile has to behave exactly like the routes it was made from.</summary>
public sealed class ProfileExporterTests
{
	private const uint Out = 1;
	private static readonly ImmutableArray<Axis> Axes = [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz];

	private static AxisBinding In(Axis axis, AxisMode mode = AxisMode.Signed) => new(0, axis, mode);
	private static ButtonBinding Button(int number) => new(0, number);
	private static OutputAxisBinding To(Axis axis) => new(Out, axis);
	private static OutputButtonBinding ToButton(int number) => new(Out, number);

	private static ExportedProfile Export(IEnumerable<IConfigurableRoute> routes, params Layer[] layers) =>
		ProfileExporter.Export(new() { Name = "Test", Routes = [..routes], Layers = [..layers], Script = @"C:\Users\someone\test.cs" });

	private static void AssertSame(IConfigurableRoute[] routes, params Layer[] layers) => AssertBehavesLike(routes, routes, layers);

	private static void AssertBehavesLike(IConfigurableRoute[] sameInCode, IConfigurableRoute[] routes, params Layer[] layers)
	{
		var exported = Export(routes, layers);
		Assert.Empty(exported.Problems.Where(static problem => problem.Severity == ProblemSeverity.Error));

		// Through the text, because that is what gets stored.
		var json = ProfileJson.Write(exported.Document);
		var profile = LoadedProfile.FromDocument(ProfileJson.Parse(json));
		var ids = profile.Devices.Keys.ToDictionary(static alias => alias, static _ => 0);
		var compiled = ProfileCompiler.Compile(profile, ids);

		using var expected = new Rig(sameInCode, layers, Layer.Main);
		using var actual = new Rig(compiled.Routes, compiled.Layers, compiled.MainLayer);
		var random = new Random(1);
		var states = new HashSet<string>();
		for (var frame = 0; frame < 600; frame++)
		{
			var axis = Axes[random.Next(3)];
			var value = random.NextDouble() * 2 - 1;
			var button = random.Next(1, 9);
			var pressed = random.Next(2) == 0;
			foreach (var rig in (ReadOnlySpan<Rig>)[expected, actual])
			{
				rig.Stick.SetAxisValue(axis, value);
				rig.Stick.SetButtonState(button, pressed);
				rig.Frame();
			}

			Assert.Equal(expected.State(), actual.State());
			states.Add(expected.State());
		}

		Assert.True(states.Count > 1, "The routes never did anything, so the comparison proves nothing.");
	}

	private sealed class Rig : IDisposable
	{
		private readonly FakeDeviceManager _Fakes = new();
		private readonly IFakesOutputRuntimeContext _Runtime;
		private readonly FakeOutputDevice _Output;
		private readonly FakeInputSynthesizer _Synthesizer = new();

		public Rig(IEnumerable<IConfigurableRoute> routes, IEnumerable<Layer> layers, Layer main)
		{
			Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
			var output = _Fakes.AddOutputDevice();
			foreach (var axis in Axes)
			{
				output.AddAxis(axis);
			}

			_Output = output.AddButtons(16).Build();
			_Runtime = _Fakes.BuildRuntime(new()
			{
				Name = "test", ConnectedDevices = _Fakes.InputDevices, InputSynthesizer = _Synthesizer,
				MainLayer = main, Layers = [..layers], Routes = [..routes],
			});
		}

		public FakeJoystickDevice Stick { get; }
		public void Frame() => _Runtime.ProcessWithDefaultFrameTime();

		public string State() => string.Join(";",
			Axes.Select(axis => _Output.GetAxisValue(axis).ToString("R"))
				.Concat(Enumerable.Range(1, 16).Select(button => _Output.GetButtonState(button).ToString()))
				.Append(string.Join(",", _Synthesizer.Events)));

		public void Dispose()
		{
			_Runtime.Dispose();
			_Fakes.Dispose();
		}
	}

	[Fact]
	public void AxesAndCurves() => AssertSame(
	[
		In(Axis.X).RouteTo(To(Axis.X), scale: 0.5, modifier: new AxisCurve { Max = 0.7, Exponent = 2, LinearShare = 0.4, Saturation = 0.8 }),
		new AxisBinding(0, Axis.Y, AxisMode.Unsigned, Invert: true, Deadzone: 0.1).RouteTo(To(Axis.Y)),
		In(Axis.Z).RouteTo(To(Axis.Z), modifier: new AxisBindingWithModifier { SourceAxis = In(Axis.X), Modifier = new AxisCurve { Exponent = 3 } }),
	]);

	[Fact]
	public void BlendedAndWhenPressed()
	{
		var fine = new AxisCurve { Max = 0.2 };
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Exponent = 1.5 }, PrecisionCurve = fine, Stateful = true,
			ModifierAxes = [In(Axis.Z, AxisMode.Unsigned)], BlendFactorCurve = new AxisCurve { Exponent = 0.15 }, FactorHigh = 0.9,
			OffsetFadeStart = 0.5,
		};
		AssertSame(
		[
			In(Axis.X).RouteTo(To(Axis.X), modifier: blended),
			In(Axis.Y).RouteTo(To(Axis.Y), modifier: blended),
			In(Axis.Z).RouteTo(To(Axis.Z), modifier: new WhenButtonPressedAxisModifier
			{
				Buttons = [Button(1), Button(2)], WhenPressed = fine, WhenNotPressed = blended, Stateful = WhenButtonPressedStateful.Both,
			}),
		]);
	}

	[Fact]
	public void MergedAndFineAxis() => AssertSame(
	[
		In(Axis.X).MergeWith(In(Axis.Y), new()
		{
			OutputBinding = To(Axis.X), Mode = MergeMode.Average,
			First = new() { Scale = 0.5, Invert = true, Modifier = new AxisCurve { Exponent = 2 } },
			Second = new() { Offset = 0.1, Invert = true },
		}),
		In(Axis.Z).RouteWithFineAxis(new()
		{
			CoarseAxis = To(Axis.Z), FineAxis = To(Axis.Rz), FineAxisScale = 0.1, Invert = true, Hysteresis = 0.2, Offset = 0.05,
			SwitchAxes = [In(Axis.Y, AxisMode.Unsigned)], Modifier = new AxisCurve { Max = 0.5 },
		}),
	]);

	[Theory]
	[InlineData(Axis.Ry)]
	[InlineData(Axis.Rx)] // One axis for both directions rests in the middle.
	public void AbsoluteFromRelative(Axis decrease) => AssertSame(
	[
		In(Axis.Z).RouteAbsoluteRelative(new()
		{
			IncreaseAxis = To(Axis.Rx), DecreaseAxis = To(decrease), IncreaseResponseDeadzone = 0.02, DecreaseResponseDeadzone = 0.04,
		}),
	]);

	/// <summary>Also fails when a new option is missing in the format, the exporter or the compiler.</summary>
	[Fact]
	public void AbsoluteFromRelative_KeepsEveryOption()
	{
		var defaults = new AbsoluteRelativeAxisOptions { IncreaseAxis = To(Axis.Rx), DecreaseAxis = To(Axis.Ry) };
		object boxed = defaults; // A struct: SetValue on the variable would change a copy.
		var number = 0.01;
		foreach (var property in typeof(AbsoluteRelativeAxisOptions).GetProperties())
		{
			number += 0.01;
			object? value = property.GetValue(boxed) switch
			{
				double => number,
				bool flag => !flag,
				TimeSpan => TimeSpan.FromMilliseconds(number * 1000),
				_ => null,
			};
			if (value is not null)
			{
				property.SetValue(boxed, value);
			}
		}

		var options = (AbsoluteRelativeAxisOptions)boxed;
		Assert.NotEqual(defaults, options);
		var document = Export([In(Axis.Z).RouteAbsoluteRelative(options)]).Document;
		var profile = LoadedProfile.FromDocument(ProfileJson.Parse(ProfileJson.Write(document)));
		var compiled = ProfileCompiler.Compile(profile, profile.Devices.Keys.ToDictionary(static alias => alias, static _ => 0));

		var layered = Assert.Single(compiled.Routes);
		var route = Assert.IsType<AbsoluteRelativeAxisRoute>(layered is LayeredRoute { Route: var inner } ? inner : layered);
		Assert.Equal(options, route.Options);
	}

	[Fact]
	public void MouseAndScrollAxes() => AssertSame(
	[
		In(Axis.X).RouteToMouse(MouseDirection.X, sensitivity: 2000),
		In(Axis.Y).RouteToMouse(MouseDirection.Y, sensitivity: 700),
		In(Axis.Z).RouteToScroll(ScrollAxis.Vertical),
	]);

	[Fact]
	public void Zones() => AssertSame(
	[
		..In(Axis.X).RouteZones([new(-1, -0.5, ToButton(1)), new(0.5, 1, ToButton(2))], new() { Inverted = true }),
		new AxisSplitIntoButtons { Axis = In(Axis.Z), Outputs = [ToButton(3), new KeyTarget(NamedKey.A), ToButton(4)] },
	]);

	// Compared with the single routes: the runtime expands only one level of combined routes, so
	// AxesWithZones itself does nothing there.
	[Fact]
	public void ZonesOfSeveralAxes()
	{
		ImmutableArray<AxisZone> zones = [new(-1, -0.5, ToButton(1)), new(0.5, 1, ToButton(2))];
		AssertBehavesLike(
			[..In(Axis.X).RouteZones(zones), ..In(Axis.Y).RouteZones(zones)],
			[new GroupedSourceAxes { SourceAxes = [In(Axis.X), In(Axis.Y)] }.RouteZones(zones)]);
	}

	[Fact]
	public void MacrosAndLayers()
	{
		var combat = new Layer("Combat Mode!") { HideSameTarget = true, OnActivated = [ToButton(9).Press()], OnDeactivated = [ToButton(9).Release()] };
		var landing = new Layer("landing", combat) { HideSameSource = false };
		AssertSame(
		[
			Button(1).RouteTo(ToButton(1)),
			Button(1).RouteTo(ToButton(2)).In(combat),
			Button(2).RouteTo(ToButton(3)).In("LANDING"),
			Button(3).CycleLayers(Layer.Main, combat, "landing"),
			Button(4).UseLayer(landing, inverted: true),
			new ButtonMacroRoute
			{
				Binding = Button(5), Reentry = MacroReentry.QueueUntilDone,
				OnPress =
				[
					ToButton(5).Press(), Macros.PressKey(NamedKey.B), Macros.PressMouseButton(OutputMouseButton.Left),
					Macros.MoveMouse(3, -4), Macros.MoveMouseTo(0.25, 0.75), Macros.Scroll(ScrollDirection.Down, 3), Macros.Scroll(ScrollDirection.Left),
				],
				OnRelease =
				[
					ToButton(5).Release(), Macros.ReleaseKey(NamedKey.B), Macros.ReleaseMouseButton(OutputMouseButton.Left),
					Macros.ActivateLayer(combat), Macros.DeactivateLayer(combat), Macros.CycleLayers(landing, Layer.Main),
				],
			},
		], combat, landing);
	}

	[Fact]
	public void DuplicateRoute_IsWrittenOnce()
	{
		var document = Export([In(Axis.X).RouteTo(To(Axis.X)), In(Axis.X).RouteTo(To(Axis.X))]).Document;
		Assert.Single(document.Routes!.Value);
	}

	[Fact]
	public void SharedModifier_BecomesOneCurve_EqualOnesStayApart()
	{
		var shared = new AxisCurve { Exponent = 2 };
		var exported = Export(
		[
			In(Axis.X).RouteTo(To(Axis.X), modifier: shared),
			In(Axis.Y).RouteTo(To(Axis.Y), modifier: shared),
			In(Axis.Z).RouteTo(To(Axis.Z), modifier: new AxisCurve { Exponent = 2 }),
		]).Document;

		var curve = Assert.Single(exported.Curves!);
		Assert.Equal("X, Y", curve.Value.Name);
		Assert.True(curve.Value.AutoName);
		Assert.Equal(["ref", "ref", "curve"], exported.Routes!.Value.Cast<AxisRouteDto>()
			.Select(static route => route.Modifier is CurveReferenceDto ? "ref" : "curve"));
	}

	[Fact]
	public void Ids_SurviveOtherChanges()
	{
		IConfigurableRoute first = In(Axis.X).RouteTo(To(Axis.X), modifier: new AxisCurve { Max = 0.5 });
		IConfigurableRoute changed = In(Axis.X).RouteTo(To(Axis.X), modifier: new AxisCurve { Max = 0.9 });

		var before = Export([first]).Document.Routes!.Value[0].Id;
		var after = Export([Button(1).RouteTo(ToButton(1)), changed]).Document.Routes!.Value[1].Id;

		Assert.Equal(before, after);
	}

	private sealed record MyModifier : IAxisModifier
	{
		public void FillDevices(ICollection<int> deviceIds) { }
		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => throw new NotSupportedException();
	}

	[Fact]
	public void UnknownModifier_LeavesAPlaceholder()
	{
		var exported = Export([In(Axis.X).RouteTo(To(Axis.X), modifier: new MyModifier())]);

		Assert.False(exported.IsComplete);
		var placeholder = Assert.IsType<UnsupportedModifierDto>(Assert.IsType<AxisRouteDto>(exported.Document.Routes!.Value[0]).Modifier);
		Assert.Equal(nameof(MyModifier), placeholder.Description);
	}

	[Fact]
	public void Script_IsStoredWithoutItsPath() =>
		Assert.Equal("test.cs", Export([Button(1).RouteTo(ToButton(1))]).Document.Origin!.Script);

	[Fact]
	public void Names_AreTakenFromTheGenerator()
	{
		DeclaredInputDevices.Register(71, "VPC Stick", Guid.Parse("00000071-0000-0000-0000-504944564944"), Guid.Empty);
		DeclaredControlNames.RegisterInput(71, static () => new() { Name = "RightStick", Axes = [(Axis.Slider1, "BrakeLever")], Buttons = [(2, "Trigger")] });
		DeclaredControlNames.RegisterOutput(71, static () => new() { Name = "VJoy1", Buttons = [(1, "Fire")] });

		var document = Export([new AxisBinding(71, Axis.Slider1).RouteTo(new OutputAxisBinding(71, Axis.X))]).Document;

		var device = document.Devices!["rightStick"];
		Assert.Equal("BrakeLever", device.Axes!["slider1"].Name);
		Assert.Equal("Trigger", device.Buttons!["2"].Name);
		Assert.Equal("Fire", document.Outputs!["vJoy1"].ButtonNames!["1"]);
	}

	[Fact]
	public void Command_WritesOnceAndReportsPlaceholders()
	{
		var folder = Directory.CreateTempSubdirectory("sharpsticks-export");
		try
		{
			var path = Path.Combine(folder.FullName, "out.json");
			var source = new ProfileExportSource { Name = "Test", Routes = [In(Axis.X).RouteTo(To(Axis.X))] };
			var custom = source with { Routes = [In(Axis.X).RouteTo(To(Axis.X), modifier: new MyModifier())] };

			Assert.Equal(ExportCommand.Complete, Run([path], source, out _, out _));
			ProfileJson.Parse(File.ReadAllText(path));
			Assert.Equal(ExportCommand.Failed, Run([path], source, out _, out _));
			Assert.Equal(ExportCommand.Incomplete, Run([path, "--force"], custom, out _, out var messages));
			Assert.Contains(nameof(MyModifier), messages);
			Assert.Equal(ExportCommand.Complete, Run(["-"], source, out var output, out _));
			ProfileJson.Parse(output);
			Assert.Equal(ExportCommand.WrongUsage, Run(["--what"], source, out _, out _));
		}
		finally
		{
			folder.Delete(recursive: true);
		}

		static int Run(string[] args, ProfileExportSource source, out string output, out string messages)
		{
			using var outputWriter = new StringWriter();
			using var messageWriter = new StringWriter();
			var code = ExportCommand.Run(args, () => source, outputWriter, messageWriter);
			output = outputWriter.ToString();
			messages = messageWriter.ToString();
			return code;
		}
	}
}
