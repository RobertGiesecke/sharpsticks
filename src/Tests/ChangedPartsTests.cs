using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>Parts of a profile that aren't a list of things with ids, and names that only look like one.</summary>
public sealed class ChangedPartsTests
{
	private static ProfileDocument With(string parts, string route = "") => EditorProfiles.Change("Parts", parts, route);

	private static ChangedItem Changed(ProfileDocument before, ProfileDocument after) => Assert.Single(VersionChanges.Compare(new("parts", 1, after), before, after));

	private static string[] Lines(ChangedItem item) =>
	[
		..item.Settings.Select(static setting => setting.IsAdded is { } isAdded
			? $"{(isAdded ? "+" : "-")} {setting.Name}"
			: $"{setting.Name}: {(setting.Before is null ? null : $"{setting.Before} → ")}{setting.After}"),
	];

	// ---- Names -----------------------------------------------------------------------------------

	private static ProfileDocument Button(string target) =>
		With("", $$"""{ "kind": "button", "id": "extra", "layer": "main", "source": { "kind": "button", "device": "right", "button": 9 }, "target": {{target}} }""");

	/// <summary>The devices of the profile have the ids "left" and "right".</summary>
	[Theory]
	[InlineData("""{ "kind": "mouseButton", "button": "left" }""", """{ "kind": "mouseButton", "button": "right" }""", "Left mouse button", "Right mouse button")]
	[InlineData("""{ "kind": "scroll", "direction": "left" }""", """{ "kind": "scroll", "direction": "right" }""", "Scroll Left", "Scroll Right")]
	public void AMouseButtonOrDirection_IsNoDeviceWithThatId(string before, string after, string was, string now)
	{
		var setting = Assert.Single(Changed(Button(before), Button(after)).Settings);
		Assert.Equal((was, now), (setting.Before, setting.After));
	}

	[Fact]
	public void ADeviceAndAnOutput_KeepTheirNames()
	{
		static ProfileDocument Fire(string device) =>
			With("", $$"""{ "kind": "button", "id": "extra", "layer": "main", "source": { "kind": "button", "device": "{{device}}", "button": 9 }, "target": { "kind": "key", "key": "F9" } }""");
		Assert.Equal(["Input: Left stick · Button 9 → Right stick · Button 9"], Lines(Changed(Fire("left"), Fire("right"))));
	}

	// ---- How it starts ---------------------------------------------------------------------------

	private const string Programs = "\"programs\": [\"game.exe\"]";

	[Theory]
	[InlineData("", Programs, "Program: none → game.exe")]
	[InlineData(Programs, "", "Program: game.exe → none")]
	[InlineData(Programs, "\"programs\": [\"game.exe\", \"launcher.exe\"]", "Program: game.exe → game.exe, launcher.exe")]
	[InlineData(Programs, $"{Programs}, \"whenUnfocused\": \"keepRunning\"", "Out of focus: Pause until it is back → Keep running")]
	[InlineData(Programs, $"{Programs}, \"runWhileEditorFocused\": false", "Keep running while this editor is in focus: on → off")]
	public void HowAProfileStarts_IsOneThingWithSettings(string before, string after, string expected)
	{
		static ProfileDocument Starts(string activation) => With($$""" "activation": { {{activation}} } """);
		var item = Changed(Starts(before), Starts(after));
		Assert.Equal(("Profile", "When it starts", ItemChange.Edited), (item.Kind, item.Name, item.Change));
		Assert.Equal([expected], Lines(item));
		Assert.Equal("when it starts", VersionText.About(Starts(before), Starts(after)));
	}

	[Fact]
	public void SeveralSettingsOfTheStart_AreOneItemThatCanBeTakenBack()
	{
		var before = With($$""" "activation": { {{Programs}} } """);
		var after = With(""" "activation": { "programs": ["other.exe"], "whenUnfocused": "keepRunning" } """);
		var item = Changed(before, after);
		Assert.Equal(["Program: game.exe → other.exe", "Out of focus: Pause until it is back → Keep running"], Lines(item));
		Assert.True(VersionChanges.IsSame(before, ProfileDiff.Apply(after, VersionChanges.TakeBack(after, before, item))));

		// As much as one curve, and not more.
		var curve = after with { Curves = after.Curves!.Remove("precision") };
		Assert.Equal("1 curve and more", VersionText.About(before with { Routes = null }, curve with { Routes = null }));
	}

