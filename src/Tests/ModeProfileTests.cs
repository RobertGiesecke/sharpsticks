using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A stored profile that starts in another mode, goes back to the mode before, has a mode that takes over nothing, and is paused by a button.</summary>
public sealed class ModeProfileTests
{
	private const string Gear = """{ "id": "gear", "name": "Gear" }""";
	private const string Alone = """{ "id": "gear", "name": "Gear", "takesOverNothing": true }""";
	private const string Child = """{ "id": "fine", "name": "Fine", "base": "gear" }""";
	private const string Back = """{ "kind": "previous", "id": "back", "source": { "kind": "button", "device": "stick", "button": 8 } }""";
	private const string ToGear = """{ "kind": "cycle", "id": "to-gear", "source": { "kind": "button", "device": "stick", "button": 7 }, "layers": ["gear"] }""";
	private const string HoldFine = """{ "kind": "hold", "id": "to-fine", "source": { "kind": "button", "device": "stick", "button": 6 }, "layer": "fine" }""";
	private const string StartsInGear = """ "startsIn": { "layer": "gear" } """;
	private const string StartsInLast = """ "startsIn": { "lastUsed": true } """;
	private const string Switched = """ "pausedWhile": { "kind": "press", "how": "toggled", "source": { "kind": "button", "device": "stick", "button": 5 } } """;
	private const string Paused = """ "pausedWhile": { "kind": "button", "device": "stick", "button": 5 } """;

	private static string Route(string id, string layer, int button, int output) =>
		$$"""{ "kind": "button", "id": "{{id}}", "layer": "{{layer}}", "source": { "kind": "button", "device": "stick", "button": {{button}} }, "target": { "kind": "outputButton", "output": "vjoy", "button": {{output}} } }""";

	// Button 1 is 1 in Main and 2 in Gear. Button 2 does something in Main only, button 3 in Fine only.
	private static readonly string _Routes = string.Join(", ", Route("a", "main", 1, 1), Route("b", "gear", 1, 2), Route("c", "main", 2, 3), AxisRoute());

	private static string Profile(string root = "", string layers = Gear, string controls = ToGear, string? routes = null) =>
		Json(routes ?? _Routes, layers, controls).Replace("\"curves\": {", root.Length == 0 ? "\"curves\": {" : $"{root}, \"curves\": {{", StringComparison.Ordinal);

	private static ImmutableArray<ProfileProblem> Problems(string json) => ProfileValidator.Validate(Load(json), CustomTypes.All);

	/// <summary>Keeps the mode of a run in memory.</summary>
	private sealed class Memory : ILastLayer
	{
		public string? Kept { get; set; }
		public int Reads { get; private set; }

		public string? Read()
		{
			Reads++;
			return Kept;
		}

		public void Write(string layer) => Kept = layer;
	}

	/// <summary>A profile with made-up devices. Each frame is asked for.</summary>
	private sealed class Setup : IDisposable
	{
		private readonly FakeDeviceManager _Fakes = new();
		private readonly ProfileRuntime<FakeJoystickDevice, FakeOutputDevice> _Runtime;

		public Setup(string json, ILastLayer? last = null)
		{
			Assert.Empty(Problems(json));
			Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
			Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddAxis(Axis.Rx).AddAxis(Axis.Ry).AddAxis(Axis.Rz).AddButtons(16).Build();
			_Runtime = ProfileRuntime.Build(Load(json), _Fakes.InputDeviceFactory, _Fakes.OutputDeviceFactory, CustomTypes.All, options: new() { LastMode = last });
		}

		public FakeJoystickDevice Stick { get; }
		public FakeOutputDevice Output { get; }

		/// <summary>The output buttons that are pressed after a frame with these buttons.</summary>
		public string Pressed(params int[] buttons)
		{
			for (var button = 1; button <= 8; button++)
			{
				Stick.SetButtonState(button, buttons.Contains(button));
			}

			_Runtime.ProcessFrame();
			return string.Join(",", Enumerable.Range(1, 16).Where(Output.GetButtonState));
		}

		public void Run(Action test)
		{
			using var stop = new CancellationTokenSource();
			var loop = Task.Run(() => _Runtime.Run(stop.Token), TestContext.Current.CancellationToken);
			try
			{
				test();
			}
			finally
			{
				stop.Cancel();
				loop.GetAwaiter().GetResult();
			}
		}

		public void Dispose()
		{
			_Runtime.Dispose();
			_Fakes.Dispose();
		}
	}

