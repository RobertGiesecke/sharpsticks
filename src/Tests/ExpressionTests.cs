namespace SharpSticks.Tests;

/// <summary>Combined states, compared axes and "the mode is active" in the runtime.</summary>
public sealed class ExpressionTests : IDisposable
{
	private readonly string _Name = Guid.NewGuid().ToString("N");
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;

	public ExpressionTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
	}

	public void Dispose()
	{
		_Runtime?.Dispose();
		_Fakes.Dispose();
	}

	private AxisBinding X => _Stick.BindAxis(Axis.X);
	private AxisBinding Y => _Stick.BindAxis(Axis.Y);
	private ButtonBinding Button(int number) => _Stick.BindButton(number);
	private FakeGame Game => FakeGame.Named(_Name);
	private FakeGame.Button Gear => new() { Game = _Name };

	private void Build(ImmutableArray<Layer> layers, params IConfigurableRoute[] routes) =>
		_Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [..routes], Layers = layers,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
		});

	/// <summary>Puts each source on the output button with its number, from 1 on.</summary>
	private void Show(params IButtonSource[] sources) =>
		Build([], [..sources.Select((source, index) => source.RouteTo(_Output.BindButton(index + 1)))]);

	private bool Step(int output = 1)
	{
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(1));
		_Runtime!.ProcessFrame();
		return _Output.GetButtonState(output);
	}

	private string Shown(int count)
	{
		Step();
		return string.Concat(Enumerable.Range(1, count).Select(button => _Output.GetButtonState(button) ? '1' : '0'));
	}

	private string Refusal(params IConfigurableRoute[] routes) => Assert.Throws<InvalidOperationException>(() => Build([new("Landing")], routes)).Message;

	// ---- Groups -----------------------------------------------------------------------------------

	[Fact]
	public void Groups_CountTheirParts()
	{
		var (a, b) = (Button(1), Button(2));
		Show(a & b, a | b, !(a | b), !(a & b), a & !b);
		Assert.Equal("00110", Shown(5));
		_Stick.SetButtonState(1, true);
		Assert.Equal("01011", Shown(5));
		_Stick.SetButtonState(2, true);
		Assert.Equal("11000", Shown(5));
	}

	[Fact]
	public void Operators_MakeTheSameTreeAsTheMethods()
	{
		IButtonSource gear = Button(1), trigger = Button(2), pinky = Button(3);
		Assert.Equal(State.AllOf(gear.Inverted(), State.AnyOf(new ComparedState { Value = X, Sign = CompareSign.Less, Number = 0.2 }, trigger)), !gear & (X < 0.2 | trigger));
		Assert.Equal(State.AllOf(gear, trigger, pinky), gear & trigger & pinky);
		Assert.Equal(State.AllOf(gear, State.AllOf(trigger, pinky)), gear & (trigger & pinky));
		Assert.Equal(State.AnyOf(gear, State.AllOf(trigger, pinky)), gear | trigger & pinky);
		Assert.Equal(State.NoneOf(gear, trigger), !(gear | trigger));
		Assert.Equal(State.NotAllOf(gear, trigger), !(gear & trigger));
		Assert.Equal(gear & trigger, !!(gear & trigger));
		Assert.Equal(X >= Y, !(X < Y));
		Assert.NotEqual(State.AllOf(gear, trigger), State.AllOf(trigger, gear));
	}

	/// <summary>It is neither on nor off. Only if the others don't decide it alone, the whole isn't pressed, inverted or not.</summary>
	[Fact]
	public void WithoutData_TheOtherPartsCanStillDecide()
	{
		var other = Button(1);
		Show(Gear & other, !(Gear & other), Gear | other, !(Gear | other), !Gear & other);
		Game.HasData = false;
		Assert.Equal("01000", Shown(5));
		_Stick.SetButtonState(1, true);
		Assert.Equal("00100", Shown(5));
		Game.HasData = true;
		Assert.Equal("01101", Shown(5));
	}

	[Fact]
	public void AGroupWithoutParts_IsRefused() => Assert.Equal("A combination needs at least one part.", Refusal(State.AllOf().RouteTo(_Output.BindButton(1))));

	// ---- Comparing --------------------------------------------------------------------------------

	/// <summary>With the whole margin, the axis would have to go past its end, and "> 0" would stay on for good.</summary>
	[Fact]
	public void AComparisonNearAnEnd_ChangesBackBeforeTheEnd()
	{
		var lever = X with { Mode = AxisMode.Unsigned };
		Show(lever > 0, lever > 0.01, lever < 1, lever < 0.99, lever > Y with { Mode = AxisMode.Unsigned });
		_Stick.SetAxisValue(Axis.X, 0.5);
		Assert.Equal("11111", Shown(5));
		_Stick.SetAxisValue(Axis.X, 0);
		Assert.Equal("00110", Shown(5));
		_Stick.SetAxisValue(Axis.X, 1);
		Assert.Equal("11001", Shown(5));
	}

	[Fact]
	public void AComparison_ChangesBackOnlyBeyondItsMargin()
	{
		Show(X > 0.5, X <= 0.5, X > Y);
		_Stick.SetAxisValue(Axis.Y, 0.9);
		_Stick.SetAxisValue(Axis.X, 0.5);
		Assert.Equal("010", Shown(3));
		_Stick.SetAxisValue(Axis.X, 0.51);
		Assert.Equal("110", Shown(3));
		_Stick.SetAxisValue(Axis.X, 0.55);
		Assert.Equal("100", Shown(3));
		_Stick.SetAxisValue(Axis.X, 0.49);
		Assert.Equal("110", Shown(3));
		_Stick.SetAxisValue(Axis.X, 0.47);
		Assert.Equal("010", Shown(3));
		_Stick.SetAxisValue(Axis.Y, 0.2);
		Assert.Equal("011", Shown(3));
	}

	/// <summary>Each end has its own margin, and says itself whether it counts.</summary>
	[Fact]
	public void ARange_ChangesBackOnlyBeyondTheMarginOfThatEnd()
	{
		Show(X.InRange(0.2, 0.6), X.InRange(0.2, 0.6, includeLower: false, includeUpper: false), !X.InRange(0.2, 0.6));
		Assert.Equal("100", At(0.2));
		Assert.Equal("110", At(0.3));
		Assert.Equal("110", At(0.19));
		Assert.Equal("001", At(0.17));
		Assert.Equal("001", At(0.19));
		Assert.Equal("100", At(0.6));
		Assert.Equal("110", At(0.59));
		Assert.Equal("110", At(0.61));
		Assert.Equal("001", At(0.63));

		string At(double value)
		{
			_Stick.SetAxisValue(Axis.X, value);
			return Shown(3);
		}
	}

	[Fact]
	public void ARange_CanEndAtOtherAxes()
	{
		Show(X.InRange(0.1, Y), X.InRange(Y, 0.9), X.InRange(Y, Y));
		_Stick.SetAxisValue(Axis.X, 0.5);
		_Stick.SetAxisValue(Axis.Y, 0.7);
		Assert.Equal("100", Shown(3));
		_Stick.SetAxisValue(Axis.Y, 0.3);
		Assert.Equal("010", Shown(3));
		_Stick.SetAxisValue(Axis.Y, 0.5);
		Assert.Equal("111", Shown(3));
	}

	[Theory]
	[InlineData(0.6, 0.2, true)]
	[InlineData(0.5, 0.5, false)]
	public void AnEmptyRange_IsRefused(double lower, double upper, bool includeUpper) =>
		Assert.StartsWith("No number is from", Refusal(X.InRange(lower, upper, includeUpper: includeUpper).RouteTo(_Output.BindButton(1))), StringComparison.Ordinal);

	[Theory]
	[InlineData(CompareSign.Less, "100")]
	[InlineData(CompareSign.LessOrEqual, "110")]
	[InlineData(CompareSign.Greater, "001")]
	[InlineData(CompareSign.GreaterOrEqual, "011")]
	[InlineData(CompareSign.Equal, "010")]
	[InlineData(CompareSign.NotEqual, "101")]
	public void Signs_MeanWhatTheySay(CompareSign sign, string expected)
	{
		Assert.Equal(expected, string.Concat(new[] { 1.0, 2.0, 3.0 }.Select(value => ComparedState.Holds(value, sign, 2.0, 0.0, false) ? '1' : '0')));
		Assert.Equal(expected, string.Concat(new[] { 1.0, 2.0, 3.0 }.Select(value => ComparedState.Holds(value, ComparedState.Opposite(sign), 2.0, 0.0, false) ? '0' : '1')));
	}

	[Fact]
	public void AnAxis_IsNeverEqual()
	{
		Assert.Equal("An axis is hardly ever exactly at a place. Use less or greater.",
			Refusal(new ComparedState { Value = X, Sign = CompareSign.Equal, Number = 0.0 }.RouteTo(_Output.BindButton(1))));
		Assert.Equal("An axis or a value can only be compared with a real number.", Refusal((X < double.NaN).RouteTo(_Output.BindButton(1))));
	}

	// ---- Modes ------------------------------------------------------------------------------------

	[Fact]
	public void AMode_CanBeAPart_AndAnExpressionCanSwitchOne()
	{
		var landing = new Layer("Landing");
		var low = new Layer("Low", landing);
		Build([landing, low],
			Button(1).UseLayer(landing), (landing.IsActive & X < 0.2).UseLayer(low),
			(landing.IsActive & Button(2)).RouteTo(_Output.BindButton(1)), low.IsActive.RouteTo(_Output.BindButton(2)), (!landing.IsActive).RouteTo(_Output.BindButton(3)));
		_Stick.SetAxisValue(Axis.X, 1.0);
		_Stick.SetButtonState(2, true);
		Assert.Equal("001", Shown(3));
		_Stick.SetButtonState(1, true);
		Step();
		// It comes after the change of the mode, and nothing has to be moved for it.
		Assert.Equal(0, _Runtime!.ComputeWaitTimeoutMs());
		Assert.Equal("100", Shown(3));
		_Stick.SetAxisValue(Axis.X, 0.0);
		Step();
		Assert.Equal("110", Shown(3));
		Step();
		Assert.NotEqual(0, _Runtime.ComputeWaitTimeoutMs());
	}

	// ---- What applies to all sources ----------------------------------------------------------------

	[Fact]
	public void APartThatMustNotPressAnything_KeepsTheWholeFromIt()
	{
		var rule = new FakeGame.Rule { Game = _Name };
		const string reason = "What comes from 'Rule' can't be the input of a route. The game doesn't allow that.";
		Assert.Equal(reason, Refusal((rule & Button(1)).RouteTo(_Output.BindButton(1))));
		// Nor by way of a mode that it switches.
		Assert.Equal(reason, Refusal(rule.UseLayer("Landing"), (new LayerState("Landing") & Button(1)).RouteTo(_Output.BindButton(1))));
		Build([new("Landing")], (rule & Button(1)).UseLayer("Landing"));
	}

	[Fact]
	public void AName_IsInTheMessage() => Assert.StartsWith("'Gear down' can't be the input of a route.", Refusal(new FakeGame.Rule { Game = _Name }.Named("Gear down").RouteTo(_Output.BindButton(1))), StringComparison.Ordinal);

	/// <summary>It would go on and off with each frame.</summary>
	[Fact]
	public void AModeThatSwitchesItself_IsFound()
	{
		var landing = new Layer("Landing");
		const string flickers = "'Landing' is on only while it is off, so it would switch on and off all the time. Choose something else for it.";
		Assert.Equal(flickers, Refused([landing], (!landing.IsActive & Button(1)).UseLayer(landing)));
		Assert.Equal(flickers, Refused([landing], (!(landing.IsActive | Button(1))).UseLayer(landing)));
		// One that it ends, unless it is based on that.
		var low = new Layer("Low");
		Assert.Equal("'Low' needs 'Landing', but switches 'Landing' off, and then goes off itself. Base 'Low' on 'Landing' to keep both on.", Refused([landing, low], (landing.IsActive & Button(1)).UseLayer(low)));
		Build([landing, new("Low", landing)], (landing.IsActive & Button(1)).UseLayer("Low"));
		_Runtime!.Dispose();
		// What keeps itself on is fine.
		Build([landing], ((landing.IsActive | Button(1)) & !Button(2)).UseLayer(landing));
		_Runtime!.Dispose();
		// Also if it begins with one that it ends, however that is written.
		Build([landing, low], ((landing.IsActive | low.IsActive) & Button(1)).UseLayer(low));
		_Runtime!.Dispose();
		Build([landing, low], ((landing.IsActive & Button(1)) | (low.IsActive & Button(1))).UseLayer(low));
		_Runtime!.Dispose();
		// Reading itself isn't enough if something else lets it go.
		Assert.Contains("goes off itself", Refused([landing, low], (landing.IsActive & (low.IsActive | Button(1))).UseLayer(low)), StringComparison.Ordinal);
		Assert.Contains("goes off itself", Refused([landing, low], ((landing.IsActive & Button(1)) | (low.IsActive & Button(2))).UseLayer(low)), StringComparison.Ordinal);

		string Refused(ImmutableArray<Layer> layers, IConfigurableRoute route) => Assert.Throws<InvalidOperationException>(() => Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [route], Layers = layers, PossibleCircles = PossibleCircles.Throw,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
		})).Message;
	}

	[Fact]
	public void WorkingOneOut_MakesNoGarbage()
	{
		var landing = new Layer("Landing");
		Build([landing], (Button(1) & (X < 0.2 | !Button(2))).RouteTo(_Output.BindButton(1)), (X > Y & Button(3) & X.InRange(-0.5, Y)).UseLayer(landing), landing.IsActive.RouteTo(_Output.BindButton(2)));
		Run(200);
		var start = AllocatedBytes.Start();
		Run(2000);
		Assert.Equal(0, AllocatedBytes.Since(start));

		void Run(int frames)
		{
			for (var frame = 0; frame < frames; frame++)
			{
				_Stick.SetAxisValue(Axis.X, frame % 20 / 10.0 - 1.0);
				_Stick.SetButtonState(1 + frame % 3, frame % 7 < 3);
				Step();
			}
		}
	}

	[Fact]
	public void ANumberOfAnExtension_IsNotComparedAsAnAxis() => Assert.StartsWith("The number that an extension reports can't be compared.",
		Refusal((new NumberAxis() > 2.0).RouteTo(_Output.BindButton(1))), StringComparison.Ordinal);

	private sealed record NumberAxis : IComputedAxisSource
	{
		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice => new Runtime();

		private sealed class Runtime : IRuntimeAxisSource, IReportsNumber
		{
			public double? Number => 3.0;
			public double GetValue(InputFrame frame) => 0.6;
		}
	}
}
