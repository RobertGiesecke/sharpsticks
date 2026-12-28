namespace SharpSticks.Tests;

/// <summary>Routes that replace single inherited ones.</summary>
public sealed class LayerOverrideTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public LayerOverrideTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private IFakesOutputRuntimeContext Build(Layer[] layers, params IConfigurableRoute[] routes) => _Fakes.BuildRuntime(new()
	{
		Name = "test",
		ConnectedDevices = _Fakes.InputDevices,
		Layers = [..layers],
		Routes = [..routes],
	});

	private ButtonToTargetRoute Button(int input, int output) => _Stick.BindButton(input).RouteTo(_Output.BindButton(output));

	private string Pressed() => string.Concat(Enumerable.Range(1, 8).Where(_Output.GetButtonState));

	[Fact]
	public void Override_HidesOnlyTheNamedRoute()
	{
		var mode = new Layer("mode");
		var named = Button(1, 1);
		using var runtime = Build([mode],
			named,
			Button(1, 2),
			Button(2, 1),
			Button(1, 3).In(mode).Replacing(named),
			_Stick.BindButton(8).UseLayer(mode));

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("12", Pressed());

		// The other route of the input goes on, also while the button stays down.
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("23", Pressed());

		// And so does the other route to the output.
		_Stick.ReleaseButton(1);
		_Stick.PressButton(2);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("1", Pressed());

		_Stick.ReleaseButton(2);
		_Stick.PressButton(1);
		_Stick.ReleaseButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("12", Pressed());
	}

	[Fact]
	public void OverrideOfNothing_IsAddedToTheInheritedRoutes()
	{
		var mode = new Layer("mode");
		using var runtime = Build([mode],
			Button(1, 1),
			Button(2, 2),
			Button(1, 3).In(mode).Replacing(),
			Button(2, 4).In(mode),
			_Stick.BindButton(8).UseLayer(mode));

		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		// The second button's route has no list, so its layer's rule still counts.
		Assert.Equal("134", Pressed());
	}

	[Fact]
	public void Override_StaysInForceInChildLayers()
	{
		var parent = new Layer("parent");
		var child = new Layer("child", parent);
		using var runtime = Build([parent, child],
			Button(1, 1).In("main") with { Id = "first" },
			Button(1, 2).In(parent).Replacing("FIRST") with { Id = "second" },
			Button(1, 3).In(child).Replacing("second"),
			_Stick.BindButton(7).UseLayer(parent),
			_Stick.BindButton(8).UseLayer(child));

		_Stick.PressButton(1);
		_Stick.PressButton(7);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("2", Pressed());

		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("3", Pressed());
	}

	[Fact]
	public void OverrideOfARouteThatHidAnother_DoesNotBringThatOneBack()
	{
		var parent = new Layer("parent");
		var child = new Layer("child", parent);
		using var runtime = Build([parent, child],
			Button(1, 1),
			Button(1, 2).In(parent) with { Id = "second" },
			Button(2, 3).In(child).Replacing("second"),
			_Stick.BindButton(8).UseLayer(child));

		_Stick.PressButton(1);
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("", Pressed());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void OverrideToTheSameOutput_DoesNotBringBackWhatTheRouteHid(bool replacedTwice)
	{
		// Main moves X with the stick, the parent uses it for Z instead. The children only change that.
		var parent = new Layer("parent");
		var child = new Layer("child", parent);
		var grandchild = new Layer("grandchild", child);
		using var runtime = Build([grandchild, child, parent],
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Z)).In(parent) with { Id = "second" },
			_Stick.BindAxis(Axis.X).Invert().RouteTo(_Output.BindAxis(Axis.Z)).In(child).Replacing("second") with { Id = "third" },
			new AxisRoute { Source = _Stick.BindAxis(Axis.X), OutputBinding = _Output.BindAxis(Axis.Z), Scale = 0.5, Modifier = null }
				.In(grandchild).Replacing("third"),
			_Stick.BindButton(8).UseLayer(replacedTwice ? grandchild : child));

		_Stick.SetAxisValue(Axis.X, 0.5);
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(replacedTwice ? 0.25 : -0.5, _Output.GetAxisValue(Axis.Z), 3);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 3);
	}

	[Fact]
	public void OverrideWithAnotherOutput_CentersTheOldOne()
	{
		var mode = new Layer("mode");
		var named = _Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X));
		using var runtime = Build([mode],
			named,
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Z)).In(mode).Replacing(named),
			_Stick.BindButton(8).UseLayer(mode));

		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), 3);

		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 3);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Z), 3);
	}

	[Fact]
	public void LayerChange_DoesNotSendTheCenterToAnAxisThatIsStillDriven()
	{
		var mode = new Layer("mode");
		var before = new OutputReader(_Output);
		using var runtime = Build([mode],
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			new AxisRoute { Source = _Stick.BindAxis(Axis.X), OutputBinding = _Output.BindAxis(Axis.X), Modifier = before }.In(mode),
			_Stick.BindButton(8).UseLayer(mode));

		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5, before.Seen!.Value, 3);
	}

	[Theory]
	[InlineData("missing")]
	[InlineData("own")]
	[InlineData("unrelated")]
	public void NamingARouteThatIsNotInherited_Fails(string id)
	{
		var mode = new Layer("mode");
		var other = new Layer("other");
		var error = Assert.Throws<InvalidOperationException>(() => Build([mode, other],
			Button(1, 1),
			Button(2, 2).In(mode) with { Id = "own" },
			Button(3, 3).In(other) with { Id = "unrelated" },
			Button(1, 4).In(mode).Replacing(id)));
		Assert.Contains($"'{id}'", error.Message);
	}

	[Theory]
	[InlineData("a", "13")]
	[InlineData("a b", "3")]
	public void EqualRoutesInOneLayer_AreOnlyHiddenIfAllAreNamed(string ids, string expected)
	{
		var mode = new Layer("mode");
		using var runtime = Build([mode],
			Button(1, 1).In("main") with { Id = "a" },
			Button(1, 1).In("main") with { Id = "b" },
			Button(1, 3).In(mode).Replacing([..ids.Split(' ').Select(static id => (RouteReference)id)]),
			_Stick.BindButton(8).UseLayer(mode));
		_Stick.PressButton(1);
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(expected, Pressed());
	}

	/// <summary>Remembers what the output axis was at just before the route writes to it.</summary>
	private sealed class OutputReader(FakeOutputDevice output) : IAxisModifier
	{
		public double? Seen { get; private set; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Reader(this, output);

		private sealed class Reader(OutputReader owner, FakeOutputDevice output) : IRuntimeAxisModifier
		{
			public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
			{
				owner.Seen ??= output.GetAxisValue(Axis.X);
				return input;
			}
		}
	}
}
