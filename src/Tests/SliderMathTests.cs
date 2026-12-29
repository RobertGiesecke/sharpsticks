using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>The numbers of custom types: what has a slider, in which unit, and with which steps.</summary>
public sealed class SliderMathTests
{
	private static CustomSettingSchema Setting(string kind) => new() { Name = "value", Value = kind };

	[Theory]
	[InlineData(CustomValueKinds.Ratio, true, false, "±1%")]
	[InlineData(CustomValueKinds.AxisPosition, true, false, "±1%")]
	[InlineData(CustomValueKinds.Exponent, true, true, "±0.1")]
	[InlineData(CustomValueKinds.Duration, false, false, "±10 ms")]
	[InlineData(CustomValueKinds.Factor, false, false, "±0.1")]
	[InlineData(CustomValueKinds.Number, false, false, "±0.1")]
	public void EachKind_HasItsControl(string kind, bool slider, bool log, string step)
	{
		var limits = SliderMath.Of(Setting(kind))!;
		Assert.Equal((slider, log), (limits.HasSlider, limits.IsLog));
		Assert.Equal(step, SliderMath.StepText(limits, 0));
	}

	[Fact]
	public void WholeNumbersAndUnknownKinds_ArePlainFields()
	{
		Assert.Null(SliderMath.Of(Setting(CustomValueKinds.Number) with { Integer = true }));
		Assert.Null(SliderMath.Of(Setting(CustomValueKinds.MouseCounts)));
		Assert.Null(SliderMath.Of(Setting(CustomValueKinds.ButtonNumber)));
	}

	[Fact]
	public void TheStep_GetsFinerTwice_AndThenStartsAgain()
	{
		var ratio = SliderMath.Of(Setting(CustomValueKinds.Ratio))!;
		Assert.Equal(["±1%", "±0.1%", "±0.01%"], Enumerable.Range(0, SliderMath.Levels).Select(level => SliderMath.StepText(ratio, level)));
		Assert.Equal(0.01, SliderMath.Step(ratio, 9), 9);
	}

	[Fact]
	public void AShare_IsShownInPercent_AndStoredAsItWas()
	{
		var ratio = SliderMath.Of(Setting(CustomValueKinds.Ratio))!;
		Assert.Equal(35.0, SliderMath.Shown(ratio, 0.35));
		Assert.Equal(0.35, SliderMath.Stored(ratio, 35.0));
		Assert.Equal(0.3525, SliderMath.Stored(ratio, 35.25));
		Assert.Equal((0.0, 100.0), ratio.Slider);
		Assert.Equal((-100.0, 100.0), SliderMath.Of(Setting(CustomValueKinds.AxisPosition))!.Slider);
	}

	[Fact]
	public void Snap_PutsAValueOnTheStep_WithinTheLimits()
	{
		var ratio = SliderMath.Of(Setting(CustomValueKinds.Ratio))!;
		Assert.Equal(35.0, SliderMath.Snap(ratio, 35.4, 1.0));
		Assert.Equal(35.4, SliderMath.Snap(ratio, 35.44, 0.1));
		Assert.Equal(100.0, SliderMath.Snap(ratio, 140.0, 1.0));
		Assert.Equal(0.3, SliderMath.Snap(SliderMath.Of(Setting(CustomValueKinds.Exponent))!, 0.1 + 0.2, 0.1));
	}

	[Fact]
	public void AnExponent_HasALogarithmicSlider_WithOneInTheMiddle()
	{
		var exponent = SliderMath.Of(Setting(CustomValueKinds.Exponent))!;
		Assert.Equal(0.0, SliderMath.ToSlider(exponent, 1.0), 9);
		Assert.Equal(100.0, SliderMath.ToSlider(exponent, 10.0), 9);
		Assert.Equal(-100.0, SliderMath.ToSlider(exponent, 0.01), 9);
		Assert.Equal(2.0, SliderMath.FromSlider(exponent, SliderMath.ToSlider(exponent, 2.0)), 9);
		Assert.StartsWith("M1 19", SliderMath.Mini(2.0));
		Assert.EndsWith("L27 1", SliderMath.Mini(2.0));
	}

	[Fact]
	public void WhatTheTypeSays_CountsBeforeTheKind()
	{
		var limits = SliderMath.Of(Setting(CustomValueKinds.Ratio) with { Min = 0.2, Max = 0.8, Step = 0.05 })!;
		Assert.Equal((20.0, 80.0, 5.0), (limits.Low, limits.High, limits.Step));
		Assert.Equal("±5%", SliderMath.StepText(limits, 0));
	}
}
