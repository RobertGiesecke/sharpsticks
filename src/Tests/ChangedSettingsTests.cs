using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>What a changed setting is called where its name alone doesn't say it, and what it is while the profile says nothing.</summary>
public sealed class ChangedSettingsTests
{
	private static string[] Lines(ProfileDocument before, ProfileDocument after) =>
	[
		..Assert.Single(VersionChanges.Compare(new("settings", 1, after), before, after)).Settings.Select(static setting => $"{setting.Name}: {(setting.Before is null ? null : $"{setting.Before} → ")}{setting.After}"),
	];

	private static ProfileDocument Route(string route) => EditorProfiles.Change("Settings", more: route);
	private static ProfileDocument Curve(string curve) => EditorProfiles.Change("Settings", $$""" "curves": { "stick": {{curve}}, "precision": { "kind": "curve", "name": "Precision" } } """);

	[Fact]
	public void WhatTheProfileDoesNotSay_IsWhatItDoes()
	{
		static ProfileDocument Axis(string source, string more) =>
			Route($$"""{ "kind": "axis", "id": "extra", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "y"{{source}} }, "target": { "output": "vjoy", "axis": "x" }{{more}} }""");
		Assert.Equal(["Scale: 0.5 → 1", "Deadzone: 0.2 → 0", "Invert: on → off", "Range: 0 to 1 → −1 to 1"],
			Lines(Axis(", \"deadzone\": 0.2, \"invert\": true, \"mode\": \"unsigned\"", ", \"scale\": 0.5"), Axis("", "")).OrderBy(static line => line[0] switch { 'S' => 0, 'D' => 1, 'I' => 2, _ => 3 }));
	}

	private const string Lever = """[{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1" } }]""";

	[Theory]
	[InlineData(", \"exponent\": 2", "Normal, exponent: 1 → 2")]
	[InlineData(", \"max\": 0.5", "Normal, max: 1 → 0.5")]
	public void ASettingOfOneSide_SaysWhichSide(string more, string expected)
	{
		static ProfileDocument Blend(string more) =>
			Curve($$"""{ "kind": "blended", "name": "Blend", "normal": { "kind": "curve"{{more}} }, "precision": { "kind": "curve", "max": 0.4 }, "factors": {{Lever}} }""");
		Assert.Equal([expected], Lines(Blend(""), Blend(more)));
	}

	/// <summary>Two changes with the same words would become one line.</summary>
	[Fact]
	public void TheSameChangeOnBothSides_AreTwoLines()
	{
		static ProfileDocument Blend(double exponent) =>
			Curve($$"""{ "kind": "blended", "name": "Blend", "normal": { "kind": "curve", "exponent": {{exponent}} }, "precision": { "kind": "curve", "exponent": {{exponent}} }, "factors": {{Lever}} }""");
		Assert.Equal(["Normal, exponent: 2 → 3", "Precision, exponent: 2 → 3"], Lines(Blend(2), Blend(3)));

		static ProfileDocument Held(double max) =>
			Curve($$"""{ "kind": "whenPressed", "name": "Held", "buttons": [{ "kind": "key", "key": "F9" }], "pressed": { "kind": "curve", "max": {{max}} }, "notPressed": { "kind": "curve", "max": {{max}} } }""");
		Assert.Equal(["While held, max: 1 → 2", "While not held, max: 1 → 2"], Lines(Held(1), Held(2)).Order(StringComparer.Ordinal));
	}

	[Fact]
	public void AMergedAxis_SaysWhichInput()
	{
		static ProfileDocument Merged(string axis, int scale, int second) => Route(
			$$"""{ "kind": "mergedAxis", "id": "extra", "layer": "main", "first": { "source": { "kind": "axis", "device": "pedals", "axis": "slider1" }, "scale": {{scale}} }, "second": { "source": { "kind": "axis", "device": "pedals", "axis": "{{axis}}" }, "scale": {{second}} }, "target": { "output": "vjoy", "axis": "x" } }""");
		Assert.Equal(["First input, scale: 1 → 2", "Input 2: Right toe → Seesaw", "Second input, scale: 1 → −2"], Lines(Merged("slider2", 1, 1), Merged("z", 2, -2)));
	}

	/// <summary>One line for the output would read as if all of its axes had changed.</summary>
	[Fact]
	public void WhilePaused_IsALineForEachAxis()
	{
		static ProfileDocument Output(string more) => EditorProfiles.Change("Settings", $$""" "outputs": { "vjoy": { "deviceId": 1, "name": "vJoy 1"{{more}} } } """);
		var paused = Output(", \"whilePaused\": { \"x\": { \"output\": \"value\", \"value\": -0.5 }, \"z\": { \"output\": \"keep\" } }");
		Assert.Equal(["X, while paused: At rest → −0.5", "Z, while paused: At rest → Keep its value"], Lines(Output(""), paused));
		Assert.Equal(["X, while paused: −0.5 → At rest", "Z, while paused: Keep its value → At rest"], Lines(paused, Output("")));
	}

	/// <summary>A file by hand can say what applies anyway.</summary>
	[Theory]
	[InlineData(", \"scale\": 1", 0)]
	[InlineData(", \"scale\": 1.00001", 1)]
	[InlineData(", \"modifier\": { \"kind\": \"curve\" }", 0)]
	[InlineData(", \"modifier\": { \"kind\": \"curve\", \"exponent\": 2 }", 1)]
	public void AUsualValueThatIsWrittenOut_IsNoChange(string more, int expected)
	{
		var (before, after) = (Route(EditorProfiles.AxisRoute("extra", "left", "y", "x")), Route(EditorProfiles.AxisRoute("extra", "left", "y", "x", more: more)));
		foreach (var (one, other) in (ReadOnlySpan<(ProfileDocument, ProfileDocument)>)[(before, after), (after, before)])
		{
			Assert.Equal(expected, VersionChanges.Compare(new("settings", 1, other), one, other).Length);
			Assert.Equal(expected, VersionChanges.Keys(one, other).Count);
			// Nothing to take over from another branch either.
			Assert.Equal(expected == 0, BranchMerge.IsDone(one, new(one, other, 1)));
		}
	}

