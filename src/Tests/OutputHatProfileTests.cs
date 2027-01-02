using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Hats of virtual sticks in a profile: how it runs, its script, and a script as a profile.</summary>
public sealed class OutputHatProfileTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public OutputHatProfileTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).AddHats(1).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).AddHats(2).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private static string To(string id, int button, int hat, string direction) =>
		$$"""{ "kind": "button", "id": "{{id}}", "layer": "main", "source": { "kind": "button", "device": "stick", "button": {{button}} }, "target": { "kind": "outputHat", "output": "vjoy", "hat": {{hat}}, "direction": "{{direction}}" } }""";

	private static string Step(string kind) => $$"""{ "kind": "{{kind}}", "output": "vjoy", "hat": 2, "direction": "downLeft" }""";

	private static readonly string Macro =
		$$"""{ "kind": "macro", "id": "look", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 3 }, "onPress": [{{Step("pressHat")}}], "onRelease": [{{Step("releaseHat")}}] }""";

	private static string Profile(int? hats = 2, string names = "") =>
		Json(string.Join(",", To("up", 1, 1, "up"), To("right", 2, 1, "right"), Macro)).Replace("\"buttonCount\": 16,", $"\"buttonCount\": 16, {(hats is null ? null : $"\"hatCount\": {hats}, ")}{names}", StringComparison.Ordinal);

	private Runtime<FakeJoystickDevice, FakeOutputDevice> Build(ImmutableArray<IConfigurableRoute> routes) =>
		(Runtime<FakeJoystickDevice, FakeOutputDevice>)Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
			DeviceOwnership = DeviceOwnership.Caller, Routes = routes,
		});

	private void Frame(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime)
	{
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(10));
		runtime.ProcessFrame();
	}

	private void Runs(ImmutableArray<IConfigurableRoute> routes)
	{
		using var runtime = Build(routes);
		Assert.Equal([null, HatDirection.Up, HatDirection.UpRight, HatDirection.Right], new[] { (false, false), (true, false), (true, true), (false, true) }.Select(held =>
		{
			_Stick.SetButtonState(1, held.Item1);
			_Stick.SetButtonState(2, held.Item2);
			Frame(runtime);
			return _Output.GetHat(1);
		}));
		_Stick.SetButtonState(3, true);
		Frame(runtime);
		Assert.Equal(HatDirection.DownLeft, _Output.GetHat(2));
		_Stick.SetButtonState(3, false);
		Frame(runtime);
		Assert.Null(_Output.GetHat(2));
	}

	[Fact]
	public void AProfile_PushesThem() => Runs(ProfileCompiler.Compile(Load(Profile()), new Dictionary<string, int> { ["stick"] = 0 }).Routes);

	[Fact]
	public void ItsScript_DoesTheSame_AndUsesItsNames()
	{
		var script = ProfileScript.Export(Load(Profile(names: """ "hatNames": { "1": { "directions": { "up": { "name": "Trim up" } } } }, """)), null, "1.2.3");
		Assert.Contains("BindHat(1, HatDirection.Up)", script.Text, StringComparison.Ordinal);
		Assert.Contains("TrimUp", script.Text, StringComparison.OrdinalIgnoreCase);
		Assert.Contains(", hatCount: 2)", script.Text, StringComparison.Ordinal);
		Runs(CompiledScript.Run(script.Text).Routes);
	}

	[Fact]
	public void AScript_BecomesAProfile_WithItsHats()
	{
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", Script = @"C:\Users\someone\test.cs",
			Routes =
			[
				new ButtonBinding(0, 1).RouteTo(new OutputHatBinding(1, 3, HatDirection.Up)),
				new ButtonMacroRoute { Binding = new ButtonBinding(0, 2), OnPress = [new OutputHatBinding(1, 2, HatDirection.Left).Press()], OnRelease = [new OutputHatBinding(1, 2, HatDirection.Left).Release()] },
			],
		});
		Assert.DoesNotContain(exported.Problems, static problem => problem.Severity == ProblemSeverity.Error);
		var output = Assert.Single(exported.Document.Outputs!);
		Assert.Equal(3, output.Value.HatCount);
		Assert.Equal(new OutputHatTargetDto { Output = output.Key, Hat = 3, Direction = HatDirection.Up }, exported.Document.Routes!.Value.OfType<ButtonRouteDto>().Single().Target);
		Assert.Equal(new PressHatDto { Output = output.Key, Hat = 2, Direction = HatDirection.Left }, Assert.Single(exported.Document.Routes!.Value.OfType<MacroRouteDto>().Single().OnPress.OrEmpty()));
	}

	/// <summary>The library settles which route everything gets, so the profile has those and can change each of them.</summary>
	[Fact]
	public void AWholeDevice_BecomesItsRoutes()
	{
		// It stays declared for all other tests, and none of them has this number.
		var declared = DeclaredOutputDevices.Register(69, 16, [Axis.X], hatCount: 1);
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", Script = @"C:\Users\someone\test.cs", Routes = [_Stick.RouteAllTo(declared)],
		});
		Assert.DoesNotContain(exported.Problems, static problem => problem.Severity == ProblemSeverity.Error);
		var routes = exported.Document.Routes!.Value;
		Assert.Equal((1, 8, 4), (routes.OfType<AxisRouteDto>().Count(), routes.OfType<ButtonRouteDto>().Count(static route => route.Target is OutputButtonTargetDto), routes.OfType<ButtonRouteDto>().Count(static route => route.Target is OutputHatTargetDto)));
	}

	[Theory]
	[InlineData(2, null)]
	[InlineData(null, null)]
	[InlineData(1, "output.hat")]
	public void AHat_OverTheNumberOfTheProfile_IsAnError(int? count, string? code) =>
		Assert.Equal(code, ProfileValidator.Validate(Load(Profile(count))).FirstOrDefault(static problem => problem.Severity == ProblemSeverity.Error)?.Code);

	[Fact]
	public void WhatAMacroHolds_IsSentWithItsDirection() => Assert.All(
		from hat in Enumerable.Range(1, OutputHatTargetDto.MaxHats) from direction in Enum.GetValues<HatDirection>() select (hat, direction),
		static pushed => Assert.Equal(pushed, LiveHeldControl.OfHat(3, pushed.hat, pushed.direction).Hat));

	// ---- Send it in 3 s -------------------------------------------------------------------------------

	[Fact]
	public void AnOrder_ComesBackFromItsText()
	{
		OutputSend[] orders = [new() { Output = "vjoy", Axis = Axis.Rz }, new() { Output = "vjoy", Button = 128, Times = 3 }, new() { Output = "vjoy", Hat = 4, Direction = HatDirection.DownLeft }];
		Assert.All(orders, static order => Assert.Equal(order, OutputSend.FromJson(order.ToJson())));
		Assert.DoesNotContain('\n', orders[2].ToJson());
	}

	[Fact]
	public void TheRunningProfile_PressesIt_AndOnlyWhatItHas()
	{
		using var kept = new ProfileOutputs<FakeOutputDevice>(_Fakes.OutputDeviceFactory);
		using var profile = ProfileRuntime.Build(Load(Profile()), _Fakes.InputDeviceFactory, _Fakes.OutputDeviceFactory, CustomTypes.All, kept);
		Assert.False(profile.Send(new() { Output = "gone", Button = 1 }));
		Assert.True(profile.Send(new() { Output = "vjoy", Hat = 2, Direction = HatDirection.Up }));
		profile.ProcessFrame();
		Assert.Null(_Output.GetHat(2));
		Assert.True(profile.Send(null));
	}

	[Fact]
	public async Task TheProcessOfAProfile_HearsIt()
	{
		using var toProfile = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
		using var commands = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, toProfile.ClientSafePipeHandle);
		using var host = new SupervisedRunnerHost(new StreamReader(commands), Stream.Null);
		var heard = System.Threading.Channels.Channel.CreateUnbounded<OutputSend?>();
		host.OfferSend(heard.Writer.TryWrite);
		using var stop = new CancellationTokenSource();
		using var _ = host.StopWhenAsked(stop);
		await using var input = new StreamWriter(toProfile) { AutoFlush = true };
		var token = TestContext.Current.CancellationToken;
		var order = new OutputSend { Output = "vjoy", Button = 5, Times = 3 };

		await input.WriteLineAsync(RunnerMessage.PressCommand + order.ToJson());
		Assert.Equal(order, await heard.Reader.ReadAsync(token));
		await input.WriteLineAsync(RunnerMessage.PressCommand);
		Assert.Null(await heard.Reader.ReadAsync(token));
	}
}
