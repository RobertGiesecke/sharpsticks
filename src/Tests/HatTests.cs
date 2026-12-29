using System.Buffers;
using System.Text.Json;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>
/// A hat switch is in one of eight places or at rest, and each direction is a button: up, right, down and left are also
/// pressed on the two diagonals beside them, and a diagonal only there.
/// </summary>
public sealed class HatTests : IDisposable
{
	private static readonly HatDirection[] All = Enum.GetValues<HatDirection>();

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public HatTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).AddHats(2).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private IFakesOutputRuntimeContext Build(IEnumerable<IConfigurableRoute> routes, IEnumerable<Layer>? layers = null, Layer? main = null) =>
		_Fakes.BuildRuntime(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			MainLayer = main ?? Layer.Main,
			Layers = [..layers ?? []],
			Routes = [..routes],
		});

	[Fact]
	public void State_KeepsEachHatByItself()
	{
		var hats = default(HatStates);
		Assert.All(Enumerable.Range(1, HatStates.MaxHats), hat => Assert.Null(hats[hat]));

		foreach (var direction in All)
		{
			for (var hat = 1; hat <= HatStates.MaxHats; hat++)
			{
				var moved = hats.With(hat, direction);
				Assert.Equal(direction, moved[hat]);
				Assert.All(Enumerable.Range(1, HatStates.MaxHats).Where(other => other != hat), other => Assert.Null(moved[other]));
				Assert.Equal(default, moved.With(hat, null));
			}
		}

		Assert.Null(hats[0]);
		Assert.Null(hats[5]);
		Assert.False(hats.With(1, HatDirection.Up).IsPressed(0, HatDirection.Up));
		Assert.False(hats.With(1, HatDirection.Up).IsPressed(5, HatDirection.Up));
		Assert.Throws<ArgumentOutOfRangeException>(() => hats.With(5, HatDirection.Up));
		Assert.Throws<ArgumentOutOfRangeException>(() => hats.WithAxis(0, false, 1));
	}

	[Theory]
	[InlineData(HatDirection.Up, new[] { HatDirection.UpLeft, HatDirection.Up, HatDirection.UpRight })]
	[InlineData(HatDirection.Right, new[] { HatDirection.UpRight, HatDirection.Right, HatDirection.DownRight })]
	[InlineData(HatDirection.Down, new[] { HatDirection.DownRight, HatDirection.Down, HatDirection.DownLeft })]
	[InlineData(HatDirection.Left, new[] { HatDirection.DownLeft, HatDirection.Left, HatDirection.UpLeft })]
	[InlineData(HatDirection.UpRight, new[] { HatDirection.UpRight })]
	[InlineData(HatDirection.DownRight, new[] { HatDirection.DownRight })]
	[InlineData(HatDirection.DownLeft, new[] { HatDirection.DownLeft })]
	[InlineData(HatDirection.UpLeft, new[] { HatDirection.UpLeft })]
	public void Direction_IsPressedOnlyWhereTheRuleSays(HatDirection asked, HatDirection[] pushedTo)
	{
		Assert.False(default(HatStates).IsPressed(2, asked));
		foreach (var direction in All)
		{
			var hats = default(HatStates).With(2, direction);
			Assert.Equal(pushedTo.Contains(direction), hats.IsPressed(2, asked));
			// The other hat is somewhere else and must not count.
			Assert.False(hats.IsPressed(1, asked));
			Assert.Equal(pushedTo.Contains(direction), hats.With(1, HatDirection.Down).With(3, HatDirection.Left).IsPressed(2, asked));
		}
	}

	[Theory]
	[InlineData(0u, HatDirection.Up)]
	[InlineData(4500u, HatDirection.UpRight)]
	[InlineData(9000u, HatDirection.Right)]
	[InlineData(13500u, HatDirection.DownRight)]
	[InlineData(18000u, HatDirection.Down)]
	[InlineData(22500u, HatDirection.DownLeft)]
	[InlineData(27000u, HatDirection.Left)]
	[InlineData(31500u, HatDirection.UpLeft)]
	// A hat with more positions counts as the nearest of the eight.
	[InlineData(2000u, HatDirection.Up)]
	[InlineData(2300u, HatDirection.UpRight)]
	[InlineData(33800u, HatDirection.Up)]
	[InlineData(35999u, HatDirection.Up)]
	public void Angle_GivesTheNearestDirection(uint angle, HatDirection expected) =>
		Assert.Equal(expected, HatStates.FromAngle(angle));

	[Theory]
	[InlineData(0xFFFFFFFFu)]
	[InlineData(0x0000FFFFu)]
	public void Angle_AtRest_IsNoDirection(uint angle) => Assert.Null(HatStates.FromAngle(angle));

	[Fact]
	public void Axes_ArriveOneAtATime()
	{
		var hats = default(HatStates);
		hats = hats.WithAxis(1, isVertical: true, -1);
		Assert.Equal(HatDirection.Up, hats[1]);
		hats = hats.WithAxis(1, isVertical: false, 1);
		Assert.Equal(HatDirection.UpRight, hats[1]);
		hats = hats.WithAxis(1, isVertical: true, 0);
		Assert.Equal(HatDirection.Right, hats[1]);
		hats = hats.WithAxis(1, isVertical: true, 1);
		Assert.Equal(HatDirection.DownRight, hats[1]);
		hats = hats.WithAxis(1, isVertical: false, -1);
		Assert.Equal(HatDirection.DownLeft, hats[1]);
		hats = hats.WithAxis(2, isVertical: false, -1);
		Assert.Equal(HatDirection.DownLeft, hats[1]);
		Assert.Equal(HatDirection.Left, hats[2]);
		hats = hats.WithAxis(1, isVertical: true, -1);
		Assert.Equal(HatDirection.UpLeft, hats[1]);
		hats = hats.WithAxis(1, isVertical: false, 0).WithAxis(1, isVertical: true, 0);
		Assert.Null(hats[1]);
		Assert.Equal(HatDirection.Left, hats[2]);
	}

	[Fact]
	public void JoystickState_WithoutHats_HasThemAtRest()
	{
		var state = new JoystickState(1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
		Assert.Equal(default, state.Hats);
		Assert.Equal(state, state with { Hats = default });
		Assert.NotEqual(state, state with { Hats = default(HatStates).With(1, HatDirection.Up) });
	}

	[Fact]
	public void FakeDevice_ReportsItsHats()
	{
		_Stick.SetHat(2, HatDirection.DownLeft);
		Assert.True(_Stick.TryReadState(out var state, out _));
		Assert.Null(state.Hats[1]);
		Assert.Equal(HatDirection.DownLeft, state.Hats[2]);
		Assert.Equal(2u, _Stick.Capabilities.NumPovs);
		Assert.Throws<ArgumentOutOfRangeException>(() => _Stick.SetHat(3, HatDirection.Up));
	}

	[Fact]
	public void Route_FollowsTheRule_ForEveryDirection()
	{
		using var runtime = Build(All.Select((direction, index) => (IConfigurableRoute)_Stick.BindHat(1, direction).RouteTo(_Output.BindButton(index + 1))));
		runtime.ProcessWithDefaultFrameTime();
		Assert.All(Enumerable.Range(1, 8), button => Assert.False(_Output.GetButtonState(button)));

		foreach (var pushed in All.Cast<HatDirection?>().Append(null))
		{
			_Stick.SetHat(1, pushed);
			// The second hat has no route here.
			_Stick.SetHat(2, HatDirection.Up);
			runtime.ProcessWithDefaultFrameTime();
			var expected = default(HatStates).With(1, pushed);
			foreach (var (index, direction) in All.Index())
			{
				Assert.Equal(expected.IsPressed(1, direction), _Output.GetButtonState(index + 1));
			}
		}
	}

	[Fact]
	public void SecondHat_IsReadByItself()
	{
		using var runtime = Build(
		[
			_Stick.BindHat(1, HatDirection.Up).RouteTo(_Output.BindButton(1)),
			_Stick.BindHat(2, HatDirection.Up).RouteTo(_Output.BindButton(2)),
		]);
		_Stick.SetHat(2, HatDirection.UpLeft);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void Direction_SwitchesAMode_AndStartsAMacro()
	{
		using var runtime = Build(
			[
				_Stick.BindHat(1, HatDirection.Right).UseLayer("aim"),
				_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
				_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In("aim"),
				new ButtonMacroRoute { Binding = _Stick.BindHat(1, HatDirection.DownLeft), OnPress = [_Output.BindButton(5).Press()], OnRelease = [_Output.BindButton(5).Release()] },
			],
			[new Layer("aim")]);
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(2));

		// The mode is also held on the diagonals beside "right".
		_Stick.SetHat(1, HatDirection.UpRight);
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		Assert.False(_Output.GetButtonState(5));

		_Stick.SetHat(1, HatDirection.DownLeft);
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(2));
		Assert.True(_Output.GetButtonState(5));

		// "Down" is not the diagonal, so the macro's button is let go.
		_Stick.SetHat(1, HatDirection.Down);
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(5));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(5)]
	public void HatNumber_OutsideOfWhatAStateHolds_IsRefused(int hat) =>
		Assert.ThrowsAny<Exception>(() => Build([new HatBinding(0, hat, HatDirection.Up).RouteTo(_Output.BindButton(1))]));

	[Fact]
	public void Controls_ListEachHatOnce_AfterTheButtons()
	{
		var controls = JoystickControls.Of(_Stick);
		Assert.Equal(1 + 8 + 2, controls.Length);
		Assert.Equal([new(RuntimeControlKind.Hat, 0, 1), new(RuntimeControlKind.Hat, 0, 2)], controls[^2..]);

		var reader = new JoystickReader(_Stick);
		var samples = new ControlSample[reader.Controls.Length];
		reader.Read(samples);
		Assert.Equal(new(true, 0), samples[^1]);

		_Stick.SetHat(2, HatDirection.UpLeft);
		reader.Read(samples);
		Assert.Equal(new(true, 0), samples[^2]);
		Assert.Equal(HatDirection.UpLeft, JoystickControls.HatDirectionOf(samples[^1].Value));
		Assert.All(All, direction => Assert.Equal(direction, JoystickControls.HatDirectionOf(JoystickControls.HatValue(direction))));
		Assert.Null(JoystickControls.HatDirectionOf(JoystickControls.HatValue(null)));
	}

	[Fact]
	public void DeviceWithoutHats_ListsNone()
	{
		var plain = _Fakes.AddInputDevice("Plain").AddAxis(Axis.X).AddButtons(2).Build();
		Assert.DoesNotContain(JoystickControls.Of(plain), static control => control.Kind == RuntimeControlKind.Hat);
	}

	// ---- profiles ----

	private const string HatRoute =
		"""
		{ "kind": "button", "id": "look", "layer": "main",
		  "source": { "kind": "hat", "device": "stick", "hat": 1, "direction": "upRight" },
		  "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }
		""";

	private static string[] Problems(string json) =>
		[..ProfileValidator.Validate(Load(json)).Select(static problem => $"{problem.Severity} {problem.Code} @ {problem.Path}")];

	[Fact]
	public void Profile_WithAHat_IsValid() => Assert.Empty(Problems(Json(HatRoute)));

	[Theory]
	[InlineData("\"hat\": 1", "\"hat\": 0", "Error hat.number @ routes[0].source.hat")]
	[InlineData("\"hat\": 1", "\"hat\": 5", "Error hat.number @ routes[0].source.hat")]
	[InlineData("\"device\": \"stick\"", "\"device\": \"nope\"", "Error device.unknown @ routes[0].source.device")]
	public void Profile_WithAWrongHat_SaysSo(string old, string changed, string expected) =>
		Assert.Equal([expected], Problems(Json(HatRoute.Replace(old, changed))));

	[Theory]
	[InlineData(0, true)]
	[InlineData(1, false)]
	[InlineData(null, false)]
	public void Hat_ThatTheDeviceLacks_IsAWarning(int? hatCount, bool warns)
	{
		var json = Json(HatRoute);
		if (hatCount is { } count)
		{
			json = json.Replace("\"productName\": \"Stick\",", $"\"productName\": \"Stick\", \"hatCount\": {count},");
		}

		if (DeviceMatching.CurrentPlatform is null)
		{
			return;
		}

		Assert.Equal(warns ? ["Warning hat.missing @ routes[0].source.hat"] : [], Problems(json));
	}

	[Fact]
	public void Profile_ReadsAndWritesAHat()
	{
		var document = ProfileJson.Parse(Json(HatRoute));
		var source = Assert.IsType<HatSourceDto>(Assert.IsType<ButtonRouteDto>(Assert.Single(document.Routes!.Value)).Source);
		Assert.Equal(("stick", 1, HatDirection.UpRight), (source.Device, source.Hat, source.Direction));

		var written = ProfileJson.Write(document);
		Assert.Contains("\"kind\": \"hat\"", written);
		Assert.Contains("\"direction\": \"upRight\"", written);
		Assert.Equal(written, ProfileJson.Write(ProfileJson.Parse(written)));
	}

	[Fact]
	public void Profile_BehavesLikeTheSameRoutesInCode()
	{
		var profile = Load(Json(
			string.Join(",", HatRoute,
				"""
				{ "kind": "button", "id": "up", "layer": "main",
				  "source": { "kind": "hat", "device": "stick", "hat": 1, "direction": "up" },
				  "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } },
				{ "kind": "button", "id": "other", "layer": "aim",
				  "source": { "kind": "hat", "device": "stick", "hat": 2, "direction": "left" },
				  "target": { "kind": "outputButton", "output": "vjoy", "button": 3 } },
				{ "kind": "macro", "id": "burst", "layer": "main",
				  "source": { "kind": "hat", "device": "stick", "hat": 1, "direction": "down" },
				  "onPress": [ { "kind": "press", "output": "vjoy", "button": 4 } ],
				  "onRelease": [ { "kind": "release", "output": "vjoy", "button": 4 } ] }
				"""),
			layers: """{ "id": "aim" }""",
			layerControls:
			"""{ "kind": "hold", "id": "h", "layer": "aim", "source": { "kind": "hat", "device": "stick", "hat": 2, "direction": "downLeft" } }"""));
		Assert.Empty(ProfileValidator.Validate(profile));
		var compiled = ProfileCompiler.Compile(profile, DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows));

		using var other = new HatTests();
		using var expected = Build(
			[
				_Stick.BindHat(2, HatDirection.DownLeft).UseLayer("aim"),
				_Stick.BindHat(1, HatDirection.UpRight).RouteTo(_Output.BindButton(1)),
				_Stick.BindHat(1, HatDirection.Up).RouteTo(_Output.BindButton(2)),
				_Stick.BindHat(2, HatDirection.Left).RouteTo(_Output.BindButton(3)).In("aim"),
				new ButtonMacroRoute { Binding = _Stick.BindHat(1, HatDirection.Down), OnPress = [_Output.BindButton(4).Press()], OnRelease = [_Output.BindButton(4).Release()] },
			],
			[new Layer("aim")]);
		using var actual = other.Build(compiled.Routes, compiled.Layers, compiled.MainLayer);

		var random = new Random(1);
		var states = new HashSet<string>();
		for (var frame = 0; frame < 600; frame++)
		{
			var hat = random.Next(1, 3);
			HatDirection? direction = random.Next(9) is var place and < 8 ? (HatDirection)place : null;
			_Stick.SetHat(hat, direction);
			other._Stick.SetHat(hat, direction);
			expected.ProcessWithDefaultFrameTime();
			actual.ProcessWithDefaultFrameTime();
			var state = State(_Output);
			Assert.Equal(state, State(other._Output));
			states.Add(state);
		}

		Assert.True(states.Count > 6, "The routes hardly did anything, so the comparison proves nothing.");
		return;

		static string State(FakeOutputDevice output) => string.Concat(Enumerable.Range(1, 4).Select(button => output.GetButtonState(button) ? '1' : '0'));
	}

	[Fact]
	public void Export_OfAScript_KeepsItsHats()
	{
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test",
			Routes = [new HatBinding(0, 2, HatDirection.DownLeft).RouteTo(new OutputButtonBinding(1, 3))],
			Script = @"C:\Users\someone\test.cs",
		});
		Assert.DoesNotContain(exported.Problems, static problem => problem.Severity == ProblemSeverity.Error);
		var source = Assert.IsType<HatSourceDto>(Assert.IsType<ButtonRouteDto>(Assert.Single(exported.Document.Routes!.Value)).Source);
		Assert.Equal((2, HatDirection.DownLeft), (source.Hat, source.Direction));
		Assert.True(exported.Document.Devices!.ContainsKey(source.Device));
	}

	[Fact]
	public void DeviceList_SaysHowManyHats()
	{
		var list = DeviceList.From("windows", [new(0, "Stick", Guid.Empty, [Axis.X], 8) { HatCount = 2 }, new(1, "Plain", Guid.Empty, [Axis.X], 8)], [], null);
		Assert.Equal([2, 0], list.Devices!.Value.Select(static device => device.HatCount));
		Assert.Equal(2, list.Devices!.Value[0].ToIdentity(default).HatCount);
		Assert.Equal([2, 0], DeviceList.Parse(list.ToJson()).Devices!.Value.Select(static device => device.HatCount));
		// A list from before hats were read.
		Assert.Null(DeviceList.Parse("""{ "system": "windows", "devices": [ { "productName": "Stick", "number": 0 } ] }""").Devices!.Value[0].HatCount);
	}

	[Fact]
	public void LiveControls_SendTheHats_OnlyOfADeviceThatHasSome()
	{
		var plain = _Fakes.AddInputDevice("Plain", deviceId: 1).AddAxis(Axis.X).AddButtons(1).Build();
		var controls = new TelemetryControls([], ImmutableDictionary<int, string>.Empty.Add(0, "stick").Add(1, "plain"), [_Stick, plain], [], []);

		Assert.True(controls.Read(null!));
		using var full = JsonDocument.Parse(Write(controls));
		var devices = full.RootElement.GetProperty("devices").EnumerateArray().ToArray();
		Assert.Equal("""[{"hat":1,"direction":null},{"hat":2,"direction":null}]""", devices[0].GetProperty("hats").GetRawText());
		Assert.False(devices[1].TryGetProperty("hats", out _));

		Assert.False(controls.Read(null!));
		_Stick.SetHat(2, HatDirection.DownRight);
		Assert.True(controls.Read(null!));
		Assert.Equal(
			"""{"full":false,"devices":[{"device":"stick","available":true,"axes":[],"buttons":[],"hats":[{"hat":2,"direction":"downRight"}]}]}""",
			Write(controls));

		_Stick.SetHat(2, null);
		Assert.True(controls.Read(null!));
		Assert.Contains("""[{"hat":2,"direction":null}]""", Write(controls));
		return;

		static string Write(TelemetryControls controls)
		{
			var buffer = new ArrayBufferWriter<byte>();
			using (var json = new Utf8JsonWriter(buffer))
			{
				json.WriteStartObject();
				controls.Write(json);
				json.WriteEndObject();
			}

			return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
		}
	}

	[Fact]
	public void SimulatedDevice_HasTheHatsThatWereSet()
	{
		var controls = new SimulatedControls();
		var device = new SimulatedInput(0, "Stick", new() { Name = "Stick" }, controls);
		controls.SetHat("stick", 3, HatDirection.Left);
		Assert.True(device.TryReadState(out var state, out _));
		Assert.Equal(HatDirection.Left, state.Hats[3]);
		Assert.Null(state.Hats[1]);
		controls.SetHat("STICK", 3, null);
		Assert.True(device.TryReadState(out state, out _));
		Assert.Equal(default, state.Hats);
	}

	// ---- names ----

	private static string WithHats(string hats) => Json(HatRoute).Replace("\"name\": \"Right stick\",", $"\"name\": \"Right stick\", \"hats\": {hats},");

	private static Endpoint Direction(ProfileDocument document, HatDirection direction, int hat = 1) =>
		new RouteText(document).Source(new HatSourceDto { Device = "stick", Hat = hat, Direction = direction });

	[Fact]
	public void Direction_WithoutAName_IsCalledByHatAndDirection()
	{
		var end = Direction(ProfileJson.Parse(Json(HatRoute)), HatDirection.UpRight);

		Assert.Equal("Hat 1 up right", end.Name);
		Assert.Equal("Right stick, Hat 1 up right", end.Origin);
		Assert.False(end.IsNamed);
		Assert.NotNull(end.Rename);
	}

	[Fact]
	public void Direction_OfANamedHat_IsCalledByIt_UnlessItHasItsOwnName()
	{
		var json = WithHats("""{ "1": { "name": "Trim", "directions": { "upRight": { "name": "Flaps" } } } }""");
		Assert.Empty(Problems(json));
		var document = ProfileJson.Parse(json);

		Assert.Equal("Trim up", Direction(document, HatDirection.Up).Name);
		Assert.Equal("Trim down left", Direction(document, HatDirection.DownLeft).Name);
		Assert.Equal("Flaps", Direction(document, HatDirection.UpRight).Name);
		Assert.True(Direction(document, HatDirection.Up).IsNamed);
		Assert.Equal("Hat 2 up", Direction(document, HatDirection.Up, hat: 2).Name);
		Assert.Equal("Trim", new RouteText(document).Hat("stick", 1).Name);
		Assert.Equal("Hat 2", new RouteText(document).Hat("stick", 2).Name);
		Assert.Equal(ProfileJson.Write(document), ProfileJson.Write(ProfileJson.Parse(ProfileJson.Write(document))));
	}

	[Fact]
	public void ANameOfAHatFromBeforeDirections_StillLoads() =>
		Assert.Equal("Trim left", Direction(ProfileJson.Parse(WithHats("""{ "1": { "name": "Trim" } }""")), HatDirection.Left).Name);

	[Fact]
	public void Renaming_KeepsOnlyWhatSaysSomething()
	{
		var document = ProfileJson.Parse(Json(HatRoute));

		document = Direction(document, HatDirection.Down).Rename!(document, " Gear ");
		Assert.Equal("Gear", Direction(document, HatDirection.Down).Name);
		Assert.Equal("Hat 1 up", Direction(document, HatDirection.Up).Name);

		document = new RouteText(document).Hat("stick", 1).Rename!(document, "Trim");
		Assert.Equal("Gear", Direction(document, HatDirection.Down).Name);
		Assert.Equal("Trim up", Direction(document, HatDirection.Up).Name);

		// The name of the hat goes, the one of its direction stays.
		document = new RouteText(document).Hat("stick", 1).Rename!(document, "");
		Assert.Equal("Gear", Direction(document, HatDirection.Down).Name);
		Assert.Null(document.Devices!["stick"].Hats!["1"].Name);

		document = Direction(document, HatDirection.Down).Rename!(document, null);
		Assert.Null(document.Devices!["stick"].Hats);
		Assert.Empty(ProfileValidator.Validate(LoadedProfile.FromDocument(document)));
	}

	[Fact]
	public void ADirectionThatNoHatHas_IsRefused() =>
		Assert.Equal(["Error hat.direction @ devices.stick.hats.1.directions.north"], Problems(WithHats("""{ "1": { "directions": { "north": { "name": "N" } } } }""")));

	// ---- listening ----

	[Fact]
	public void Listening_FindsTheDirectionThatWasPushed_ADiagonalByItself()
	{
		var stick = new FakeJoystickDevice(7, "Stick", [Axis.X], 4, hatCount: 2);
		var sent = new List<JsonElement>();
		var now = 0.0;
		var loop = new ListenLoop("windows", [stick], null, null, ListenMessages.Usual);
		loop.Restart(TimeSpan.Zero, _ => { });

		void Run(double ms)
		{
			for (var end = now + ms; now < end;)
			{
				now += 5;
				loop.Poll(TimeSpan.FromMilliseconds(now), message => sent.Add(JsonDocument.Parse(message).RootElement));
			}
		}

		stick.SetHat(2, HatDirection.UpRight);
		Run(300);
		stick.SetHat(2, null);
		Run(300);

		// One control, also if it is said again when the hat is let go.
		Assert.Single(sent.Select(static message => message.GetProperty("candidate").GetInt32()).Distinct());
		var control = sent[0].GetProperty("control");
		Assert.Equal("hat", control.GetProperty("kind").GetString());
		Assert.Equal(2, control.GetProperty("hat").GetInt32());
		Assert.Equal("upRight", control.GetProperty("direction").GetString());
		Assert.Equal(0, sent[0].GetProperty("device").GetProperty("number").GetInt32());

		var read = ListenMessages.ReadCandidate(sent[0]);
		Assert.Equal(RuntimeControlKind.Hat, read.Control.Kind);
		Assert.Equal((2, HatDirection.UpRight), ListenMessages.HatOf(read.Control));

		// From the diagonal on to "up": that is another control, and found as well.
		sent.Clear();
		stick.SetHat(1, HatDirection.UpLeft);
		Run(100);
		stick.SetHat(1, HatDirection.Up);
		Run(300);
		Assert.Equal(["upLeft", "up"], sent.Select(static message => message.GetProperty("control").GetProperty("direction").GetString()).Distinct());
	}

	[Fact]
	public void Listening_ForButtonsOnly_LeavesHatsOut()
	{
		var stick = new FakeJoystickDevice(7, "Stick", [Axis.X], 4, hatCount: 1);
		var sent = new List<string>();
		var loop = new ListenLoop("windows", [stick], null, null, [RuntimeControlKind.Button]);
		loop.Restart(TimeSpan.Zero, _ => { });
		stick.SetHat(1, HatDirection.Left);
		for (var now = 5; now < 400; now += 5)
		{
			loop.Poll(TimeSpan.FromMilliseconds(now), sent.Add);
		}

		Assert.Empty(sent);
		Assert.Equal([RuntimeControlKind.Hat], ListenMessages.Kinds(["hat"])!.Value);
	}

	[Fact]
	public void Directions_AreWrittenAsAHatSourceWritesThem()
	{
		Assert.Equal("upRight", HatDto.Key(HatDirection.UpRight));
		Assert.All(All, static direction => Assert.True(HatDto.TryParseDirection(HatDto.Key(direction), out var back) && back == direction));
		Assert.False(HatDto.TryParseDirection("UpRight", out _));
	}
}
