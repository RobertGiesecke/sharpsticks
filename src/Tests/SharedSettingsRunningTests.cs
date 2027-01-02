using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;
using static SharpSticks.Tests.SharedSettingsProfileTests;

namespace SharpSticks.Tests;

/// <summary>Settings that are set once and change while a profile runs, and what this PC has for all profiles.</summary>
public sealed class SharedSettingsRunningTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks defaults").FullName;
	private readonly List<string> _Restarted = [];

	public SharedSettingsRunningTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
	}

	public void Dispose()
	{
		_Fakes.Dispose();
		Directory.Delete(_Home, recursive: true);
	}

	private static Dictionary<string, double> Values(string name, double value) => new() { [name] = value };

	/// <summary>A zone that lets go a little outside, which is the margin that it follows.</summary>
	private static string Zone(string more = "", string root = "") => Document(
		$$""" "computed": { "s": { "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "x" }, "min": 0.2, "max": 0.5{{more}} } } }, "namedSettings": { "wide": { "type": "zoneSettings", "values": { "margin": 0.025 } } }{{root}} """,
		Press(1, "s"), """{ "id": "combat", "defaults": [{ "type": "zoneSettings", "values": { "margin": 0.02 } }] }""", """{ "kind": "hold", "id": "h", "layer": "combat", "source": { "kind": "button", "device": "stick", "button": 8 } }""");

	[Theory]
	[InlineData("settings:profile:zoneSettings", "", false)]
	[InlineData("settings:pc:zoneSettings", "", false)]
	[InlineData("settings:mode:combat:zoneSettings", "", true)]
	[InlineData("settings:named:wide", ", \"settings\": \"wide\"", false)]
	public void EveryLevel_IsTuned_AndWhatHasBegunKeepsItsValue(string id, string more, bool isInCombat)
	{
		using var profile = ProfileRuntime.Build(Load(Zone(more)), _Fakes.InputDeviceFactory, _Fakes.OutputDeviceFactory, settings: new() { EnableLiveTuning = true });
		_Stick.SetButtonState(8, isInCombat);
		Assert.True(IsOnAfter(profile, 0.4));
		// A part of the travel: 0.15 on this axis.
		Assert.True(profile.TryTune(id, Values("margin", 0.075)));

		// It went in with the other margin.
		Assert.False(IsOnAfter(profile, 0.6));
		Assert.True(IsOnAfter(profile, 0.4));
		Assert.True(IsOnAfter(profile, 0.6));
		Assert.False(IsOnAfter(profile, 0.7));
	}

	private bool IsOnAfter(ProfileRuntime<FakeJoystickDevice, FakeOutputDevice> profile, double x)
	{
		_Stick.SetAxisValue(Axis.X, x);
		profile.ProcessFrame();
		return _Output.GetButtonState(1);
	}

	[Fact]
	public void WhatCantBeTuned_IsRefused()
	{
		using var profile = ProfileRuntime.Build(Load(Zone()), _Fakes.InputDeviceFactory, _Fakes.OutputDeviceFactory, settings: new() { EnableLiveTuning = true });
		Assert.False(profile.TryTune("settings:profile:zoneSettings", Values("margin", 2)));
		Assert.False(profile.TryTune("settings:profile:zoneSettings", Values("wrong", 0.1)));
		Assert.False(profile.TryTune("settings:profile:nobodys", Values("margin", 0.1)));
		Assert.False(profile.TryTune("settings:mode:main:zoneSettings", Values("margin", 0.1)));
		Assert.False(profile.TryTune("settings:mode:other:zoneSettings", Values("margin", 0.1)));
		Assert.False(profile.TryTune("settings:named:other", Values("margin", 0.1)));
		Assert.False(profile.TryTune("settings:x", Values("margin", 0.1)));
	}

	/// <summary>A state that is built again must not be taken for the one whose numbers were only tuned.</summary>
	[Fact]
	public void ATunedProfile_DoesntRunLikeItsFile()
	{
		var outputs = new ProfileOutputs<FakeOutputDevice>(_Fakes.OutputDeviceFactory);
		ProfileRuntime<FakeJoystickDevice, FakeOutputDevice> Build(StoredDefaults? pc = null) => ProfileRuntime.Build(Load(Zone()) with { DefaultsOfThisPc = pc }, _Fakes.InputDeviceFactory, outputs.Devices, kept: outputs, settings: new() { EnableLiveTuning = true });
		using var first = Build();
		using var second = Build();
		using var third = Build(StoredDefaults.Empty.With("zoneSettings", null, "margin", JsonValue.Create(0.1)));
		Assert.True(second.RunsLike(first));
		Assert.False(third.RunsLike(first));
		Assert.True(first.TryTune("settings:profile:zoneSettings", Values("margin", 0.15)));
		Assert.False(second.RunsLike(first));
	}

	// ---- The file of this PC ------------------------------------------------------------------------

	private string FilePath => Path.Combine(_Home, DefaultsFile.FileName);

	private EditorSession Open(EditorServices services, List<string> told)
	{
		Directory.CreateDirectory(_Home);
		var session = new EditorSession(new ProfileStore(new(_Home), static () => null), "secret") { Services = services, Push = told.Add };
		session.Handle(EditorHello.Text);
		return session;
	}

	private EditorServices Services()
	{
		var services = new EditorServices { Defaults = new DefaultsStore(FilePath) };
		services.Sessions.DefaultsChanged += _Restarted.Add;
		return services;
	}

	[Fact]
	public void AChangeForAllProfiles_IsStored_AndEverybodyHearsOfIt()
	{
		File.WriteAllText(Path.Combine(_Home, "one.json"), Zone());
		List<string> told = [], others = [];
		var services = Services();
		using var session = Open(services, told);
		using var other = Open(services, others);

		Assert.DoesNotContain("error", session.Handle("""{ "type": "defaults.set", "id": 5, "of": "zoneSettings", "setting": "margin", "value": 0.1 }"""));
		Assert.Equal(0.1, DefaultsFile.Read(FilePath).Find("zoneSettings", null)!.Values!["margin"]!.GetValue<double>());
		Assert.Contains(others, static message => message.Contains("defaults.changed") && message.Contains("0.1"));
		Assert.Contains("0.1", other.Handle("""{ "type": "defaults.get", "id": 6 }"""));
		Assert.Equal(["test"], _Restarted);

		// Gone again, and no profile among those in the folder.
		session.Handle("""{ "type": "defaults.set", "id": 7, "of": "zoneSettings", "setting": "margin", "value": null }""");
		Assert.Equal(StoredDefaults.Empty, DefaultsFile.Read(FilePath));
		Assert.Equal(["test"], new ProfileStore(new(_Home), static () => null).List().Select(static profile => profile.Id));
	}

	[Fact]
	public void AChangeByHand_IsNoticed_AndABrokenFileIsKept()
	{
		File.WriteAllText(Path.Combine(_Home, "one.json"), Zone());
		var told = new List<string>();
		var services = Services();
		var store = new ProfileStore(new(_Home), static () => null);
		using var session = Open(services, told);
		services.Sessions.NoticeFiles(store);
		Assert.Empty(_Restarted);

		File.WriteAllText(FilePath, """{ "formatVersion": 1, "defaults": [{ "type": "zoneSettings", "values": { "margin": 0.1 } }] }""");
		services.Sessions.NoticeFiles(store);
		services.Sessions.NoticeFiles(store);
		Assert.Equal(["test"], _Restarted);
		Assert.Single(told, static message => message.Contains("defaults.changed"));

		File.WriteAllText(FilePath, "{ broken");
		services.Sessions.NoticeFiles(store);
		Assert.Equal(["test"], _Restarted);
		Assert.Contains("The defaults of this PC can", told[^1]);
		Assert.Contains("defaults.read", session.Handle("""{ "type": "defaults.set", "id": 5, "of": "zoneSettings", "setting": "margin", "value": 0.1 }"""));
		Assert.Equal("{ broken", File.ReadAllText(FilePath));
		Assert.Null(Load(Zone()).WithThisPc(FilePath).DefaultsOfThisPc);
	}
}
