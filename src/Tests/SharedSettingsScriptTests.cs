using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;
using static SharpSticks.Tests.SharedSettingsProfileTests;

namespace SharpSticks.Tests;

/// <summary>Settings that are set once, as a script and back, and for somebody else.</summary>
public sealed class SharedSettingsScriptTests
{
	private const string Zones =
		"""
		{ "kind": "zones", "id": "r", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "zones": [
			{ "id": "z1", "min": 0.2, "max": 0.5, "mode": "pulse", "settings": "long", "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } },
			{ "id": "z2", "min": 0.5, "max": 0.7, "mode": "pulse", "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } }] }
		""";

	private static ProfileDocument ThroughAScript(string json, out string text)
	{
		var script = ProfileScript.Export(Load(json), CustomKinds.Empty, "1.2.3");
		text = script.Text;
		Assert.DoesNotContain("TODO", text);
		var run = CompiledScript.Run(text);
		return ProfileExporter.Export(new() { Name = run.Name, Routes = run.Routes, Layers = run.Layers, MainLayer = run.MainLayer, Defaults = run.Defaults, DefaultsOfThisPc = run.DefaultsOfThisPc }).Document;
	}

	private static string Text(ImmutableArray<DefaultSettingsDto>? defaults) => string.Join("; ", defaults.OrEmpty().Select(static one => $"{one.Type} {one.Named} {one.Values?.ToJsonString()}"));

	[Fact]
	public void EveryLevel_ComesBackFromTheScript()
	{
		var made = ThroughAScript(Document(
			"""
			"defaults": [{ "type": "tapTimes", "values": { "longestMs": 250, "pulseMs": 50 } }, { "type": "zoneSettings", "named": "long" }],
			"namedSettings": { "long": { "type": "zoneSettings", "name": "Long one", "values": { "pulseMs": 200, "margin": 0.02 } } },
			"computed": { "s": { "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "y" }, "min": 0.1, "max": 0.3, "settings": "long" } } }
			""", Zones + "," + Press(5, "s"),
			"""{ "id": "combat", "name": "Combat", "defaults": [{ "type": "tapTimes", "values": { "longestMs": 180 } }] }, { "id": "guns", "name": "Guns", "base": "combat", "defaults": [{ "type": "tapTimes", "values": { "heldMs": 300 } }, { "type": "zoneSettings", "named": "long" }] }"""), out var text);

		Assert.Contains("new TapTimes { LongestMs = 250, PulseMs = 50, EvenIfUsual = [nameof(TapTimes.PulseMs)] }", text);
		Assert.Contains(""".Defaults<TapTimes>(settings => settings with { LongestMs = 180 })""", text);
		Assert.Contains("new ZoneSettings { Name = \"Long one\", ", text);
		var (id, named) = Assert.Single(made.NamedSettings!);
		Assert.Equal(("Long one", "zoneSettings", """{"margin":0.02,"pulseMs":200}"""), (named.Name, named.Type, named.Values!.ToJsonString()));
		Assert.Equal($$"""tapTimes  {"longestMs":250,"pulseMs":50}; zoneSettings {{id}} """, Text(made.Defaults));
		Assert.Equal("""tapTimes  {"longestMs":180}""", Text(made.Layers!.Value[1].Defaults));
		// The usual value, which is what the mode has anyway: the function can't say more than that.
		Assert.Equal($"zoneSettings {id} ", Text(made.Layers!.Value[2].Defaults));
		Assert.Equal([id, null], made.Routes!.Value.OfType<ZonesRouteDto>().SelectMany(static zones => zones.Zones).Select(static zone => zone.Settings));
		Assert.Equal(id, made.Computed!.Values.Single().Settings["settings"]!.GetValue<string>());
	}

	/// <summary>Values over named ones, in the profile.</summary>
	[Fact]
	public void ChangedNamedSettings_DoTheSame()
	{
		var made = ThroughAScript(Document(
			"""
			"defaults": [{ "type": "tapTimes", "named": "quick", "values": { "heldMs": 300, "pulseMs": 20 } }],
			"namedSettings": { "quick": { "type": "tapTimes", "name": "Quick", "values": { "heldMs": 200, "longestMs": 300 } } }
			""", ButtonRoute), out var text);

		Assert.Contains("quick with { HeldMs = 300, PulseMs = 20, EvenIfUsual = [nameof(TapTimes.LongestMs), nameof(TapTimes.HeldMs)] }", text);
		var values = Assert.Single(made.NamedSettings!).Value.Values!;
		Assert.Equal((300, 300, 20), (values["heldMs"]!.GetValue<double>(), values["longestMs"]!.GetValue<double>(), values["pulseMs"]!.GetValue<double>()));
	}

