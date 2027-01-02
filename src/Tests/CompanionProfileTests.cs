using Globals.Extensions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What runs with a profile, as part of it: stored, compiled, as a script and back. That it runs is in <see cref="RunningCompanionsTests"/>.</summary>
public sealed class CompanionProfileTests
{
	private const string Writer = """{ "type": "globals.nowRunning", "settings": { "filePath": "name.txt" } }""";

	private static ProfileDocument Document(string companions) => ProfileJson.Parse(Json(ButtonRoute)) with
	{
		FormatVersion = ProfileDocument.CurrentFormatVersion,
		Companions = ProfileJson.Parse($$"""{ "formatVersion": {{ProfileDocument.CurrentFormatVersion}}, "id": "x", "companions": [{{companions}}] }""").Companions,
	};

	private static CompiledProfile Compile(string companions) =>
		ProfileCompiler.Compile(LoadedProfile.FromDocument(Document(companions)), new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All);

	[Fact]
	public void AProfile_HasItWithItsSettings()
	{
		var wanted = Assert.Single(Compile(Writer).Companions);
		Assert.Equal("name.txt", Assert.IsType<NowRunning>(wanted.Companion).FilePath);
		Assert.Equal("globals.nowRunning", wanted.Key);
		// Only other settings start it anew.
		Assert.Equal(wanted.State, Compile(Writer).Companions[0].State);
		Assert.NotEqual(wanted.State, Compile(Writer.Replace("name", "other")).Companions[0].State);
		Assert.Empty(Compile("").Companions);
	}

	private const string SwitchedOff = """{ "type": "gone.thing", "package": "Gone.Extension", "off": true, "settings": { "any": 3 } }""";
	private const string Missing = """{ "type": "gone.thing", "package": "Gone.Extension", "settings": { "any": 3 } }""";

	[Fact]
	public void WhatIsSwitchedOff_OnlyKeepsItsSettings()
	{
		var document = Document(SwitchedOff);
		Assert.DoesNotContain(ProfileValidator.Validate(LoadedProfile.FromDocument(document), CustomTypes.All), static problem => problem.Path.StartsWith("companions", StringComparison.Ordinal));
		Assert.Empty(Compile(SwitchedOff).Companions);
		Assert.False(CustomCodeNeed.UsesCustomTypes(LoadedProfile.FromDocument(document)));
		Assert.DoesNotContain("Companions", ProfileScript.Export(LoadedProfile.FromDocument(document), CustomTypes.All, "1.2.3").Text, StringComparison.Ordinal);

		var again = Assert.Single(ProfileJson.Parse(ProfileJson.Write(document)).Companions!.Value);
		Assert.Equal((true, 3), (again.Off, again.Settings["any"]!.GetValue<int>()));
	}

	[Fact]
	public void AProfile_RunsWithoutOneWhoseExtensionIsMissing()
	{
		var problem = Assert.Single(ProfileValidator.Validate(LoadedProfile.FromDocument(Document(Missing)), CustomTypes.All), static problem => problem.Path.StartsWith("companions", StringComparison.Ordinal));
		Assert.Equal((ProblemSeverity.Warning, "Needs the extension Gone.Extension, which isn't on this PC. Its settings are kept."), (problem.Severity, problem.Message));
		Assert.Equal("globals.nowRunning", Assert.Single(Compile($"{Missing}, {Writer}").Companions).Key);
	}

	[Theory]
	[InlineData("", "Gone.Extension", true)]
	[InlineData("", "Other.Extension", false)]
	// Something else needs it too.
	[InlineData(""", "modifier": { "kind": "custom", "type": "smooth", "package": "gone.extension", "values": {} }""", "Gone.Extension", false)]
	[InlineData(""", "modifier": { "kind": "custom", "type": "smooth", "values": {} }""", "Gone.Extension", true)]
	public void APackage_CanBeLeftOut_IfOnlyACompanionNeedsIt(string more, string listed, bool expected)
	{
		var document = Document(Missing) with { Routes = ProfileJson.Parse(Json(AxisRoute(extra: more))).Routes, Packages = [new() { Id = listed, Version = "1.0.0" }, new() { Id = "More.Extension", Version = "1.0.0" }] };

		var rest = CustomCodeNeed.WithoutCompanions(LoadedProfile.FromDocument(document), static _ => true);

		Assert.Equal(expected, rest is not null);
		Assert.Null(CustomCodeNeed.WithoutCompanions(LoadedProfile.FromDocument(document), static _ => false));
		if (rest is not null)
		{
			Assert.Equal("More.Extension", Assert.Single(rest.Document.Packages!.Value).Id);
			Assert.Empty(rest.Document.Companions!.Value);
		}
	}

	[Fact]
	public void AProfile_BecomesAScript()
	{
		var script = ProfileScript.Export(LoadedProfile.FromDocument(Document(Writer)), CustomTypes.All, "1.2.3");

		var run = CompiledScript.Run(script.Text, "namespace Globals.Extensions; public sealed record NowRunning : IProfileCompanion { public required string FilePath { get; init; } public CompanionAnswer Start(CompanionRequest request) => CompanionAnswer.Ready(); }");

		var companion = Assert.Single(run.Companions);
		Assert.Equal("name.txt", companion.GetType().GetProperty("FilePath")!.GetValue(companion));
		Assert.DoesNotContain("Companions", ProfileScript.Export(LoadedProfile.FromDocument(Document("")), CustomTypes.All, "1.2.3").Text, StringComparison.Ordinal);
	}

	[Fact]
	public void AScript_BecomesAProfile()
	{
		var exported = ProfileExporter.Export(new() { Name = "Test", CustomTypes = CustomTypes.All, Companions = [new NowRunning { FilePath = "name.txt" }, new NowRunning { FilePath = "second.txt" }, new OnlyHere()] });

		var companion = Assert.Single(exported.Document.Companions!.Value);
		Assert.Equal(("globals.nowRunning", "name.txt"), (companion.Type, companion.Settings["filePath"]!.GetValue<string>()));
		Assert.Equal(["companion.twice", "companion.not-exported", "type.custom"], exported.Document.Origin!.Notes!.Value.Select(static note => note.Code));
	}

	/// <summary>It has no name that a profile could call it by.</summary>
	private sealed class OnlyHere : IProfileCompanion
	{
		public CompanionAnswer Start(CompanionRequest request) => CompanionAnswer.Ready();
	}

	[Fact]
	public void EachSwitchAndSetting_IsALineOfTheChanges()
	{
		var (none, first, second) = (Document(""), Document(Writer), Document(Writer.Replace("name", "other")));
		const string Switch = "Write the name of this profile into a file while it runs";

		Assert.Equal([new(Switch, "off", "on")], CompanionEdits.Changes(none, first, CustomTypes.All));
		Assert.Equal([new(Switch, "on", "off")], CompanionEdits.Changes(first, none, CustomTypes.All));
		var off = Document(Writer.Replace("\"settings\"", "\"off\": true, \"settings\""));
		Assert.Equal([new(Switch, "on", "off, its settings are kept")], CompanionEdits.Changes(first, off, CustomTypes.All));
		var setting = Assert.Single(CompanionEdits.Changes(first, second, CustomTypes.All));
		Assert.StartsWith(Switch + ", ", setting.Name, StringComparison.Ordinal);
		Assert.Contains("name.txt", setting.Before, StringComparison.Ordinal);
		Assert.Contains("other.txt", setting.After, StringComparison.Ordinal);
		Assert.Single(CompanionEdits.Changes(first, second, CustomKinds.Empty));
	}
}
