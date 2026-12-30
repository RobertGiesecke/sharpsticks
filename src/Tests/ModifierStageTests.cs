using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Modifiers with others inside: what the page works out for them, and how it makes and opens them.</summary>
public sealed class ModifierStageTests
{
	private static readonly DeviceButtonSourceDto Button = new() { Device = "stick", Button = 3 };
	private static readonly DeviceAxisSourceDto Lever = new() { Device = "stick", Axis = InputAbstractions.Axis.Z, Mode = InputAbstractions.AxisMode.Unsigned };
	private static readonly CurveDto Half = new() { Max = 0.5 };
	private static readonly CurveDto Quarter = new() { Max = 0.25 };

	private static ProfileDocument Document(string curves = "") => ProfileJson.Parse(Json(AxisRoute(), curves: curves));

	private static StageInputs Inputs(double lever = 0.0, bool held = false) => new(_ => lever * 2.0 - 1.0, _ => held);

	[Fact]
	public void NoModifier_IsAStraightLine_AndACurveIsItsCurve()
	{
		var document = Document();
		Assert.Equal(0.6, StageMath.Apply(document, null, 0.6, StageInputs.AtRest), 6);
		Assert.Equal(0.3, StageMath.Apply(document, Half, 0.6, StageInputs.AtRest), 6);
	}

	[Fact]
	public void OnlyWhile_UsesOneSideOrTheOther()
	{
		var document = Document();
		var modifier = ModifierStages.WhileHeld(Half, Button) with { Pressed = Quarter };
		Assert.Equal(0.5, StageMath.Apply(document, modifier, 1.0, Inputs()), 6);
		Assert.Equal(0.25, StageMath.Apply(document, modifier, 1.0, Inputs(held: true)), 6);
	}

	/// <summary>The page has no class for it, but it knows where the user has put it.</summary>
	[Theory]
	[InlineData(true, 0.0, 0.0, 0.5)]
	[InlineData(true, 0.5, 0.5, 0.375)]
	// With a center, and inverted. A blend takes nothing below 0.
	[InlineData(false, 0.0, 1.0, 0.25)]
	[InlineData(false, 1.0, -1.0, 0.5)]
	public void AComputedLever_IsWhereThePagePutsIt(bool isUncentered, double at, double read, double expected)
	{
		var document = ProfileJson.Parse(Json(AxisRoute()).Replace("\"curves\": {", """ "computed": { "cs": { "type": "me.lever", "settings": { } } }, "curves": { """));
		var kinds = CustomKinds.FromSchemas([new() { Type = "me.lever", Category = CustomCategories.Source, Output = CustomOutputs.Axis, Centered = !isUncentered, Properties = [] }]);
		var source = new ComputedAxisSourceDto { Source = "cs", Invert = isUncentered ? null : true };
		var blend = new BlendedCurveDto { Normal = Half, Precision = Quarter, Factors = [new AxisValueDto { Source = source }] };

		Assert.Equal(expected, StageMath.Apply(document, blend, 1.0, Inputs(at), kinds), 6);
		Assert.Equal(read, StageMath.Apply(document, ModifierStages.ValueOf(source), 0.3, Inputs(at), kinds), 6);
		Assert.Equal(0.0, BlendLever.AtRest(document, blend, kinds));
	}

	[Fact]
	public void WrappingInOnlyWhile_KeepsWhatWasThere_ForWhenTheButtonIsNotHeld()
	{
		var wrapped = ModifierStages.WhileHeld(Half, Button);
		Assert.Equal([Button], wrapped.Buttons);
		Assert.Same(Half, wrapped.NotPressed);
		Assert.Equal(new CurveDto(), wrapped.Pressed);
		Assert.Same(Half, ModifierStages.WithoutButtons(wrapped));
	}

	[Fact]
	public void WithoutAHeldSide_TheButtonChangesNothing_AsInARunningProfile()
	{
		var modifier = new WhenPressedDto { Buttons = [Button], NotPressed = Half };
		Assert.Same(Half, ModifierStages.WhenHeld(modifier));
		Assert.Equal(0.5, StageMath.Apply(Document(), modifier, 1.0, Inputs(held: true)), 6);

		// A straight line is written out, or it would be no straight line.
		Assert.Equal(1.0, StageMath.Apply(Document(), ModifierStages.WithSide(modifier, held: true, null), 1.0, Inputs(held: true)), 6);
	}

