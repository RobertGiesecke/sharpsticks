using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What an extension offers, read at its place in a condition instead of by a state.</summary>
public sealed class DirectSourceTests
{
	private const string Button1 = """{ "kind": "button", "device": "stick", "button": 1 }""";

	/// <summary>An entry of <see cref="OfferedEntryTests.ShipState"/>.</summary>
	private const string Gear = """{ "kind": "extension", "type": "test.shipState", "settings": { "device": "stick", "field": "gear", "when": 2 } }""";

	private const string GearAgain = """{ "kind": "extension", "settings": { "when": 2, "field": "gear", "device": "stick" }, "type": "test.shipState" }""";

	private static string All(params string[] parts) => $$"""{ "kind": "group", "of": "all", "parts": [ {{string.Join(", ", parts)}} ] }""";
	private static string Hold(string source, string layer = "landing") => $$"""{ "kind": "hold", "id": "lc-{{layer}}", "source": {{source}}, "layer": "{{layer}}" }""";
	private static string State(string condition) => $$"""{ "type": "expression", "settings": { "condition": {{condition}} } }""";
	private static string Read(string id) => $$"""{ "kind": "computed", "source": "{{id}}" }""";

	private static string Route(string source) =>
		$$"""{ "kind": "button", "id": "r", "layer": "main", "source": {{source}}, "target": { "kind": "outputButton", "output": "vjoy", "button": 3 } }""";

	private static string Profile(string computed = "", string layerControls = "", string routes = "") =>
		Json(routes, """{ "id": "landing", "name": "Landing" }, { "id": "other", "name": "Other" }""", layerControls).Replace("\"curves\": {", $"\"computed\": {{ {computed} }}, \"curves\": {{");

