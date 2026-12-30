using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>Settings whose names in the file say nothing to anybody, in the words of the fields where they are chosen.</summary>
public sealed class ChangedNamesTests
{
	private const string Curves = "\"curves\": { \"soft\": { \"kind\": \"curve\", \"name\": \"Soft center\", \"exponent\": 3 }, \"stick\": { \"kind\": \"curve\", \"name\": \"Stick\", \"exponent\": 1.8 }, \"precision\": { \"kind\": \"curve\", \"name\": \"Precision\" } }";

	/// <summary>The brake lever rests at its low end, so there is something to choose.</summary>
	private const string Devices = "\"devices\": { \"left\": { \"name\": \"Left stick\", \"axes\": { \"slider1\": { \"name\": \"BrakeLever\", \"neutral\": { \"kind\": \"min\" } } } }, \"right\": { \"name\": \"Right stick\" }, \"pedals\": { \"name\": \"Pedals\" } }";

	private static ProfileDocument With(string route, string parts = $"{Curves}, {Devices}") => EditorProfiles.Change("Names", parts, route);

	private static string[] Lines(ProfileDocument before, ProfileDocument after) =>
	[
		..VersionChanges.Compare(new("names", 1, after), before, after).SelectMany(static item => item.Settings)
			.Select(static setting => $"{setting.Name}: {(setting.Before is null ? null : $"{setting.Before} → ")}{setting.After}"),
	];

	private static ProfileDocument Curve(string modifier) => With(EditorProfiles.AxisRoute("extra", "right", "x", "x", more: $", \"modifier\": {modifier}"));

	private static string Blend(string normal = """{ "kind": "curve" }""", string precision = """{ "kind": "curve" }""", string lever = "", string more = "") =>
		$$"""{ "kind": "blended", "normal": {{normal}}, "precision": {{precision}}, "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1"{{lever}} } } ]{{more}} }""";

	private const string Two = """{ "kind": "curve", "exponent": 2 }""";
	private const string Soft = """{ "kind": "ref", "curve": "soft" }""";
	private const string Stick = """{ "kind": "ref", "curve": "stick" }""";

	private static string Pressed(string pressed) => $$"""{ "kind": "whenPressed", "buttons": [ { "kind": "button", "device": "right", "button": 1 } ], "pressed": {{pressed}} }""";

	[Fact]
	public void AModifier_IsCalledByItsNameOrItsNumbers()
	{
		Assert.Equal(["Precision: exponent 2 → Soft center"], Lines(Curve(Blend(precision: Two)), Curve(Blend(precision: Soft))));
		Assert.Equal(["Normal: Soft center → exponent 2"], Lines(Curve(Blend(Soft)), Curve(Blend(Two))));
		Assert.Equal(["Modifier: exponent 2 → Soft center"], Lines(Curve(Two), Curve(Soft)));
		Assert.Equal(["Pressed: exponent 2 → Soft center"], Lines(Curve(Pressed(Two)), Curve(Pressed(Soft))));
		// Another shared one, with the side of the blend that it is for.
		Assert.Equal(["Precision: Stick → Soft center"], Lines(Curve(Blend(precision: Stick)), Curve(Blend(precision: Soft))));
	}

	[Fact]
	public void AListThatLeadsToItself_HasWordsToo()
	{
		const string loop = "\"curves\": { \"a\": { \"kind\": \"chain\", \"steps\": [ { \"kind\": \"ref\", \"curve\": \"a\" }, { \"kind\": \"curve\", \"exponent\": 2 } ] } }";
		static ProfileDocument Using(string modifier) => With(EditorProfiles.AxisRoute("extra", "right", "x", "x", more: $", \"modifier\": {modifier}"), $"{loop}, {Devices}");
		Assert.Equal(["Modifier: exponent 2 → Shared curve, then exponent 2"], Lines(Using(Two), Using("""{ "kind": "ref", "curve": "a" }""")));
	}