	[Fact]
	public void AStatefulBlend_IsAsAfterALongTimeWithTheLeverThere()
	{
		var blend = new BlendedCurveDto { Normal = new CurveDto(), Precision = Half, Factors = [ModifierStages.ValueOf(Lever)], Stateful = true, LeverSmoothingMs = 200 };
		Assert.Equal(0.75, StageMath.Apply(Document(), blend, 1.0, Inputs(lever: 0.5)), 6);
		Assert.Equal(0.5, StageMath.Share(Document(), blend, Inputs(lever: 0.5)), 6);
	}

	[Fact]
	public void AMerge_IsTheLibrarys()
	{
		Assert.Equal(1.0, StageMath.Merge(InputAbstractions.MergeMode.Sum, 0.7, 0.6), 6);
		Assert.Equal(0.5, StageMath.Merge(InputAbstractions.MergeMode.Sum, 1.5, -1.0), 6);
		Assert.Equal(0.65, StageMath.Merge(InputAbstractions.MergeMode.Average, 0.7, 0.6), 6);
		Assert.Equal(0.42, StageMath.Merge(InputAbstractions.MergeMode.Multiply, 0.7, 0.6), 6);
		Assert.True(double.IsNaN(StageMath.Merge(InputAbstractions.MergeMode.Max, 0.7, double.NaN)));
	}

	[Fact]
	public void AFineAxis_SendsSmallValuesToItsFineOutput_WhileTheLeverIsPulled()
	{
		var target = new AxisTargetDto { Output = "vjoy", Axis = InputAbstractions.Axis.X };
		var fine = new FineAxisRouteDto { Id = "f", Layer = "main", Source = Lever, Coarse = target, Fine = target with { Axis = InputAbstractions.Axis.Y }, FineScale = 0.2 };
		Assert.Equal((0.0, 0.5), Rounded(StageMath.Split(fine, 0.1, null)));
		Assert.Equal((0.5, 0.0), Rounded(StageMath.Split(fine, 0.5, null)));
		Assert.Equal((0.1, 0.0), Rounded(StageMath.Split(fine, 0.1, 0.5)));
		Assert.Equal((0.0, 0.5), Rounded(StageMath.Split(fine, 0.1, 1.0)));
		Assert.Equal((0.0, 1.0), Rounded(StageMath.Split(fine, 0.5, 1.0)));
		Assert.Equal((0.0, -1.0), Rounded(StageMath.Split(fine, -0.5, 1.0)));
		Assert.Equal((0.5, 0.0), Rounded(StageMath.Split(fine, 0.5, 0.5)));
		Assert.True(double.IsNaN(StageMath.Split(fine with { FineScale = 0.0 }, 0.1, null).Coarse));

		var toCoarse = fine with { Overflow = InputAbstractions.FineAxisOverflow.CoarseTakesOver };
		Assert.Equal((0.0, 0.5), Rounded(StageMath.Split(toCoarse, 0.1, 1.0)));
		Assert.Equal((0.5, 0.0), Rounded(StageMath.Split(toCoarse, 0.5, 1.0)));
		Assert.Equal((0.5, 0.0), Rounded(StageMath.Split(toCoarse, 0.5, 0.5)));
		Assert.Equal((0.5, 0.0), Rounded(StageMath.Split(toCoarse, 0.5, null)));

		static (double, double) Rounded((double Coarse, double Fine) split) => (Math.Round(split.Coarse, 6), Math.Round(split.Fine, 6));
	}

	[Fact]
	public void ValueOf_TakesTheOtherAxis_AndThenItsOwnModifier()
	{
		var document = Document();
		var modifier = ModifierStages.ValueOf(Lever) with { Modifier = Half };
		Assert.Equal(0.4, StageMath.Apply(document, modifier, -1.0, Inputs(lever: 0.8)), 6);
	}

	[Fact]
	public void ABlend_MixesItsSidesByTheLever_WhateverTheSidesAre()
	{
		var document = Document();
		var blend = new BlendedCurveDto
		{
			Normal = ModifierStages.WhileHeld(null, Button) with { Pressed = Quarter },
			Precision = Half,
			Factors = [ModifierStages.ValueOf(Lever)],
		};
		Assert.Equal(1.0, StageMath.Apply(document, blend, 1.0, Inputs()), 6);
		Assert.Equal(0.5, StageMath.Apply(document, blend, 1.0, Inputs(lever: 1.0)), 6);
		Assert.Equal(0.75, StageMath.Apply(document, blend, 1.0, Inputs(lever: 0.5)), 6);
		Assert.Equal(0.375, StageMath.Apply(document, blend, 1.0, Inputs(lever: 0.5, held: true)), 6);
		Assert.Equal(0.5, StageMath.Share(document, blend, Inputs(lever: 0.5)), 6);
	}