	private static void Until(Func<bool> isSo, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(isSo))] string? what = null)
	{
		var end = Environment.TickCount64 + 5000;
		while (!isSo())
		{
			Assert.True(Environment.TickCount64 < end, $"It didn't happen in time: {what}");
			Thread.Sleep(1);
		}
	}

	// ---- How it runs --------------------------------------------------------------------------------

	[Theory]
	[InlineData("", "1")]
	[InlineData(StartsInGear, "2")]
	[InlineData(""" "startsIn": { "layer": "main" } """, "1")]
	public void ItStartsInItsMode(string root, string pressed)
	{
		using var setup = new Setup(Profile(root));
		Assert.Equal(pressed, setup.Pressed(1));
	}

	[Fact]
	public void TheModeUsedLast_IsKept_WhenItEnds()
	{
		var memory = new Memory();
		using (var first = new Setup(Profile(StartsInLast), memory))
		{
			first.Run(() =>
			{
				first.Stick.PressButton(7);
				first.Stick.PressButton(1);
				Until(() => first.Output.GetButtonState(2));
			});
		}

		Assert.NotNull(memory.Kept);
		using (var second = new Setup(Profile(StartsInLast), memory))
		{
			Assert.Equal("2", second.Pressed(1));
		}

		// The mode is gone by now.
		memory.Kept = "other";
		using var third = new Setup(Profile(StartsInLast), memory);
		Assert.Equal("1", third.Pressed(1));
	}

	[Fact]
	public void WithoutTheSetting_NothingIsReadOrKept()
	{
		var memory = new Memory();
		using (var setup = new Setup(Profile(StartsInGear), memory))
		{
			setup.Run(() =>
			{
				setup.Stick.PressButton(1);
				Until(() => setup.Output.GetButtonState(2));
			});
		}

		Assert.Equal((0, null), (memory.Reads, memory.Kept));
	}

	[Fact]
	public void TheButton_GoesBackToTheModeBefore()
	{
		using var setup = new Setup(Profile(controls: $"{ToGear}, {Back}"));
		Assert.Equal("1", setup.Pressed(1, 8));
		Assert.Equal("1", setup.Pressed(1));
		Assert.Equal("2", setup.Pressed(1, 7));
		Assert.Equal("2", setup.Pressed(1));
		Assert.Equal("1", setup.Pressed(1, 8));
		Assert.Equal("1", setup.Pressed(1));
		Assert.Equal("2", setup.Pressed(1, 8));
	}

	[Fact]
	public void AStep_GoesBackToo()
	{
		const string Macro = """{ "kind": "macro", "id": "m", "layer": "gear", "source": { "kind": "button", "device": "stick", "button": 4 }, "onPress": [{ "kind": "previousLayer" }] }""";
		using var setup = new Setup(Profile(routes: $"{_Routes}, {Macro}"));
		Assert.Equal("2", setup.Pressed(1, 7));
		setup.Pressed(1, 4);
		Assert.Equal("1", setup.Pressed(1));
	}

	[Fact]
	public void AModeThatTakesOverNothing_HasOnlyItsOwn()
	{
		using var usual = new Setup(Profile());
		Assert.Equal("2,3", usual.Pressed(1, 2, 7));

		using var alone = new Setup(Profile(layers: Alone));
		alone.Stick.SetAxisValue(Axis.X, 0.5);
		Assert.Equal("1,3", alone.Pressed(1, 2));
		Assert.Equal(0.5, alone.Output.GetAxisValue(Axis.X), 6);
		Assert.Equal("2", alone.Pressed(1, 2, 7));
		Assert.Equal(0.0, alone.Output.GetAxisValue(Axis.X), 6);
	}

	[Fact]
	public void AModeUnderIt_HasBoth_AndNothingOfMain()
	{
		using var setup = new Setup(Profile(layers: $"{Alone}, {Child}", controls: HoldFine, routes: $"{_Routes}, {Route("d", "fine", 3, 4)}"));
		Assert.Equal("1,3", setup.Pressed(1, 2, 3));
		Assert.Equal("2,4", setup.Pressed(1, 2, 3, 6));
	}

	[Fact]
	public void WhileItsButtonIsOn_ItIsPaused()
	{
		using var setup = new Setup(Profile(Paused));
		setup.Run(() =>
		{
			setup.Stick.PressButton(1);
			Until(() => setup.Output.GetButtonState(1));
			setup.Stick.PressButton(5);
			Until(() => !setup.Output.GetButtonState(1));
			setup.Stick.ReleaseButton(5);
			Until(() => setup.Output.GetButtonState(1));
		});
	}

	[Fact]
	public void SwitchedByEachPress_ItStaysPaused()
	{
		using var setup = new Setup(Profile(Switched));
		setup.Run(() =>
		{
			setup.Stick.PressButton(1);
			Until(() => setup.Output.GetButtonState(1));
			setup.Stick.PressButton(5);
			Until(() => !setup.Output.GetButtonState(1));
			setup.Stick.ReleaseButton(5);
			Thread.Sleep(50);
			Assert.False(setup.Output.GetButtonState(1));
			setup.Stick.PressButton(5);
			Until(() => setup.Output.GetButtonState(1));
		});
	}

	// ---- Where the mode is kept ---------------------------------------------------------------------

	[Theory]
	[InlineData("Flight", null, null, "data/SharpSticks/modes/flight.mode")]
	[InlineData("flight", "try/settings.json", "try/profiles", "try/settings.modes/flight.mode")]
	[InlineData("flight", null, "try/profiles/", "try/profiles.modes/flight.mode")]
	public void EachProfile_HasAFile(string profile, string? settings, string? profiles, string expected)
	{
		var path = LastModes.PathOf(profile, settings, profiles, "data");
		Assert.EndsWith(expected, path.Replace('\\', '/'), StringComparison.Ordinal);
	}

	[Fact]
	public void AnyId_StaysInTheFolder()
	{
		foreach (var id in new[] { "../other", "a:b", "", "..", new string('x', 300), "Flüge" })
		{
			var path = LastModes.PathOf(id, null, null, "data").Replace('\\', '/');
			Assert.StartsWith("data/SharpSticks/modes/x.", path, StringComparison.Ordinal);
			Assert.Equal(3, path.Count(static letter => letter == '/'));
		}
	}

	// ---- Scripts ------------------------------------------------------------------------------------

	[Theory]
	[InlineData(StartsInGear)]
	[InlineData(StartsInLast)]
	[InlineData(Paused)]
	[InlineData(Switched)]
	[InlineData("", Alone)]
	[InlineData("", Gear, $"{ToGear}, {Back}")]
	[InlineData("", """{ "id": "gear", "name": "Gear", "onActivated": [{ "kind": "previousLayer" }] }""")]
	public void AScript_DoesTheSame_AndComesBack(string root, string layers = Gear, string controls = ToGear)
	{
		var document = Load(Profile(root, layers, controls)).Document;
		var script = ProfileScript.Export(Load(Profile(root, layers, controls)), CustomTypes.All, "1.2.3");
		Assert.Empty(script.Notes);
		var ran = CompiledScript.Run(script.Text);
		var again = ProfileExporter.Export(new()
		{
			Name = ran.Name, Routes = ran.Routes, Layers = ran.Layers, MainLayer = ran.MainLayer, CustomTypes = CustomTypes.All,
			StartLayer = ran.StartLayer, LastLayer = ran.LastLayer, PauseWhilePressed = ran.PauseWhilePressed,
		}).Document;

		Assert.Equal(Said(document), Said(again).Replace("Device 0.", "Right stick.", StringComparison.Ordinal), ignoreCase: true);

		// The import gives the stick another alias, and the mode an id from its name.
		static string Said(ProfileDocument document) => string.Join(" | ", document.StartsIn,
			document.PausedWhile is null ? "never" : ExpressionText.Describe(document, document.PausedWhile),
			string.Join(",", document.Layers!.Value.Select(static layer => $"{layer.Id}:{layer.TakesOverNothing}:{layer.OnActivated.OrEmpty().Length}")),
			string.Join(",", document.LayerControls.OrEmpty().Select(control => $"{control.GetType().Name} {ExpressionText.Describe(document, control.Source)}").Order(StringComparer.Ordinal)));
	}

	// ---- What can't be --------------------------------------------------------------------------------

	[Theory]
	[InlineData(""" "startsIn": { "layer": "gone" } """, Gear, "startsIn.layer")]
	[InlineData(""" "startsIn": { } """, Gear, "startsIn")]
	[InlineData(""" "startsIn": { "layer": "gear", "lastUsed": true } """, Gear, "startsIn")]
	[InlineData(""" "pausedWhile": { "kind": "button", "device": "gone", "button": 5 } """, Gear, "pausedWhile")]
	[InlineData(""" "pausedWhile": { "kind": "mode", "layer": "gear" } """, Gear, "pausedWhile")]
	[InlineData(""" "pausedWhile": { "kind": "not", "source": { "kind": "mode", "layer": "gear" } } """, Gear, "pausedWhile")]
	[InlineData(""" "pausedWhile": { "kind": "press", "how": "pressedWhile", "source": { "kind": "button", "device": "stick", "button": 5 }, "while": { "kind": "mode", "layer": "gear" } } """, Gear, "pausedWhile")]
	[InlineData("", """{ "id": "gear", "name": "Gear", "takesOverNothing": true, "blocks": [{ "axis": { "kind": "axis", "device": "stick", "axis": "x" } }] }""", "layers[1].blocks")]
	public void WhatMakesNoSense_IsSaid(string root, string layers, string path)
	{
		var problem = Assert.Single(Problems(Profile(root, layers)));
		Assert.StartsWith(path, problem.Path, StringComparison.Ordinal);
	}

	// ---- The buttons that go back, in the editor ------------------------------------------------------

	[Fact]
	public void AButton_GoesBackOnlyOnce()
	{
		var document = Load(Profile(controls: $"{ToGear}, {Back}")).Document;
		var five = new DeviceButtonSourceDto { Device = "stick", Button = 5 };
		var two = ModeBacks.SetButton(document, null, five);
		Assert.Equal(2, ModeBacks.Of(two).Length);
		Assert.Same(two, ModeBacks.SetButton(two, null, five));
		Assert.Same(two, ModeBacks.SetButton(two, ModeBacks.Of(two)[1].Id, five));
		Assert.Equal(five, Assert.Single(ModeBacks.Of(ModeBacks.SetButton(two, "back", five))).Source);
	}
}