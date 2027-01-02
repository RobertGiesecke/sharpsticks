using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The mouse where a position is needed: before it is chosen, and in a profile that has it there all the same.</summary>
public sealed class WrongInputPageTests
{
	private const string Mouse = """ "source": { "kind": "mouseAxis", "axis": "x" } """;

	private static readonly ProfileDocument _Refused = Change("Refused", more:
		$$"""{ "kind": "fineAxis", "id": "fine", "layer": "main", {{Mouse}}, "coarse": { "output": "vjoy", "axis": "rx" }, "fine": { "output": "vjoy", "axis": "ry" }, "fineScale": 0.1 }""");

	[Fact]
	public async Task TheKindsThatCannotBe_SayWhyInTheList()
	{
		await using var page = await EditorPage.OpenAsync(Change("Mouse", more:
			$$"""{ "kind": "axis", "id": "mouse", "layer": "main", {{Mouse}}, "target": { "output": "vjoy", "axis": "rx" } }"""));
		await page.ClickAsync("main [data-route=mouse]");

		Assert.Equal([("Axis", false), ("Merged from two axes", false), ("Split into two halves (needs a position)", true), ("Fine axis (needs a position)", true), ("Absolute from relative (needs a position)", true)],
			page.All("#route-kind option").Select(static option => (option.Text, option.IsDisabled)));
		await page.ClickAsync("main [data-route=roll]");
		Assert.Equal(["Axis", "Merged from two axes", "Split into two halves", "Fine axis", "Absolute from relative"], page.All("#route-kind option").Select(static option => option.Text));
	}

	[Fact]
	public async Task ItsRow_SaysToFix_AndTheProblem_WhatToUse()
	{
		await using var page = await EditorPage.OpenAsync(_Refused);

		Assert.Equal("to fix", page.Text("main [data-route=fine] .rt-note"));
		await page.ClickAsync("#to-fix");
		Assert.Equal("This needs a position, and the mouse reports only movement. Use the axis of a device or a computed input.", page.Text(".problem-why"));
	}

	/// <summary>The code of an extension for all profiles is there too, but this profile has nothing of it.</summary>
	[Theory]
	[InlineData("", false)]
	[InlineData(""" "packages": [{ "id": "Mine.Extensions", "version": "1.0.0" }] """, true)]
	public async Task TheOutputOfExtensions_IsBelowTheProblems_OnlyIfTheProfileHasOne(string parts, bool isThere)
	{
		var profile = _Refused with { Packages = Change("Packages", parts).Packages };
		await using var page = await EditorPage.OpenAsync(new EditorHost(string.Empty, profile));
		await page.ClickAsync("#to-fix");
		await page.PassAsync(1000);

		Assert.Equal(isThere, page.Has("#custom-output"));
	}
}
