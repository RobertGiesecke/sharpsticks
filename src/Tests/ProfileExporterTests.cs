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

		// And back to C#.
		var script = ProfileScript.Export(profile, version: "1.0.0");
		Assert.Equal(["“device0” is not assigned to a device."], script.Notes);
		Assert.DoesNotContain(" \n", script.Text);
		var written = CompiledScript.Run(script.Text);
		// A device that is called like one of these would hide it.
		Assert.Empty(System.Text.RegularExpressions.Regex.Matches(script.Text.Split("BuildAndRunAsConsole(")[1], @"(?<![\w.@]|new )([A-Z]\w*)[.(]")
			.Select(static match => match.Groups[1].Value).Except(ScriptNames.Types).Except(profile.Devices.Keys.Concat(profile.Document.Outputs!.Keys).Select(static id => new ScriptNames().Device(id, "Device"))));

		using var expected = new Rig(sameInCode, layers, Layer.Main);
		using var actual = new Rig(compiled.Routes, compiled.Layers, compiled.MainLayer);
		using var fromScript = new Rig(written.Routes, written.Layers, written.MainLayer ?? Layer.Main);
		var random = new Random(1);
		var hats = new Random(2);
		var states = new HashSet<string>();
		for (var frame = 0; frame < 600; frame++)
		{
			var axis = Axes[random.Next(3)];
			var value = random.NextDouble() * 2 - 1;
			var button = random.Next(1, 9);
			var pressed = random.Next(2) == 0;
			var (hat, direction) = (hats.Next(1, 3), hats.Next(9) is < 8 and var pushed ? (HatDirection?)pushed : null);
			foreach (var rig in (ReadOnlySpan<Rig>)[expected, actual, fromScript])
			{
				rig.Stick.SetAxisValue(axis, value);
				rig.Stick.SetButtonState(button, pressed);
				rig.Stick.SetHat(hat, direction);
				rig.Frame();
			}

			Assert.Equal(expected.State(), actual.State());
			Assert.Equal(expected.State(), fromScript.State());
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
			Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).AddHats(2).Build();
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
	public void WaysToPress() => AssertSame(
	[
		Button(1).Tapped().RouteTo(ToButton(1)),
		Button(1).HeldFor(40).RouteTo(ToButton(2)),
		Button(2).PressedTwice().RouteTo(ToButton(3)),
		Button(2).PressedOnce(60, 25).RouteTo(ToButton(4)),
		Button(3).Toggled().RouteTo(ToButton(5)),
		Button(3).ToggledOrHeld(times: new() { LongestMs = 70 }).RouteTo(ToButton(6)),
		Button(4).PressedWhile(Button(5)).RouteTo(ToButton(7)),
		Button(4).PressedWhile(Button(5).Inverted()).RouteTo(ToButton(8)),
		Button(6).PressedWhile(Button(5) & In(Axis.X).InZone(0, 1)).RouteTo(ToButton(9)),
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
	public void SeveralModifiersOneAfterTheOther()
	{
		var soft = new AxisCurve { Exponent = 2 };
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.3 }, Stateful = true, ModifierAxes = [In(Axis.Z, AxisMode.Unsigned)],
		};
		var shared = soft.Then(blended);
		AssertSame(
		[
			In(Axis.X).RouteTo(To(Axis.X), modifier: new AxisCurve { Max = 1.5 }.Then(blended).Then(soft)),
			In(Axis.Y).RouteTo(To(Axis.Y), modifier: shared),
			In(Axis.X).RouteTo(To(Axis.Z), modifier: new AxisCurve { Max = 0.8 }.Then(shared)),
			In(Axis.Y).RouteTo(To(Axis.Rx), modifier: new BlendedAxisCurve { NormalCurve = new AxisCurve { Max = 0.5 }.Then(new AxisCurve { Exponent = 3 }), PrecisionCurve = soft, ModifierAxes = [In(Axis.Z)] }),
			In(Axis.Z).RouteTo(To(Axis.Ry), modifier: new ModifierChain { Steps = [] }),
		]);
	}

	[Fact]
	public void AChain_IsWrittenAsItIsBuilt()
	{
		var (first, second, third) = (new AxisCurve { Max = 0.1 }, new AxisCurve { Max = 0.2 }, new AxisCurve { Max = 0.3 });
		var shared = second.Then(third);
		var document = Export(
		[
			In(Axis.X).RouteTo(To(Axis.X), modifier: first.Then(new AxisCurve { Max = 0.4 }.Then(new AxisCurve { Max = 0.5 }))),
			In(Axis.X).RouteTo(To(Axis.Y), modifier: new ModifierChain { Steps = [new AxisCurve { Max = 0.6 }] }),
			In(Axis.X).RouteTo(To(Axis.Z), modifier: shared),
			In(Axis.Y).RouteTo(To(Axis.Rx), modifier: new AxisCurve { Max = 0.7 }.Then(shared)),
		]).Document;

		// The steps of a chain inside a chain are steps of the outer one, and one alone needs no list.
		ModifierDto?[] modifiers = [..document.Routes!.Value.Cast<AxisRouteDto>().Select(static route => route.Modifier)];
		Assert.Equal([0.1, 0.4, 0.5], Assert.IsType<ModifierChainDto>(modifiers[0]).Steps.Cast<CurveDto>().Select(static step => step.Max));
		Assert.Equal(0.6, Assert.IsType<CurveDto>(modifiers[1]).Max);
		// A shared one stays together, under one name.
		var (id, entry) = Assert.Single(document.Curves!);
		Assert.Equal([0.2, 0.3], Assert.IsType<ModifierChainDto>(entry).Steps.Cast<CurveDto>().Select(static step => step.Max));
		Assert.Equal(new CurveReferenceDto { Curve = id }, modifiers[2]);
		Assert.Equal([new CurveDto { Max = 0.7 }, new CurveReferenceDto { Curve = id }], Assert.IsType<ModifierChainDto>(modifiers[3]).Steps);
	}

	[Fact]
	public void WhatAFineAxisDoesWithLargerValues()
	{
		FineAxisRoute Route(FineAxisOverflow overflow) => In(Axis.X).RouteWithFineAxis(new()
		{
			CoarseAxis = To(Axis.X), FineAxis = To(Axis.Rx), FineAxisScale = 0.2, SwitchAxes = [In(Axis.Y, AxisMode.Unsigned)], SwitchThreshold = 0.5, Overflow = overflow,
		});
		AssertSame([Route(FineAxisOverflow.StopAtEnd)]);
		AssertSame([Route(FineAxisOverflow.CoarseTakesOver)]);

		FineAxisOverflow? Exported(FineAxisOverflow overflow) => Assert.IsType<FineAxisRouteDto>(Assert.Single(Export([Route(overflow)]).Document.Routes!.Value)).Overflow;
		Assert.Equal(FineAxisOverflow.CoarseTakesOver, Exported(FineAxisOverflow.CoarseTakesOver));
		// What is usual stays out of the file.
		Assert.Null(Exported(FineAxisOverflow.StopAtEnd));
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
		// The id is the route's, which the export gives it.
		Assert.Equal(options, route.Options with { Id = null });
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

	[Fact]
	public void ZonesOfSeveralAxes()
	{
		ImmutableArray<AxisZone> zones = [new(-1, -0.5, ToButton(1)), new(0.5, 1, ToButton(2))];
		IConfigurableRoute grouped = new GroupedSourceAxes { SourceAxes = [In(Axis.X), In(Axis.Y)] }.RouteZones(zones);
		AssertSame([grouped]);
		AssertBehavesLike([..In(Axis.X).RouteZones(zones), ..In(Axis.Y).RouteZones(zones)], [grouped]);
	}

	[Fact]
	public void OverridesAndBlocks()
	{
		var named = Button(1).RouteTo(ToButton(1));
		var zones = new AxisSplitIntoButtons { Axis = In(Axis.Z), Outputs = [ToButton(5), ToButton(6)] };
		var roll = In(Axis.X).RouteTo(To(Axis.X));
		var mode = new Layer("mode")
		{
			Blocks =
			[
				LayerBlock.Of(roll, BlockedAxisOutput.At(0.25)), LayerBlock.Of(zones), LayerBlock.Of("by name"),
				LayerBlock.Input(In(Axis.Y), BlockedAxisOutput.Keep), LayerBlock.Input(Button(5)),
			],
		};
		var inner = new Layer("inner", mode) { Blocks = [LayerBlock.Of(Button(1).RouteTo(ToButton(3)), BlockedAxisOutput.Max)] };
		IConfigurableRoute[] routes =
		[
			named,
			Button(1).RouteTo(ToButton(2)),
			Button(4).RouteTo(ToButton(4)).In(Layer.Main) with { Id = "By Name" },
			Button(5).RouteTo(ToButton(9)),
			zones,
			roll,
			In(Axis.Y).RouteTo(To(Axis.Y)),
			Button(1).RouteTo(ToButton(3)).In(mode).Replacing(named),
			Button(2).RouteTo(ToButton(7)).In(mode).Replacing(),
			Button(2).RouteTo(ToButton(8)),
			Button(7).UseLayer(mode),
			Button(8).UseLayer(inner),
		];
		AssertSame(routes, mode, inner);

		var document = Export(routes, mode, inner).Document;
		var all = document.Routes!.Value;
		Assert.Equal([all[0].Id], all.Single(static route => route is { Layer: "mode", Replaces: { Length: 1 } }).Replaces!.Value);
		Assert.Contains(all, static route => route is { Layer: "mode", Replaces: { Length: 0 } });
		var blocks = document.Layers!.Value[1].Blocks!.Value;
		Assert.Equal((all[5].Id, BlockedAxisBehavior.Value, 0.25), (blocks[0].Route, blocks[0].Output, blocks[0].Value));
		Assert.Equal((all[4].Id, all[2].Id), (blocks[1].Route, blocks[2].Route));
		Assert.Null(document.Origin!.Notes);
	}

	[Fact]
	public void Neutral_IsKeptAtTheDevice_AndTheRoutesStillReadTheRawTravel()
	{
		var lever = In(Axis.X).FallbackTo(AxisDefault.Min);
		IConfigurableRoute[] routes =
		[
			// The first one doesn't say it.
			In(Axis.X).RouteTo(To(Axis.X), scale: 0.5),
			lever.RouteTo(To(Axis.Y)),
			In(Axis.Y).FallbackTo(-0.8).RouteTo(To(Axis.Z), modifier: new BlendedAxisCurve
			{
				NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.5 }, ModifierAxes = [lever],
			}),
			In(Axis.Y).FallbackTo(0.5).RouteTo(To(Axis.Rx)),
		];
		AssertSame(routes);

		var document = Export(routes).Document;
		var axes = Assert.Single(document.Devices!).Value.Axes!;
		Assert.Equal(NeutralKind.Min, axes["x"].Neutral!.Kind);
		Assert.Equal((NeutralKind.Value, -0.8), (axes["y"].Neutral!.Kind, axes["y"].Neutral!.Value));
		Assert.Equal([AxisBase.Raw, AxisBase.Raw, null, null], document.Routes!.Value.Cast<AxisRouteDto>().Select(static route => ((DeviceAxisSourceDto)route.Source).Base));
		var note = Assert.Single(document.Origin!.Notes!.Value);
		Assert.Equal(("neutral.differs", "the neutral position 0.5 of 'Y', because another route says -0.8"), (note.Code, note.Text));
	}

	/// <summary>From a script to a profile, to what runs, and back to a script.</summary>
	[Theory]
	[InlineData("Hold for gimbals")]
	[InlineData("\"Quoted\" \\ name")]
	[InlineData("  ")]
	[InlineData(null)]
	public void TheNameOfAComplexRoute_GoesAlong(string? name)
	{
		var kept = string.IsNullOrWhiteSpace(name) ? null : name;
		var route = Button(5).ComplexRoute(new() { Name = name, OnPress = [ToButton(5).Press()] });
		Assert.Equal(name, route.Name);

		var json = ProfileJson.Write(Export([route]).Document);
		Assert.Equal(kept is not null, json.Contains("\"Hold for gimbals\"", StringComparison.Ordinal) || json.Contains("Quoted", StringComparison.Ordinal));
		var profile = LoadedProfile.FromDocument(ProfileJson.Parse(json));
		Assert.Equal(kept, Assert.IsType<MacroRouteDto>(Assert.Single(profile.Document.Routes!.Value)).Name);

		var compiled = ProfileCompiler.Compile(profile, profile.Devices.Keys.ToDictionary(static alias => alias, static _ => 0));
		Assert.Equal(kept, Assert.IsType<ButtonMacroRoute>(Assert.Single(compiled.Routes)).Name);
		var written = CompiledScript.Run(ProfileScript.Export(profile, version: "1.0.0").Text);
		Assert.Equal(kept, Assert.IsType<ButtonMacroRoute>(Assert.Single(written.Routes)).Name);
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
	public void Hats() => AssertSame(
	[
		new HatBinding(0, 1, HatDirection.Up).RouteTo(ToButton(1)),
		new HatBinding(0, 1, HatDirection.UpRight).RouteTo(ToButton(2)),
		new HatBinding(0, 2, HatDirection.Left).Toggled().RouteTo(ToButton(3)),
		new HatBinding(0, 2, HatDirection.Down).UseLayer("combat"),
		new HatBinding(0, 1, HatDirection.Up).RouteTo(ToButton(4)).In("combat"),
	], new Layer("combat"));

	[Fact]
	public void States()
	{
		var combat = new Layer("combat");
		var toggled = Button(3).Toggled();
		AssertSame(
		[
			In(Axis.X).InZone(0.2, 0.8).RouteTo(ToButton(1)),
			new AxisBinding(0, Axis.Y, AxisMode.Unsigned, Invert: true).InZone(0.5, 1, margin: 0.1).Inverted().RouteTo(ToButton(2)),
			toggled.RouteTo(ToButton(3)),
			toggled.UseLayer(combat),
			Button(4).Inverted().RouteTo(ToButton(4)).In(combat),
			In(Axis.Z).InZone(-1, 0).Toggled().Inverted().RouteTo(ToButton(5)),
		], combat);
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
}
