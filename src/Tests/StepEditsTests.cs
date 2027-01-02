using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Changes to the list of several modifiers one after the other.</summary>
public sealed class StepEditsTests
{
	private static readonly ProfileDocument _Profile = ProfileJson.Parse("""{ "formatVersion": 1, "id": "p", "name": "P", "curves": { "stick": { "kind": "curve", "name": "Stick", "exponent": 1.8 } } }""");

	private static ImmutableArray<ModifierDto> Steps(params double[] numbers) => [..numbers.Select(static number => new CurveDto { Exponent = number })];

	/// <summary>The exponents of the steps, the selected one in brackets, and then where each old step is.</summary>
	private static string Text(StepEdits.Edit? edit, int before) => edit is not { } made ? "nothing"
		: $"{string.Join(' ', made.Steps.Select((step, index) => ((CurveDto)step).Exponent ?? 1.0).Select((number, index) => index == made.Selected ? $"[{number}]" : $"{number}"))} / {string.Join(' ', Enumerable.Range(0, before).Select(made.Place))}";

	[Theory]
	[InlineData(0, 3, false, "3 4 [2] / 2 0 1")]
	[InlineData(0, 2, false, "3 [2] 4 / 1 0 2")]
	[InlineData(2, 0, false, "[4] 2 3 / 1 2 0")]
	[InlineData(1, 1, false, "nothing")]
	[InlineData(1, 2, false, "nothing")]
	[InlineData(1, 2, true, "2 3 [3] 4 / 0 1 3")]
	[InlineData(2, 0, true, "[4] 2 3 4 / 1 2 3")]
	public void AStep_IsMovedOrCopied(int from, int to, bool copy, string expected) => Assert.Equal(expected, Text(StepEdits.Move(Steps(2, 3, 4), from, to, copy), 3));

	[Fact]
	public void AStep_IsAddedOrRemoved()
	{
		Assert.Equal("2 [1] 3 / 0 2", Text(StepEdits.Add(Steps(2, 3), 1, new CurveDto()), 2));
		Assert.Equal("2 [4] / 0 -1 1", Text(StepEdits.Remove(Steps(2, 3, 4), 1, 1), 3));
		Assert.Equal("2 [3] / 0 1 -1", Text(StepEdits.Remove(Steps(2, 3, 4), 2, 2), 3));
		// Another one than the selected one.
		Assert.Equal("3 [4] / -1 0 1", Text(StepEdits.Remove(Steps(2, 3, 4), 0, 2), 3));
		Assert.Equal("[2] 3 / 0 1 -1", Text(StepEdits.Remove(Steps(2, 3, 4), 2, 0), 3));
	}

	[Fact]
	public void WithOneStepLeft_TheListIsGone_ButItsNameStays()
	{
		var own = new ModifierChainDto { Steps = Steps(2, 3) };
		Assert.Equal(new CurveDto { Exponent = 2 }, StepEdits.With(_Profile, own, Steps(2)));
		Assert.Null(StepEdits.With(_Profile, own, [new CurveDto()]));
		Assert.Null(StepEdits.With(_Profile, own, []));
		Assert.Equal(new CurveReferenceDto { Curve = "stick" }, StepEdits.With(_Profile, own, [new CurveReferenceDto { Curve = "stick" }]));

		var shared = own with { Name = "Both" };
		Assert.Equal("Both", Assert.IsType<ModifierChainDto>(StepEdits.With(_Profile, shared, Steps(2, 3, 4))).Name);
		Assert.Equal(new CurveDto { Name = "Both", Exponent = 2 }, StepEdits.With(_Profile, shared, Steps(2)));
		Assert.Equal(new CurveDto { Name = "Both" }, StepEdits.With(_Profile, shared, [new CurveDto()]));
		// It can't be another shared one under its own name.
		Assert.Equal(new CurveDto { Name = "Both", Exponent = 1.8 }, StepEdits.With(_Profile, shared, [new CurveReferenceDto { Curve = "stick" }]));
	}

	[Fact]
	public void WhatIsShownInsideOfAStep_GoesAlong()
	{
		var view = new StageView { Raw = static _ => 0.0, Read = static _ => 0.0, Move = static (_, _) => { } };
		view.Precision.UnionWith(["", "-step0", "-step1-normal", "-step10"]);
		view.AllSteps.UnionWith(["", "-step2"]);
		view.SelectStep("-step1", 3);
		view.SelectStep("-precision", 4);

		view.StepsChanged("", new([], 0, static old => old switch { 0 => 1, 1 => 0, 2 => -1, _ => old }), 9);

		Assert.Equal(["", "-step0-normal", "-step1", "-step10"], view.Precision.Order(StringComparer.Ordinal));
		Assert.Equal([""], view.AllSteps);
		Assert.Equal((3, 0, 4), (view.StepOf("-step0", 9), view.StepOf("-step1", 9), view.StepOf("-precision", 9)));
		Assert.Equal((1, -1), (view.StepOf("-step0", 2), view.StepOf("-step0", 0)));
	}
}