	private static string[] Problems(ProfileDocument document) =>
		[..ProfileValidator.Validate(LoadedProfile.FromDocument(document), CustomTypes.All).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	private static string Plain(string json) => JsonNode.Parse(json)!.ToJsonString();

	[Fact]
	public void TheFile_HasIt_AtItsPlace()
	{
		var document = ProfileJson.Parse(Profile($"\"s\": {State(All(Button1, GearAgain))}", $"{Hold(Gear)}, {Hold(All(Button1, Gear), "other")}"));
		Assert.Empty(Problems(document));
		// All three read the same, so there is one.
		var id = Assert.Single(document.Computed!.Keys, static id => DirectSources.IsDirect(id));
		Assert.Equal(new ComputedButtonSourceDto { Source = id }, document.LayerControls!.Value[0].Source);

		var text = ProfileJson.Write(document);
		Assert.Contains("\"formatVersion\": 10", text, StringComparison.Ordinal);
		Assert.DoesNotContain("direct", text, StringComparison.Ordinal);
		var root = JsonNode.Parse(text)!;
		Assert.Equal(["s"], root["computed"]!.AsObject().Select(static entry => entry.Key));
		Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Gear), root["layerControls"]![0]!["source"]));
		Assert.Equal("test.shipState", (string?)root["computed"]!["s"]!["settings"]!["condition"]!["parts"]![1]!["type"]);
		Assert.Equal(text, ProfileJson.Write(ProfileJson.Parse(text)));
	}

	/// <summary>How an axis is read belongs to the place and not to the input.</summary>
	[Fact]
	public void WhatIsSetAtThePlace_Stays()
	{
		const string value = """{ "kind": "extension", "type": "test.fuel", "package": "Some.Game", "settings": {}, "invert": true, "deadzone": 0.1 }""";
		var document = ProfileJson.Parse(Profile(layerControls: Hold($$"""{ "kind": "compare", "value": {{value}}, "sign": "less", "number": 0.5 }""")));
		var compare = Assert.IsType<CompareSourceDto>(document.LayerControls!.Value[0].Source);
		Assert.Equal((true, 0.1), (((ComputedAxisSourceDto)compare.Value).Invert, ((ComputedAxisSourceDto)compare.Value).Deadzone));
		Assert.Equal(Plain(value), JsonNode.Parse(ProfileJson.Write(document))!["layerControls"]![0]!["source"]!["value"]!.ToJsonString());
	}

	[Fact]
	public void WhatNothingReads_IsForgotten()
	{
		var with = ProfileJson.Parse(Profile(layerControls: Hold(Gear)));
		Assert.Same(with, DirectSources.Tidy(with));
		var without = with with { LayerControls = null };
		Assert.DoesNotContain("extension", ProfileJson.Write(without), StringComparison.Ordinal);
		Assert.Contains("\"formatVersion\": 1,", ProfileJson.Write(without), StringComparison.Ordinal);
		Assert.Null(DirectSources.Tidy(without).Computed);
	}

	[Theory]
	[InlineData("""{ "kind": "extension", "settings": {} }""")]
	[InlineData("""{ "kind": "extension", "type": "test.shipState" }""")]
	[InlineData("""{ "kind": "extension", "type": "test.shipState", "package": 3, "settings": {} }""")]
	[InlineData("""{ "kind": "extension", "type": "axisZone", "settings": {} }""")]
	public void WhatIsNotComplete_IsRefused(string source) =>
		Assert.Equal("format.json", Assert.Throws<ProfileException>(() => ProfileJson.Parse(Profile(layerControls: Hold(source)))).Problems[0].Code);

	/// <summary>Another one is another input, and not the same with a setting that has changed.</summary>
	[Fact]
	public void ALaterVersion_ShowsIt_AsOneChange()
	{
		var before = ProfileJson.Parse(Profile(layerControls: Hold(Gear)));
		var after = ProfileJson.Parse(Profile(layerControls: Hold(Gear.Replace("gear", "landed").Replace(", \"when\": 2", ""))));
		var change = Assert.Single(ProfileDiff.Compare(before, after));
		Assert.Equal(["layerControls", "lc-landing", "source"], change.Path);
		Assert.Equal(ProfileJson.Write(after), ProfileJson.Write(ProfileDiff.Apply(before, [change])));
	}

	[Fact]
	public void AState_CanBeReadDirectlyInstead_UnlessARouteNeedsIt()
	{
		const string gear = """ "gear": { "name": "Gear down", "type": "test.shipState", "settings": { "device": "stick", "field": "gear", "when": 2 } } """;
		var with = ProfileJson.Parse(Profile($"{gear}, \"s\": {State(All(Button1, Read("gear")))}", Hold(Read("gear"))));
		Assert.Equal(ProfileJson.Write(ProfileJson.Parse(Profile($"\"s\": {State(All(Button1, Gear))}", Hold(Gear)))), ProfileJson.Write(DirectSources.Instead(with, "GEAR")!));

		Assert.Null(DirectSources.Instead(ProfileJson.Parse(Profile(gear, Hold(Read("gear")), Route(Read("gear")))), "gear"));
		// The library has its own states.
		Assert.Null(DirectSources.Instead(with, "s"));
	}

	/// <summary>In a script it stands at its place too, or is a variable if several places use it. The import reads it directly again.</summary>
	[Fact]
	public void AScript_HasIt_AndTheImportReadsItDirectly()
	{
		const string landed = """{ "kind": "extension", "type": "test.shipState", "settings": { "device": "stick", "field": "landed", "when": 1 } }""";
		var profile = LoadedProfile.FromDocument(ProfileJson.Parse(Profile(layerControls: $"{Hold(All(Button1, Gear))}, {Hold(All(Gear, landed), "other")}")));
		var script = ProfileScript.Export(profile, CustomTypes.All, "1.2.3");
		Assert.Contains("test.shipState", Assert.Single(script.Notes), StringComparison.Ordinal);
		Assert.Equal(1, Count("\"gear\""));
		Assert.Equal(1, Count("\"landed\""));

		var run = ProfileCompiler.Compile(profile, profile.Devices.Keys.ToDictionary(static alias => alias, static _ => 0), CustomTypes.All);
		var again = ProfileExporter.Export(new() { Name = "again", Routes = run.Routes, Layers = run.Layers, CustomTypes = CustomTypes.All }).Document;
		Assert.Equal(2, again.Computed!.Count);
		Assert.All(again.Computed.Keys, static id => Assert.True(DirectSources.IsDirect(id)));

		int Count(string text) => script.Text.Split(text).Length - 1;
	}

	[Fact]
	public void ARuleOfAnOutput_CanReadItToo()
	{
		const string outputs = """ "valueOutputs": [ { "id": "light", "type": "test.nowhere", "values": {}, "rules": [ { "id": "r", "when": { "kind": "input", "source": GEAR }, "value": 1 } ] } ], "curves": {""";
		var document = ProfileJson.Parse(Profile().Replace("\"curves\": {", outputs.Replace("GEAR", Gear, StringComparison.Ordinal), StringComparison.Ordinal));
		Assert.Single(document.Computed!.Keys, static id => DirectSources.IsDirect(id));
		Assert.Same(document, DirectSources.Tidy(document));
		var rule = JsonNode.Parse(ProfileJson.Write(document))!["valueOutputs"]![0]!["rules"]![0]!;
		Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Gear), rule["when"]!["source"]));
	}

	[Fact]
	public void AnEntry_IsFound_OnlyWithItsOwnSettings()
	{
		var schema = CustomTypes.All.Find("test.shipState")!.Schema with { Entries = [new() { Name = "Gear down", Values = new() { ["field"] = "gear", ["when"] = 2 } }] };
		Assert.Equal("Gear down", DirectSources.EntryOf(schema, new() { ["device"] = "stick", ["field"] = "gear", ["when"] = 2 })?.Name);
		Assert.Null(DirectSources.EntryOf(schema, new() { ["field"] = "gear", ["when"] = 2 }));
		Assert.Null(DirectSources.EntryOf(schema, new() { ["device"] = "stick", ["field"] = "gear", ["when"] = 3 }));
	}
}
