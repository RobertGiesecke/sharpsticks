using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>What the page says of a mode or a macro whose steps are others than before: only what is different.</summary>
public sealed class ChangedStepsTests
{
	/// <param name="keys">A letter for each step that presses this key. In lower case, one that releases it.</param>
	private static string Steps(string keys) =>
		$"[{string.Join(", ", keys.Select(static key => $$"""{ "kind": "{{(char.IsUpper(key) ? "pressKey" : "releaseKey")}}", "key": "{{char.ToUpperInvariant(key)}}" }"""))}]";

	private static ProfileDocument Mode(string keys) =>
		EditorProfiles.Change("Steps", $$""" "layers": [{ "id": "main" }, { "id": "gimbals", "name": "Gimbals", "onDeactivated": {{Steps(keys)}} }, { "id": "gimbals-fine", "name": "Fine" }, { "id": "landing", "name": "Landing" }] """);

	private static ProfileDocument Macro(string keys) =>
		EditorProfiles.Change("Steps", more: $$"""{ "kind": "macro", "id": "keys", "layer": "main", "source": { "kind": "button", "device": "right", "button": 9 }, "onRelease": {{Steps(keys)}} }""");

	private static ChangedSetting Changed(ProfileDocument before, ProfileDocument after) =>
		Assert.Single(Assert.Single(VersionChanges.Compare(new("steps", 1, after), before, after)).Settings);

	[Theory]
	[InlineData("Aa", "AaBb", null, "+ press B key, release B key", true, false)]
	[InlineData("Aa", "BbAa", null, "+ press B key, release B key", false, true)]
	[InlineData("AaCc", "AaBbCc", null, "+ press B key, release B key", true, true)]
	[InlineData("AaBb", "Aa", "press B key, release B key", "", true, false)]
	[InlineData("AaBbCc", "AaDdCc", "press B key, release B key", "press D key, release D key", true, true)]
	[InlineData("Aa", "Bb", "press A key, release A key", "press B key, release B key", false, false)]
	// A step that is there twice counts for one end only.
	[InlineData("Aa", "AaAa", null, "+ press A key, release A key", true, false)]
	public void WhatIsTheSameAtTheStartAndAtTheEnd_IsLeftOut(string before, string after, string? was, string now, bool start, bool end)
	{
		var mode = Changed(Mode(before), Mode(after));
		Assert.Equal(new("On leaving", was, now) { Same = (start, end) }, mode);
		Assert.Equal(mode with { Name = "On release" }, Changed(Macro(before), Macro(after)));
	}

	[Fact]
	public void TheFirstSteps_ComeInPlaceOfNothing()
	{
		var before = Mode("Aa");
		before = before with { Layers = [..before.Layers!.Value.Select(static layer => layer with { OnDeactivated = null })] };

		Assert.Equal(new("On leaving", "nothing", "press A key, release A key"), Changed(before, Mode("Aa")));
		Assert.Equal(new("On leaving", "press A key, release A key", "nothing"), Changed(Mode("Aa"), before));
	}
}
