using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A device that an extension both writes to and reads, over one connection. See <see cref="FakeStick"/>.</summary>
public sealed class SharedDeviceTests() : ProfileWatchTestBase(new OutsideSourceApplyTests.Hosts())
{
	private readonly string _Name = Guid.NewGuid().ToString();

	private static string SetShift(string stick, int number) =>
		$$"""{ "kind": "custom", "type": "test.stickShift", "values": { "stick": "{{stick}}", "number": {{number}} } }""";

	private string Routes(int button = 1, int shift = 1) =>
		$$"""
		{ "kind": "button", "id": "set", "layer": "main", "source": { "kind": "button", "device": "stick", "button": {{button}} }, "target": {{SetShift(_Name, shift)}} },
		{ "kind": "button", "id": "read", "layer": "main", "source": { "kind": "computed", "source": "second" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } }
		""";

	private string WithState(string json) =>
		json.Replace("\"curves\": {", $$"""
			"computed": { "second": { "type": "test.stickState", "settings": { "stick": "{{_Name}}", "number": 2 } } }, "curves": {
			""");

	[Fact]
	public void ItIsWrittenTo_AndRead_OverOneConnection()
	{
		var device = FakeStick.Named(_Name);
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(4).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(4).Build();
		var profile = Load(WithState(Json(Routes())));
		Assert.Empty(ProfileValidator.Validate(profile, CustomTypes.All));

		using (var runtime = ProfileRuntime.Build(profile, fakes.InputDeviceFactory, fakes.OutputDeviceFactory, CustomTypes.All))
		{
			stick.PressButton(1);
			runtime.ProcessFrame();
			Assert.Equal(["open", "1 on"], device.Log);
			Assert.False(output.GetButtonState(2));

			device.SetByHand(2, true);
			runtime.ProcessFrame();
			Assert.True(output.GetButtonState(2));
		}

		Assert.Equal(["open", "1 on", "1 off", "close"], device.Log);
	}

	/// <summary>The new version opens its own before the old one closes, so there is always somebody who has the connection.</summary>
	[Fact]
	public async Task AnApply_KeepsTheConnection()
	{
		var device = FakeStick.Named(_Name);
		Edit(Routes(), WithState, isApply: true);
		await _Supervisor.SwitchToAsync(Entry()).WaitAsync(_Patience, TestContext.Current.CancellationToken);
		Until(() => !device.Log.IsEmpty, "It was not opened.");

		Edit(Routes(button: 2, shift: 3), WithState, isApply: true);
		await _Supervisor.ApplyAsync(Entry()).WaitAsync(_Patience, TestContext.Current.CancellationToken);
		Assert.Empty(_Failures);
		Assert.Equal(["open"], device.Log);

		await _Supervisor.StopAsync().WaitAsync(_Patience, TestContext.Current.CancellationToken);
		Until(() => device.Log.Count == 2, "It was not closed.");
		Assert.Equal(["open", "close"], device.Log);
	}

	/// <summary>As it would be with a real one: what the output sets comes back through the source.</summary>
	[Fact]
	public void TheSameState_OnBothSides_IsRefused() =>
		Assert.Equal(["outside.loop"], ProfileValidator.Validate(Load(WithState(Json($$"""
			{ "kind": "button", "id": "r", "layer": "main", "source": { "kind": "computed", "source": "second" }, "target": {{SetShift(_Name, 2)}} }
			"""))), CustomTypes.All).Select(static problem => problem.Code));

	private const string Set = """{ "kind": "button", "id": "set", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 }, "target": { "kind": "custom", "type": "test.stickShift", "values": { "stick": "NAME", "number": 1 } } }""";

	[Fact]
	public void AnOutput_SaysWhatKeepsItFromWorking()
	{
		using var rig = new OutsideSourceProfileTests.Rig("", Set, isWatch: false);
		Assert.Equal("{}", rig.Problems());
		rig.OtherStick.Problem = "The stick isn’t there.";
		var told = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(rig.Problems())!;
		var (key, text) = Assert.Single(told);
		Assert.StartsWith("Output test.stickShift  {\"number\":1,\"stick\":", key, StringComparison.Ordinal);
		Assert.Equal("The stick isn’t there.", text);
	}

	/// <summary>While nobody runs the profile, its outputs are left alone, so they know nothing either.</summary>
	[Fact]
	public void WhileOnlyWatched_ItIsNotOpened()
	{
		using var rig = new OutsideSourceProfileTests.Rig("", Set, isWatch: true);
		Assert.False(rig.IsToldAgain());
		Assert.Empty(rig.OtherStick.Log);
	}
}
