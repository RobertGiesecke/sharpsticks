using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Settings that are set once, in a profile that is checked, built and run.</summary>
public sealed class SharedSettingsProfileTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;

	public SharedSettingsProfileTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
	}

	public void Dispose()
	{
		_Runtime?.Dispose();
		_Fakes.Dispose();
	}

	/// <summary>A button that is on once the first one was held for long enough, with what is given set at the place itself.</summary>
	internal static string Held(string more = "") => $$"""{ "type": "test.heldButton", "settings": { "button": { "kind": "button", "device": "stick", "button": 1 }{{more}} } }""";

	internal static string Press(int button, string state) =>
		$$"""{ "kind": "button", "id": "r{{button}}", "layer": "main", "source": { "kind": "computed", "source": "{{state}}" }, "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} } }""";

	/// <param name="root">Properties of the profile itself, in place of those that it has.</param>
	internal static string Document(string root, string routes = "", string layers = "", string layerControls = "")
	{
		var profile = JsonNode.Parse(Json(routes, layers, layerControls))!.AsObject();
		foreach (var (name, value) in JsonNode.Parse($"{{ {root} }}")!.AsObject().ToArray())
		{
			profile[name] = value?.DeepClone();
		}

		return profile.ToJsonString();
	}

	private static StoredDefaults Pc(string defaults) => DefaultsFile.Parse($$"""{ "formatVersion": 1, "defaults": [{{defaults}}] }""");

	/// <summary>As a program does it that runs the profile, but with the time of the test.</summary>
	private void Build(string json, string? pc = null)
	{
		var compiled = ProfileCompiler.Compile(Load(json) with { DefaultsOfThisPc = pc is null ? null : Pc(pc) }, new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All);
		_Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = compiled.Name, ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
			MainLayer = compiled.MainLayer, Layers = compiled.Layers, Routes = compiled.Routes, Defaults = compiled.Defaults, DefaultsOfThisPc = compiled.DefaultsOfThisPc,
		});
	}

	private string Step(double milliseconds, int count = 1)
	{
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(milliseconds));
		_Runtime!.ProcessFrame();
		return string.Concat(Enumerable.Range(1, count).Select(button => _Output.GetButtonState(button) ? '1' : '0'));
	}

	/// <summary>How long the first button has to be held, in steps of 10 ms.</summary>
	private double HeldFor()
	{
		_Stick.SetButtonState(1, true);
		Step(0);
		for (var at = 10; at <= 1000; at += 10)
		{
			if (Step(10) == "1")
			{
				_Stick.SetButtonState(1, false);
				Step(1);
				return at;
			}
		}

		throw new Xunit.Sdk.XunitException("It was never long enough.");
	}

	[Theory]
	[InlineData(", \"heldMs\": 50, \"times\": \"quick\"", true, true, true, true, 50)]
	[InlineData(", \"times\": \"quick\"", true, true, true, true, 100)]
	[InlineData("", true, true, true, true, 150)]
	[InlineData("", false, true, true, true, 200)]
	[InlineData("", false, false, true, true, 250)]
	[InlineData("", false, false, false, true, 400)]
	[InlineData("", false, false, false, false, 300)]
	public void TheFirstLevelThatSaysAValue_Counts(string place, bool isInMode, bool isInBase, bool isInProfile, bool isOnPc, double expected)
	{
		const string values = """ "defaults": [{ "type": "tapTimes", "values": { "heldMs": MS } }] """;
		var (combat, guns) = (isInBase ? "," + values.Replace("MS", "200") : "", isInMode ? "," + values.Replace("MS", "150") : "");
		Build(Document($$""" "computed": { "s": {{Held(place)}} }, "namedSettings": { "quick": { "type": "tapTimes", "name": "Quick", "values": { "heldMs": 100 } } } """ + (isInProfile ? "," + values.Replace("MS", "250") : ""),
			Press(1, "s"), $$"""{ "id": "combat"{{combat}} }, { "id": "guns", "base": "combat"{{guns}} }""",
			"""{ "kind": "hold", "id": "h", "layer": "guns", "source": { "kind": "button", "device": "stick", "button": 8 } }"""),
			isOnPc ? """{ "type": "tapTimes", "values": { "heldMs": 400 } }""" : null);
		_Stick.SetButtonState(8, true);
		Step(1);

		Assert.Equal(expected, HeldFor());
	}

	/// <summary>A profile can take named settings instead of single values, and change some of them.</summary>
	[Fact]
	public void ALevel_CanTakeNamedSettings()
	{
		Build(Document($$""" "computed": { "s": {{Held()}} }, "namedSettings": { "quick": { "type": "tapTimes", "values": { "heldMs": 100, "pulseMs": 20 } } }, "defaults": [{ "type": "tapTimes", "named": "quick", "values": { "pulseMs": 30 } }] """, Press(1, "s")));

		Assert.Equal(100, HeldFor());
	}

	/// <summary>A stored value was set on purpose, also where it is the usual one.</summary>
	[Fact]
	public void TheUsualValue_CountsWhereItIsStored()
	{
		Build(Document($$""" "computed": { "s": {{Held()}} }, "defaults": [{ "type": "tapTimes", "values": { "heldMs": 300 } }] """, Press(1, "s")), """{ "type": "tapTimes", "values": { "heldMs": 400 } }""");

		Assert.Equal(300, HeldFor());
	}

	/// <summary>What this PC has and nobody can read is no reason not to run.</summary>
	[Fact]
	public void WrongDefaultsOfThisPc_DontCount()
	{
		Build(Document($$""" "computed": { "s": {{Held()}} } """, Press(1, "s")), """{ "type": "tapTimes", "values": { "heldMs": "long" } }, { "type": "of.others", "values": { "a": 1 } }""");

		Assert.Equal(300, HeldFor());
	}

	[Fact]
	public void AZone_TakesNamedSettings()
	{
		static string Zone(int button, string more) => $$"""{ "id": "z{{button}}", "min": 0.2, "max": 0.5, "mode": "pulse", "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} }{{more}} }""";
		Build(Document(""" "namedSettings": { "long": { "type": "zoneSettings", "values": { "pulseMs": 200 } } }, "defaults": [{ "type": "zoneSettings", "values": { "pulseMs": 100 } }] """,
			$$"""{ "kind": "zones", "id": "r", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "zones": [{{Zone(1, "")}}, {{Zone(2, ", \"settings\": \"long\"")}}, {{Zone(3, ", \"settings\": \"long\", \"pulseMs\": 50")}}] }"""));
		_Stick.SetAxisValue(Axis.X, 0.3);
		Assert.Equal("111", Step(1, 3));
		Assert.Equal("110", Step(50, 3));
		Assert.Equal("010", Step(50, 3));
		Assert.Equal("000", Step(100, 3));
	}

	[Theory]
	[InlineData(""" "defaults": [{ "type": "tapTimes", "values": { "ms": 5 } }] """, "value.unknown @ defaults[0].values.ms")]
	[InlineData(""" "defaults": [{ "type": "tapTimes", "values": { "heldMs": -5 } }] """, "value.range @ defaults[0].values.heldMs")]
	[InlineData(""" "defaults": [{ "type": "tapTimes", "values": { "heldMs": "5" } }] """, "value.type @ defaults[0].values.heldMs")]
	[InlineData(""" "namedSettings": { "a": { "type": "test.tempo", "values": { "how": "loud" } } } """, "value.option @ namedSettings.a.values.how")]
	[InlineData(""" "defaults": [{ "type": "nobodys" }] """, "defaults.unknown @ defaults[0]")]
	[InlineData(""" "namedSettings": { "a": { "type": "zoneSettings" } }, "computed": { "s": HELD } """, "settings.type @ computed.s.settings.times")]
	[InlineData(""" "computed": { "s": HELD } """, "settings.unknown @ computed.s.settings.times")]
	public void WhatIsWrong_IsReported(string root, string expected) => Assert.Contains(expected,
		ProfileValidator.Validate(Load(Document(root.Replace("HELD", Held(", \"times\": \"a\"")))), CustomTypes.All).Select(static problem => $"{problem.Code} @ {problem.Path}"));

	[Fact]
	public void TheFileOfThisPc_IsReadBack()
	{
		var stored = Pc("""{ "type": "tapTimes", "values": { "heldMs": 400 } }""");

		Assert.Equal(stored, DefaultsFile.Parse(DefaultsFile.ToJson(stored)));
		Assert.NotEqual(stored, StoredDefaults.Empty);
		// Two states of a profile with other defaults of this PC don't do the same.
		var profile = Load(Json());
		Assert.NotEqual(NamelessProfile.Of(profile with { DefaultsOfThisPc = stored }), NamelessProfile.Of(profile with { DefaultsOfThisPc = StoredDefaults.Empty }));
	}
}