	/// <summary>Only the extension knows whether what it works out is on or off.</summary>
	[Fact]
	public void AState_IsCalledOne_AlsoIfAnExtensionBringsIt()
	{
		var before = With(""" "name": "A" """);
		var built = With(""" "name": "A", "computed": { "s": { "type": "program", "settings": { "process": "game.exe" } } } """);
		var ofExtension = With(""" "name": "A", "computed": { "s": { "type": "demo.state", "package": "Demo.Game", "settings": {} } } """);
		Assert.Equal("1 state", VersionText.About(before, built));
		Assert.Equal("1 computed input", VersionText.About(before, ofExtension));
		Assert.Equal("1 state", VersionText.About(before, ofExtension, static source => source.Type == "demo.state"));
	}

	// ---- Read back -------------------------------------------------------------------------------

	[Fact]
	public void WhatIsReadBackOnPurpose_IsCalledLikeItsControls()
	{
		static ProfileDocument Marks(string marks) => With($$""" "readBack": [{{marks}}] """);
		const string key = """{ "kind": "key", "key": "F9" }""";
		var (before, after) = (Marks(key), Marks("""{ "kind": "outputButton", "output": "vjoy", "button": 5 }, { "kind": "mouseAxis", "axis": "x" }"""));

		var item = Changed(before, after);
		Assert.Equal(("Inputs", ReadBackMarks.Title, ItemChange.Edited), (item.Kind, item.Name, item.Change));
		Assert.Equal(["- F9 key", "+ vJoy 1 · Button 5", "+ Mouse X"], Lines(item));
		Assert.Equal("read back on purpose", VersionText.About(before, after));

		// The first mark, and in the list of what another window did.
		Assert.Equal(["+ F9 key"], Lines(Changed(With(""), before)));
		var change = Assert.Single(ProfileDiff.Compare(With(""), before));
		Assert.Equal(("F9 key", "none"), (ChangeText.Value(change, before), ChangeText.Here(new() { Theirs = change }, With(""))));
	}

	// ---- What nobody needs to see ----------------------------------------------------------------

	[Fact]
	public void WhereAProfileCameFrom_IsNeitherShownNorCounted()
	{
		static ProfileDocument From(string script) => With($$""" "origin": { "script": "{{script}}", "exportedAt": "2026-01-02T03:04:05+00:00" } """);
		foreach (var before in (ProfileDocument[])[With(""), From("one.cs")])
		{
			Assert.Empty(VersionChanges.Compare(new("parts", 1, before), before, From("other.cs")));
			Assert.Empty(VersionChanges.Keys(before, From("other.cs")));
			Assert.Null(VersionText.About(before, From("other.cs")));
		}
	}

	[Fact]
	public void WhenADeviceWasSeenLast_IsNeitherShownNorCounted()
	{
		static ProfileDocument Seen(int day, string name = "Made up") => With(
			$$""" "devices": { "left": { "name": "Left stick", "identities": { "windows": { "productName": "{{name}}", "lastSeen": "2026-01-0{{day}}T03:04:05+00:00" } } }, "right": { "name": "Right stick" }, "pedals": { "name": "Pedals" } } """);
		Assert.Empty(VersionChanges.Compare(new("parts", 1, Seen(1)), Seen(1), Seen(2)));
		Assert.Null(VersionText.About(Seen(1), Seen(2)));
		Assert.Equal(["Device on Windows: Made up → Another"], Lines(Changed(Seen(1), Seen(2, "Another"))));
	}

	// ---- Steps -----------------------------------------------------------------------------------

	private static ProfileDocument Steps(string steps) => With(
		"\"outputs\": { \"vjoy\": { \"deviceId\": 1, \"name\": \"First\", \"buttonNames\": { \"7\": \"Gear\" } }, \"second\": { \"deviceId\": 2, \"name\": \"Second\", \"buttonNames\": { \"7\": \"Gear\" } } }",
		$$"""{ "kind": "macro", "id": "extra", "layer": "main", "source": { "kind": "button", "device": "right", "button": 9 }, "onPress": [{{steps}}] }""");

