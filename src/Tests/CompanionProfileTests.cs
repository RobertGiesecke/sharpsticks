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
		var setting = Assert.Single(CompanionEdits.Changes(first, second, CustomTypes.All));
		Assert.StartsWith(Switch + ", ", setting.Name, StringComparison.Ordinal);
		Assert.Contains("name.txt", setting.Before, StringComparison.Ordinal);
		Assert.Contains("other.txt", setting.After, StringComparison.Ordinal);
		Assert.Single(CompanionEdits.Changes(first, second, CustomKinds.Empty));
	}
}