	[Fact]
	public void AUsualValueInAStep_IsNoChange()
	{
		static ProfileDocument Chain(string more) => Curve($$"""{ "kind": "chain", "name": "Both", "steps": [{ "kind": "curve", "exponent": 2{{more}} }, { "kind": "curve", "max": 0.5 }] }""");
		Assert.DoesNotContain(VersionChanges.Compare(new("settings", 1, Chain("")), Chain(""), Chain(", \"max\": 1")), static item => !item.Settings.IsEmpty);
	}

	[Fact]
	public void ASettingOfAnOwnStep_IsNamed()
	{
		static ProfileDocument Macro(string values, string more = "") => Route(
			$$"""{ "kind": "macro", "id": "extra", "layer": "main", "source": { "kind": "key", "key": "F9" }, "onPress": [{ "kind": "wait", "durationMs": 9 }, { "kind": "custom", "type": "mine.burst", "values": { {{values}} } }{{more}}] }""");
		var was = Macro("\"count\": 2, \"mouseDelta\": 1");
		Assert.Equal(["On press, step 2, count: 2 → 3"], Lines(was, Macro("\"count\": 3, \"mouseDelta\": 1")));
		Assert.Equal(["On press, step 2, mouse delta: 1 → not set"], Lines(was, Macro("\"count\": 2")));
		// Another step says more than a setting.
		Assert.Contains("wait 5 ms", Assert.Single(Lines(was, Macro("\"count\": 3", ", { \"kind\": \"wait\", \"durationMs\": 5 }"))), StringComparison.Ordinal);
	}

	[Fact]
	public void AZone_HasANumberIfThereAreSeveral()
	{
		static ProfileDocument Zones(params string[] zones) =>
			Route($$"""{ "kind": "zones", "id": "extra", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "slider1" }, "zones": [{{string.Join(", ", zones)}}] }""");
		static string Zone(string id, string max, int button, string more = "") => $$"""{ "id": "{{id}}", "min": 0.5, "max": {{max}}, "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} }{{more}} }""";
		var (one, two) = (Zone("one", "0.8", 1), Zone("two", "1", 2));

		Assert.Equal(["To: 0.8 → 0.9"], Lines(Zones(one), Zones(Zone("one", "0.9", 1))));
		Assert.Equal(["Zone 2, button is: held inside → tapped on entry"], Lines(Zones(one, two), Zones(one, Zone("two", "1", 2, ", \"mode\": \"pulse\""))));
		Assert.Equal(["Zone 1, includes upper edge: on → off"], Lines(Zones(one, two), Zones(Zone("one", "0.8", 1, ", \"includeMax\": false"), two)));
		Assert.Equal(["Zone 2: none → 0.5 to 1, Fire 2"], Lines(Zones(one), Zones(one, two)));
	}

	[Fact]
	public void AState_HasTheWordsOfItsFields()
	{
		static ProfileDocument State(string settings) => EditorProfiles.Change("Settings", $$""" "computed": { "game": { "type": "program", "name": "Game", "settings": { {{settings}} } } } """);
		Assert.Equal(["Program: one.exe → two.exe", "True: while it runs → while it is in front"],
			Lines(State("\"program\": \"one.exe\", \"when\": \"running\""), State("\"program\": \"two.exe\", \"when\": \"focused\"")));
	}

	/// <summary>The device of the profile has the id "left", and the mouse has a button that is called so.</summary>
	[Theory]
	[InlineData("", ", \"mouse\": \"left\"", "Mouse: none → Left")]
	[InlineData(", \"counts\": 700", "", "Counts, counts: 700 → 500")]
	[InlineData(", \"flag\": false", "", "Flag: off → on")]
	[InlineData("", ", \"inputName\": \"left\"", "Input name: none → Left stick")]
	public void ASettingOfAnOwnType_IsSaidByWhatItsCodeKnows(string before, string after, string expected)
	{
		static ProfileDocument Own(string values) => Curve($$"""{ "kind": "custom", "name": "Own", "type": "test.everything", "values": { "exponent": 1{{values}} } }""");
		var (was, now) = (Own(before), Own(after));
		var change = Assert.Single(ShownChanges.Compare(was, now));
		Assert.Equal(expected, $"{ChangeText.Of(now, was, change, CustomTypes.All).Setting}: {ChangeText.Value(was, change.Path, change.Before, kinds: CustomTypes.All)} → {ChangeText.Value(change, now, CustomTypes.All)}");
	}

	[Fact]
	public void WhatAProfileKnowsOfItsDevicesAndOutputs_IsSaidAsInTheDevicesTab()
	{
		static ProfileDocument Output(string more) => EditorProfiles.Change("Settings", $$""" "outputs": { "vjoy": { "deviceId": 1, "name": "vJoy 1"{{more}} } } """);
		Assert.Equal(["Names of axes: none → Roll, Pitch"], Lines(Output(""), Output(", \"axisNames\": { \"x\": \"Roll\", \"y\": \"Pitch\" }")));
		Assert.Equal(["X, while paused: At rest → 0.25"], Lines(Output(", \"whilePaused\": { \"y\": { \"output\": \"keep\" } }"), Output(", \"whilePaused\": { \"y\": { \"output\": \"keep\" }, \"x\": { \"output\": \"value\", \"value\": 0.25 } }")));
	}
}