	[Fact]
	public void ACustomSide_HasNoValueHere_UnlessItTakesNoPart()
	{
		var document = Document();
		var custom = new CustomModifierDto { Type = "Wobble", Values = [] };
		var blend = new BlendedCurveDto { Normal = Half, Precision = custom, Factors = [ModifierStages.ValueOf(Lever)] };
		Assert.Equal(0.5, StageMath.Apply(document, blend, 1.0, Inputs()), 6);
		Assert.True(double.IsNaN(StageMath.Apply(document, blend, 1.0, Inputs(lever: 0.5))));
		Assert.True(double.IsNaN(StageMath.Apply(document, custom, 1.0, Inputs())));
	}

	[Fact]
	public void ASharedEntry_IsFollowed_AndACircleEnds()
	{
		var document = Document(""" "soft": { "kind": "curve", "max": 0.5 }, "a": { "kind": "ref", "curve": "b" }, "b": { "kind": "ref", "curve": "a" } """);
		Assert.Equal(0.5, StageMath.Apply(document, new CurveReferenceDto { Curve = "soft" }, 1.0, StageInputs.AtRest), 6);
		Assert.True(double.IsNaN(StageMath.Apply(document, new CurveReferenceDto { Curve = "a" }, 1.0, StageInputs.AtRest)));
		Assert.True(double.IsNaN(StageMath.Apply(document, new CurveReferenceDto { Curve = "gone" }, 1.0, StageInputs.AtRest)));
	}

	[Fact]
	public void Buttons_AreAddedChangedAndRemoved()
	{
		var other = Button with { Button = 4 };
		var one = ModifierStages.WhileHeld(null, Button);
		var two = ModifierStages.WithButton(one, 1, other);
		Assert.Equal([Button, other], two.Buttons);
		Assert.Equal([other, other], ModifierStages.WithButton(two, 0, other).Buttons);
		Assert.Equal([other], ModifierStages.WithButton(two, 0, null).Buttons);
	}

	[Fact]
	public void ASideOfABlend_IsNeverMissing()
	{
		var blend = new BlendedCurveDto { Normal = Half, Precision = Quarter, Factors = [] };
		Assert.Equal(new CurveDto(), ModifierStages.WithSide(blend, precision: true, null).Precision);
		Assert.Equal(Quarter, ModifierStages.WithSide(blend, precision: false, Quarter).Normal);
	}

	[Fact]
	public void ALink_OpensThePartsOnItsWay()
	{
		var document = Document(""" "soft": { "kind": "curve", "max": 0.5 } """);
		var inner = new BlendedCurveDto { Normal = Half, Precision = new CurveReferenceDto { Curve = "soft" }, Factors = [] };
		var modifier = ModifierStages.WhileHeld(null, Button) with { Pressed = inner };
		var view = new StageView { Raw = static _ => 0.0, Read = static _ => 0.0, Move = static (_, _) => { } };
		view.Open(document, modifier, ["pressed", "precision"]);
		Assert.True(view.IsHeld(modifier));
		Assert.Contains(ModifierStages.HeldKey, view.Precision);
		Assert.True(view.Inputs.IsHeld(Button));

		// Another link shows the first sides again.
		view.Open(document, modifier, []);
		Assert.False(view.IsHeld(modifier));
	}

	[Fact]
	public void TheModifiersOfARoute_AreReadAndSetByTheirPlace()
	{
		var first = new MergedInputDto { Source = Lever, Modifier = Half };
		var merged = new MergedAxisRouteDto { Id = "m", Layer = "main", First = first, Second = new() { Source = Lever }, Target = new() { Output = "vjoy", Axis = InputAbstractions.Axis.X } };
		Assert.Same(Half, ModifierStages.Get(merged, string.Empty));
		Assert.Null(ModifierStages.Get(merged, ModifierSlots.Second));
		var changed = (MergedAxisRouteDto)ModifierStages.Set(merged, ModifierSlots.Second, Quarter);
		Assert.Same(Quarter, changed.Second.Modifier);
		Assert.Same(Half, changed.First.Modifier);
		var document = Document() with { Routes = [merged] };
		Assert.Equal("routes[0].second.modifier", ModifierStages.Path(document, merged, ModifierSlots.Second));
		Assert.Equal("routes[0].first.modifier", ModifierStages.Path(document, merged, string.Empty));
	}
}