	[Fact]
	public void ANameThatNobodyHasGiven_IsNeitherShownNorCounted()
	{
		static ProfileDocument Named(string more, string name = "Soft") => With("", $$""" "curves": { "stick": { "kind": "curve", "name": "{{name}}"{{more}} }, "precision": { "kind": "curve" } } """);
		var (made, given) = (Named(", \"autoName\": true"), Named(""));

		Assert.Empty(VersionChanges.Compare(new("names", 1, given), made, given));
		Assert.Empty(VersionChanges.Keys(made, given));
		Assert.Null(VersionText.About(made, given));
		Assert.Equal(["Name: Soft → Hard"], Lines(made, Named("", "Hard")));

		// Inside of a list of modifiers, which is one value.
		static ProfileDocument Chain(string more) => Curve($$"""{ "kind": "chain", "steps": [ {{Two}}, { "kind": "curve", "name": "Own"{{more}} } ] }""");
		Assert.Empty(Lines(Chain(", \"autoName\": true"), Chain("")));
		Assert.Equal(["Step 2: exponent: default → 3"], Lines(Chain(", \"autoName\": true"), Chain(", \"exponent\": 3")));
	}

	[Fact]
	public void AnotherBranch_WithNothingButSuchAName_HasNothingToTakeOver()
	{
		static ProfileDocument Named(string more) => With("", $$""" "curves": { "stick": { "kind": "curve", "name": "Soft"{{more}} }, "precision": { "kind": "curve" } } """);
		var (start, theirs) = (Named(", \"autoName\": true"), Named(""));

		Assert.True(BranchMerge.IsDone(start, new(start, theirs, 1)));
		Assert.Empty(BranchMerge.Compare(new("names", 1, start), new(start, theirs, 1)));

		// With something else, it comes along.
		var state = new BranchState(start, Named(", \"exponent\": 3"), 1);
		var item = Assert.Single(BranchMerge.Compare(new("names", 1, start), state));
		Assert.Equal("Exponent", Assert.Single(item.Item.Settings).Name);
		Assert.Null(ProfileDiff.Apply(start, BranchMerge.Take(start, state, item)).Curves!["stick"].AutoName);
	}

	private static ProfileDocument Reads(string source, string more = "") =>
		With($$"""{ "kind": "axis", "id": "extra", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "slider1"{{source}} }, "target": { "output": "vjoy", "axis": "x" }{{more}} }""");

	[Fact]
	public void WhatIsReadOfAnAxis_HasTheWordsOfItsSelect()
	{
		const string relative = ", \"base\": \"axis\"", raw = ", \"base\": \"raw\"";
		Assert.Equal(["Reads: relative to the axis → ignoring the axis’ setting"], Lines(Reads(relative), Reads(raw)));
		// Without a choice and without settings, it is read relative to the axis.
		Assert.Equal(["Reads: relative to the axis → ignoring the axis’ setting"], Lines(Reads(""), Reads(raw)));
		Assert.Empty(Lines(Reads(""), Reads(relative)));
		Assert.Null(VersionText.About(Reads(""), Reads(relative)));

		// The lever of a blend, which is in a list of its own.
		Assert.Equal(["Reads, BrakeLever: relative to the axis → ignoring the axis’ setting"], Lines(Curve(Blend(lever: relative)), Curve(Blend(lever: raw))));
		Assert.Empty(Lines(Curve(Blend()), Curve(Blend(lever: relative))));

		// An axis that rests in its middle has nothing to choose.
		static ProfileDocument Centered(string source) => With($$"""{ "kind": "axis", "id": "extra", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "x"{{source}} }, "target": { "output": "vjoy", "axis": "x" } }""");
		Assert.Empty(Lines(Centered(relative), Centered(raw)));
	}

	[Fact]
	public void TheParentOfAMode_IsCalledByItsName()
	{
		static ProfileDocument Mode(string more) => EditorProfiles.Change("Names", $$""" "layers": [{ "id": "main" }, { "id": "gimbals", "name": "Gimbals" }, { "id": "gimbals-fine", "name": "Fine"{{more}} }, { "id": "landing", "name": "Landing" }] """);

		Assert.Equal(["Parent: Main → Gimbals"], Lines(Mode(""), Mode(", \"base\": \"gimbals\"")));
	}
}