	/// <summary>The types of an extension, in C# and in the profile.</summary>
	[Fact]
	public void AnExtension_IsExportedToo()
	{
		var tempo = new Tempo { Name = "Hard", Strength = 3, EvenIfUsual = [nameof(Tempo.Twice)] };
		var combat = new Layer("Combat").Defaults<Tempo>(static below => below with { Steps = below.Steps + 1, How = Tempo.Kind.Soft });
		var made = ProfileExporter.Export(new()
		{
			Name = "Test", Layers = [combat, new Layer("Guns", "Combat").Defaults<Tempo>(static below => below with { Steps = below.Steps + 1 }), new Layer("Broken").Defaults<Tempo>(static _ => throw new InvalidOperationException())],
			Defaults = [tempo], CustomTypes = CustomTypes.All,
			Routes = [new HeldButton { Button = new ButtonBinding(0, 1), Times = new() { HeldMs = 80 } }.RouteTo(new OutputButtonBinding(1, 1))],
		}).Document;

		Assert.Equal("""test.tempo Hard """, Text(made.Defaults));
		Assert.Equal("""{"strength":3,"twice":false}""", made.NamedSettings!["Hard"].Values!.ToJsonString());
		Assert.Equal("""{"steps":4,"how":"soft"}""", Assert.Single(made.Layers!.Value[1].Defaults.OrEmpty()).Values!.ToJsonString());
		Assert.Equal("""{"steps":5}""", Assert.Single(made.Layers!.Value[2].Defaults.OrEmpty()).Values!.ToJsonString());
		Assert.Null(made.Layers!.Value[3].Defaults);
		Assert.Contains(made.Origin!.Notes.OrEmpty(), static note => note.Code == "defaults.not-exported");
		// One without a name gets that of its kind.
		Assert.Equal("Taps", made.NamedSettings[made.Computed!.Values.Single().Settings["times"]!.GetValue<string>()].Name);
	}

	[Fact]
	public void AScript_OnlyFollowsThisPc_IfTheProfileTakesSomethingFromThere()
	{
		var profile = Load(Document(""" "defaults": [] """, Zones));
		var taps = DefaultsFile.Parse("""{ "formatVersion": 1, "defaults": [{ "type": "tapTimes", "values": { "heldMs": 400 } }] }""");
		var zones = DefaultsFile.Parse("""{ "formatVersion": 1, "defaults": [{ "type": "zoneSettings", "values": { "pulseMs": 90 } }] }""");

		Assert.DoesNotContain("ReadThisPc", ProfileScript.Export(profile with { DefaultsOfThisPc = taps }, null, "1").Text);
		Assert.Contains("\tDefaultsOfThisPc = SharedSettings.ReadThisPc(),\n", ProfileScript.Export(profile with { DefaultsOfThisPc = zones }, null, "1").Text);
	}

	/// <summary>It has to do the same on another PC, so what it has from this one goes along, and nothing else.</summary>
	[Theory]
	[InlineData("", """zoneSettings  {"pulseMs":90,"margin":0.05}; test.tempo  {"steps":9}""")]
	[InlineData(""" "defaults": [{ "type": "zoneSettings", "values": { "pulseMs": 70 } }] """, """zoneSettings  {"pulseMs":70,"margin":0.05}; test.tempo  {"steps":9}""")]
	[InlineData(""" "defaults": [{ "type": "zoneSettings", "named": "long" }] """, """zoneSettings long {"margin":0.05}; test.tempo  {"steps":9}""")]
	public void ForSomebodyElse_WhatItHasFromThisPc_GoesAlong(string root, string expected)
	{
		var stored = DefaultsFile.Parse("""{ "formatVersion": 1, "defaults": [{ "type": "zoneSettings", "values": { "pulseMs": 90, "margin": 0.05 } }, { "type": "tapTimes", "values": { "heldMs": 400 } }, { "type": "test.tempo", "values": { "steps": 9 } }] }""");
		var kinds = CustomKinds.FromSchemas([..CustomTypes.All.Select(static kind => kind.Schema), new()
		{
			Type = "test.beat", Category = CustomCategories.Source, Output = CustomOutputs.Button,
			Properties = [new() { Name = "tempo", Value = CustomValueKinds.SharedSettings, SharedSettings = "test.tempo" }],
		}]);
		var document = Load(Document(""" "namedSettings": { "long": { "type": "zoneSettings", "values": { "pulseMs": 200 } } }, "computed": { "b": { "type": "test.beat", "settings": {} } } """ + (root.Length > 0 ? "," + root : ""), Zones)).Document;

		Assert.Equal(expected, Text(SharedSettingUses.WithThisPc(document, stored, kinds).Defaults));
		Assert.Same(document, SharedSettingUses.WithThisPc(document, null, kinds));
	}

	[Fact]
	public void Uses_SayWhatIsChosenAndWhatIsSetThere()
	{
		var document = Load(Document($$""" "computed": { "s": {{Held(", \"heldMs\": 50, \"times\": \"quick\"")}} }, "namedSettings": { "quick": { "type": "tapTimes" } } """, Zones + "," + Press(5, "s"))).Document;

		Assert.Equal(["tapTimes quick heldMs", "zoneSettings  ", "zoneSettings long "],
			SharedSettingUses.Of(document, CustomTypes.All).Select(static use => $"{use.Kind.Schema.Type} {use.Named} {string.Join(",", use.Own)}").Order(StringComparer.Ordinal));
	}
}
