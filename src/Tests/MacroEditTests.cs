using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using ModeStepKind = SharpSticks.ProfileEditor.ModeStepKind;

namespace SharpSticks.Tests;

/// <summary>What the editor offers for a macro route besides its steps.</summary>
public sealed class MacroEditTests
{
	private static MacroRouteDto Macro(params MacroActionDto[] onPress) => new()
	{
		Id = "m", Layer = "main", Source = new DeviceButtonSourceDto { Device = "stick", Button = 1 }, OnPress = [..onPress],
	};

	[Fact]
	public void PressedAgain_CanOnlyMatter_WhenTheStepsTakeTime()
	{
		Assert.False(MacroRepeat.CanMatter(Macro(new PressKeyDto { Key = NamedKey.Space })));
		Assert.True(MacroRepeat.CanMatter(Macro(new PressKeyDto { Key = NamedKey.Space }, new WaitDto { DurationMs = 15 }, new ReleaseKeyDto { Key = NamedKey.Space })));
		Assert.True(MacroRepeat.CanMatter(Macro() with { OnRelease = [new WaitDto { DurationMs = 5 }] }));
	}

	[Fact]
	public void PressedAgain_StaysVisible_WhenTheProfileHasAChoice() =>
		Assert.True(MacroRepeat.CanMatter(Macro() with { Reentry = MacroReentry.DropIfBusy }));

	[Fact]
	public void PressedAgain_UsualValue_LeavesTheFile()
	{
		var changed = MacroRepeat.With(Macro(), MacroReentry.CancelAndRestart);
		Assert.Equal(MacroReentry.CancelAndRestart, changed.Reentry);
		Assert.Null(MacroRepeat.With(changed, MacroReentry.QueueUntilDone).Reentry);
		Assert.Equal(ButtonMacroRoute.DefaultReentry, MacroReentry.QueueUntilDone);
	}

	[Theory]
	[InlineData(0, 1, 0, 0, false, 0)]
	[InlineData(0, 0, 0, 2, false, 1)]
	[InlineData(0, 0, 1, 2, false, 2)]
	[InlineData(0, 1, 0, 0, true, 0)]
	[InlineData(0, 1, 0, 2, true, 2)]
	public void DraggedStep_LandsWhereTheLineWas(int list, int index, int to, int toIndex, bool copy, int expected) =>
		Assert.Equal(expected, ModeSteps.Landing(list, index, to, toIndex, copy));

	[Theory]
	[InlineData(1, 1)]
	[InlineData(1, 2)]
	public void DraggedStep_StaysWhenDroppedBesideItself(int index, int toIndex) =>
		Assert.Null(ModeSteps.Landing(0, index, 0, toIndex, false));

	[Theory]
	[InlineData("40 -10", 40, -10)]
	[InlineData("40, -10", 40, -10)]
	[InlineData("40;10", 40, 10)]
	[InlineData("12,5 30", 12.5, 30)]
	[InlineData("50% 25%", 50, 25)]
	[InlineData("0.5,0.25", 0.5, 0.25)]
	public void TwoNumbers_AreRead(string typed, double first, double second) => Assert.Equal((first, second), StepNumbers.Two(typed));

	[Theory]
	[InlineData("")]
	[InlineData("40")]
	[InlineData("a b")]
	[InlineData("1 2 3")]
	public void TwoNumbers_NeedTwo(string typed) => Assert.Null(StepNumbers.Two(typed));

	[Fact]
	public void MouseSteps_SayWhereTheMouseGoes()
	{
		var document = ProfileJson.Parse(ProfileTestData.Json(ProfileTestData.AxisRoute("roll")));
		var steps = ModeSteps.Read(document, [new MoveMouseDto { Dx = 40, Dy = -10 }, new MoveMouseToDto { X = 0.5, Y = 0.25 }, new MoveMouseDto { Dx = 0, Dy = 3 }]);

		Assert.Equal(["Move mouse 40 right, 10 up", "Move mouse to 50% across, 25% down", "Move mouse 3 down"], steps.Select(static step => $"{step.Text} {step.What}"));
		Assert.All(steps, static step => Assert.Equal(ModeStepKind.Other, step.Kind));
		Assert.Equal(2, new RouteText(document).Target(steps[0].Actions[0])!.Parts.Length);
	}

	/// <summary>The lists count what the details show, where a tap is one step.</summary>
	[Fact]
	public void Steps_AreCountedAsTheyAreShown()
	{
		PressKeyDto press = new() { Key = NamedKey.Space };
		ReleaseKeyDto release = new() { Key = NamedKey.Space };
		WaitDto brief = new() { DurationMs = 15 }, pause = new() { DurationMs = 500 };
		var document = ProfileJson.Parse(ProfileTestData.Json(ProfileTestData.AxisRoute("roll")));

		Assert.Equal((0, 0), Count());
		Assert.Equal((1, 1), Count(press, brief, release));
		Assert.Equal((3, 3), Count(press, pause, release));
		Assert.Equal((4, 4), Count(press, brief, release, pause, press, brief, release, press));
		Assert.Equal((3, 3), Count(press, press, brief, release, brief));
		Assert.Equal("Macro", new RouteText(document).Line(Macro(press, brief, release)).Kind);
		Assert.Equal("2 steps", new RouteText(document).Line(Macro(press, brief, release) with { OnRelease = [press, brief, release] }).Output.Name);

		(int Read, int Counted) Count(params MacroActionDto[] actions) => (ModeSteps.Read(document, [..actions]).Length, ModeSteps.Count([..actions]));
	}

	[Fact]
	public void NextModeStep_NamesItsModes()
	{
		var document = ProfileJson.Parse(ProfileTestData.Json(ProfileTestData.AxisRoute("roll"))) with
		{
			Layers = [new() { Id = "main" }, new() { Id = "a", Name = "Landing" }, new() { Id = "b", Name = "Combat" }],
		};
		var steps = ModeSteps.Read(document, [new CycleLayersActionDto { Layers = ["a", "b"] }, new CycleLayersActionDto { Layers = ["a"] }]);
		Assert.Equal(["Next mode of Landing, Combat", "Switch mode Landing"], steps.Select(static step => $"{step.Text} {step.What}"));
	}
}