	private static string Press(string output, int button = 3) => $$"""{ "kind": "press", "output": "{{output}}", "button": {{button}} }""";
	private static string Tap(int ms) => $$"""{{Press("vjoy")}}, { "kind": "wait", "durationMs": {{ms}} }, { "kind": "release", "output": "vjoy", "button": 3 }""";
	private static string Scroll(string more = "") => $$"""{ "kind": "scroll", "direction": "up"{{more}} }""";

	public static TheoryData<string, string, string> StepsWithTheSameLine => new()
	{
		{ Press("vjoy"), Press("second"), "On press: press First · Button 3 → press Second · Button 3" },
		{ Scroll(), Scroll(", \"amount\": 3"), "On press: scroll Up, 1 notch → scroll Up, 3 notches" },
		{ Scroll(", \"amount\": 3"), Scroll(", \"amount\": 3, \"unit\": \"highResolution\""), "On press: scroll Up, 3 notches → scroll Up, 0.025 notches" },
		{ Tap(15), Tap(60), "On press: tap First · Button 3 for 15 ms → tap First · Button 3 for 60 ms" },
		// Two outputs can have the same name.
		{ Press("vjoy", 7), Press("second", 7), "On press: press First · Gear → press Second · Gear" },
		// What says enough stays short.
		{ Press("vjoy"), Press("second", 4), "On press: press Button 3 → press Button 4" },
		// The one before another change isn't lost.
		{ $"{Press("vjoy")}, {Scroll()}", $"{Press("second")}, {Press("vjoy", 5)}", "On press: press First · Button 3, scroll Up, 1 notch → press Second · Button 3, press First · Button 5" },
	};

	[Theory]
	[MemberData(nameof(StepsWithTheSameLine))]
	public void AStepWithTheSameLine_SaysWhatIsAnother(string before, string after, string expected) =>
		Assert.Equal([expected], Lines(Changed(Steps(before), Steps(after))));

	[Fact]
	public void AWaitForTheUsualTime_SaysHowLongThatWas()
	{
		static ProfileDocument Of(string steps, string own) => Steps(steps) is var document
			? document with { Defaults = EditorProfiles.Change("Parts", $$""" "defaults": [{ "type": "macroTimes", "values": { "heldMs": {{own}} } }] """).Defaults }
			: throw new InvalidOperationException();
		const string held = """{ "kind": "waitHeld" }""";
		var (before, after) = (Of(held, "40"), Of($"{held}, {held}", "40"));
		Assert.Equal(["On press: + wait the usual time (40 ms)"], Lines(Changed(before, after)));
		Assert.Equal([("+ wait the usual time", false), (" (40 ms)", true), ("", false)], MacroStepNames.Pieces("+ wait the usual time (40 ms)"));
		Assert.Equal([("wait the time of “Slow”", false), (" (90 ms)", true), ("", false)], MacroStepNames.Pieces("wait the time of “Slow” (90 ms)"));

		var macro = (MacroRouteDto)after.Routes!.Value.Single(static route => route.Id == "extra") with { Name = "Mine" };
		var work = new Workspace("parts", 1, after with { Routes = [macro] });
		var line = Assert.Single(Assert.Single(CardFacts.Of(work, new CardSubject.Control(new RouteText(work.Document).Line(macro).Output with { Control = macro }))).Lines);
		Assert.Equal("wait the usual time (40 ms), wait the usual time (40 ms)", line.Text);
		Assert.Equal([" (40 ms)", " (40 ms)"], line.Words.Where(static word => word.IsAside).Select(static word => word.Text));
	}

	[Fact]
	public void AStepThatWasAlsoChangedHere_SaysAllThreeOutputs()
	{
		static ProfileDocument Of(string output) => Steps(Press(output)) is var document
			? document with { Outputs = document.Outputs!.SetItem("third", new() { DeviceId = 3, Name = "Third" }) }
			: null!;
		var setting = Assert.Single(Assert.Single(VersionChanges.Compare(new("parts", 1, Of("vjoy")), Of("vjoy"), Of("second"), Of("third"))).Settings);
		Assert.Equal(("press Third · Button 3", "press First · Button 3", "press Second · Button 3"), (setting.Before, setting.Here, setting.After));
	}
}
