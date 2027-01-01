using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>An expression as a text and back.</summary>
public sealed class FormulaTests
{
	// Two things are called "Trigger" and "Brake lever", and "Gear down" is a state and a button.
	private static readonly ProfileDocument _Profile = EditorProfiles.Change("Formula",
		"""
		"computed": {
		  "gear": { "type": "buttonState", "name": "Gear down", "settings": { "button": { "kind": "button", "device": "left", "button": 3 }, "how": "held" } },
		  "odd": { "type": "buttonState", "name": "VTOL [on]", "settings": { "button": { "kind": "button", "device": "left", "button": 4 }, "how": "held" } }
		}
		""") is var profile && profile.Devices is { } devices
		? profile with
		{
			Devices = devices.SetItem("right", devices["right"] with
			{
				Axes = devices["right"].Axes!.SetItem("rx", devices["right"].Axes!["rx"] with { Name = "Brake lever" }),
				Buttons = devices["right"].Buttons!.SetItem("7", new() { Name = "Gear down" }).SetItem("8", new() { Name = "Left trigger" }),
			}),
		}
		: throw new InvalidOperationException();

	private static readonly Workspace _Work = new("formula", 1, _Profile);

	private static FormulaScope Scope(ButtonSourceDto? tree = null, string? self = null) => FormulaScope.Of(_Work, tree, self);

	private static string Spaces(string text) => text.Replace('\u00a0', ' ');

	private static string Said(string text, FormulaStyle style = FormulaStyle.Words) =>
		Formula.Parse(text, Scope()) is { Tree: { } tree } ? Spaces(Formula.Write(tree, Scope(), style)) : $"{Formula.Parse(text, Scope()).Problem!.Text}";

	[Theory]
	[InlineData("geardown", "[Gear down]")]
	[InlineData("GEAR_DOWN", "[Gear down]")]
	[InlineData("[gear down]", "[Gear down]")]
	[InlineData("LeftStick.Button5 and Landing", "[Left stick.Button 5] and [Landing]")]
	[InlineData("leftstick.buttons.pinky", "[Pinky]")]
	[InlineData("LeftStick.Axes.BrakeLever < 20%", "[Left stick.Brake lever] < 0.2")]
	[InlineData("LeftStick.Slider1 > .25", "[Left stick.Brake lever] > 0.25")]
	[InlineData("Twist<-0.5", "[Twist] < -0.5")]
	[InlineData("Twist ≥ −0.5", "[Twist] >= -0.5")]
	[InlineData("Twist > Seesaw", "[Twist] > [Seesaw]")]
	[InlineData("pinky or trigger AND landing", "[Pinky] or ([Trigger] and [Landing])")]
	[InlineData("(pinky or trigger) && landing", "([Pinky] or [Trigger]) and [Landing]")]
	[InlineData("!pinky || not (trigger && landing)", "not [Pinky] or not ([Trigger] and [Landing])")]
	[InlineData("not not pinky", "[Pinky]")]
	[InlineData("not (not (pinky or trigger))", "[Pinky] or [Trigger]")]
	[InlineData("not (twist < 0)", "not ([Twist] < 0)")]
	[InlineData("not not twist < 0", "[Twist] < 0")]
	[InlineData("pinky = true and trigger == false", "[Pinky] and not [Trigger]")]
	[InlineData("pinky <> true", "not [Pinky]")]
	[InlineData("((pinky))", "[Pinky]")]
	[InlineData("vtolon", "[VTOL (on)]")]
	[InlineData("0.2 < twist", "[Twist] > 0.2")]
	[InlineData("20% >= twist and pinky", "[Twist] <= 0.2 and [Pinky]")]
	[InlineData("-0.5<twist<=0.5", "-0.5 < [Twist] <= 0.5")]
	[InlineData("0.5 >= twist > -0.5", "-0.5 < [Twist] <= 0.5")]
	[InlineData("seesaw < twist < 0.5", "[Seesaw] < [Twist] < 0.5")]
	[InlineData("0.5 > twist >= seesaw", "[Seesaw] <= [Twist] < 0.5")]
	[InlineData("0.5 <= twist <= 0.5", "0.5 <= [Twist] <= 0.5")]
	[InlineData("not 0 < twist < 0.5 or pinky", "not (0 < [Twist] < 0.5) or [Pinky]")]
	[InlineData("not not 0 < twist < 0.5", "0 < [Twist] < 0.5")]
	[InlineData("twist > 0 and twist < 0.5", "[Twist] > 0 and [Twist] < 0.5")]
	[InlineData("pinky\n\tand trigger", "[Pinky] and [Trigger]")]
	public void WhatIsTyped_IsUnderstood(string typed, string expected) => Assert.Equal(expected, Said(typed));

	[Theory]
	[InlineData("pinky and not (trigger or twist<0)", "[Pinky] && !([Trigger] || [Twist] < 0)")]
	[InlineData("not pinky", "![Pinky]")]
	public void TheOtherSpelling_IsWritten(string typed, string expected) => Assert.Equal(expected, Said(typed, FormulaStyle.Signs));

	[Theory]
	[InlineData("", "Choose what has to be true.", 0, 0)]
	[InlineData("pinky and ", "Something is missing at the end.", 8, 9)]
	[InlineData("pinky trigger", "Before “trigger”, “and” or “or” is missing.", 6, 13)]
	[InlineData("(pinky", "This bracket is never closed.", 0, 1)]
	[InlineData("pinky)", "This bracket was never opened.", 5, 6)]
	[InlineData("[pinky", "Here a “]” is missing.", 0, 6)]
	[InlineData("pinky + trigger", "Before “+”, “and” or “or” is missing.", 6, 7)]
	[InlineData("and pinky", "Before “and”, the name of something is missing.", 0, 3)]
	[InlineData("twist", "Twist is an axis. Compare it, such as “> 0.5”.", 0, 5)]
	[InlineData("twist = 0.5", "An axis is hardly ever exactly at one place. Use < or >.", 6, 7)]
	[InlineData("twist > 3", "Twist goes from -1 to 1.", 8, 9)]
	[InlineData("twist > pinky", "Pinky is only true or false, so it can’t be compared with Twist.", 8, 13)]
	[InlineData("twist > twist", "This compares Twist with itself.", 8, 13)]
	[InlineData("twist >", "After “>”, a number or an axis is missing.", 6, 7)]
	[InlineData("0.5", "After “0.5”, a sign such as “<” is missing.", 2, 3)]
	[InlineData("0.5 and pinky", "After “0.5”, a sign such as “<” is missing.", 4, 7)]
	[InlineData("0.5 <", "After “<”, an axis or a value is missing.", 4, 5)]
	[InlineData("0.5 < 0.7", "After “<”, an axis or a value is missing.", 6, 9)]
	[InlineData("0.5 < pinky", "Pinky is only true or false, so it can’t be compared.", 6, 11)]
	[InlineData("3 < twist", "Twist goes from -1 to 1.", 0, 1)]
	[InlineData("0.7 < twist > 0.1", "Both signs have to point the same way, such as “0.1 < Twist < 0.7”.", 12, 13)]
	[InlineData("0 < twist = 0.5", "Both signs have to point the same way, such as “0 < Twist < 0.5”.", 10, 11)]
	[InlineData("twist > 0 < 0.5", "The axis belongs in the middle, such as “0 < Twist < 0.5”.", 10, 11)]
	[InlineData("seesaw < twist > 0.5", "Both signs have to point the same way, such as “-0.5 < Twist < 0.5”.", 15, 16)]
	[InlineData("0 < twist <", "After “<”, a number or an axis is missing.", 10, 11)]
	[InlineData("pinky and 0.5 < twist < 0.5", "No number fits between them.", 10, 27)]
	[InlineData("pinky > 2", "Pinky is only true or false, so it can’t be compared.", 6, 9)]
	[InlineData("brakelever < 0.2", "“brakelever” is there twice. Choose one.", 0, 10)]
	[InlineData("pinki", "There is no “pinki”.", 0, 5)]
	[InlineData("left. and", "There is no “left. and”.", 0, 9)]
	[InlineData("pinky and left.", "After the dot, a name is missing.", 14, 15)]
	public void AMistake_IsSaid_WhereItIs(string typed, string text, int from, int to)
	{
		var formula = Formula.Parse(typed, Scope());
		Assert.Null(formula.Tree);
		Assert.Equal((text, from, to), (formula.Problem!.Text, formula.Problem.From, formula.Problem.To));
	}

	// "Crime stat" is always a whole number, and "Height" is in m. "Shields" are in %, and "Load" says nothing about itself.
	private static readonly Workspace _Measured = Measured();

	private static Workspace Measured()
	{
		var work = new Workspace("measured", 1, EditorProfiles.Change("Measured", """
			"computed": {
			  "crime": { "type": "m.crime", "name": "Crime stat", "settings": {} }, "height": { "type": "m.height", "name": "Height", "settings": {} },
			  "shields": { "type": "m.shields", "name": "Shields", "settings": {} }, "load": { "type": "m.load", "name": "Load", "settings": {} }
			}
			"""));
		using var kinds = JsonDocument.Parse("""
			[{ "type": "m.crime", "category": "source", "output": "value", "number": { "whole": true, "from": 0, "to": 5 }, "properties": [] },
			 { "type": "m.height", "category": "source", "output": "value", "number": { "unit": "m", "from": 0, "to": 200 }, "properties": [] },
			 { "type": "m.shields", "category": "source", "output": "value", "number": { "unit": "%", "from": 0, "to": 100 }, "properties": [] },
			 { "type": "m.load", "category": "source", "output": "value", "properties": [] }]
			""");
		work.SetCustom(new() { Status = CustomBuildStatus.Ok, Kinds = CustomKinds.ReadSchemas(kinds.RootElement) });
		return work;
	}

	[Theory]
	[InlineData("crimestat > 2", "[Crime stat] > 2")]
	[InlineData("crimestat = 3 and pinky", "[Crime stat] = 3 and [Pinky]")]
	[InlineData("crimestat == 3", "[Crime stat] = 3")]
	[InlineData("crimestat != 3", "[Crime stat] <> 3")]
	[InlineData("3 = crimestat", "[Crime stat] = 3")]
	[InlineData("1 < crimestat <= 4", "1 < [Crime stat] <= 4")]
	[InlineData("height < 5000", "[Height] < 5000")]
	[InlineData("height < 50 m", "[Height] < 50")]
	[InlineData("10m < height < 50m and pinky", "10 < [Height] < 50 and [Pinky]")]
	[InlineData("height < 50 and pinky", "[Height] < 50 and [Pinky]")]
	[InlineData("shields < 30%", "[Shields] < 30")]
	[InlineData("shields < 30 %", "[Shields] < 30")]
	[InlineData("height > shields", "[Height] > [Shields]")]
	[InlineData("crimestat", "Crime stat is a number. Compare it, such as “> 4”.")]
	[InlineData("height = 3", "Height isn’t always a whole number, so it is hardly ever exactly this one. Use < or >.")]
	[InlineData("height > twist", "Height is a number and Twist is an axis, so they can’t be compared.")]
	[InlineData("twist > height", "Height is a number and Twist is an axis, so they can’t be compared.")]
	[InlineData("1 < crimestat < 2", "No whole number fits between them.")]
	[InlineData("1 = crimestat < 2", "Before “<”, “and” or “or” is missing.")]
	[InlineData("height < 50 k", "Before “k”, “and” or “or” is missing.")]
	[InlineData("crimestat > pinky", "Pinky is only true or false, so it can’t be compared with Crime stat.")]
	[InlineData("crimestat >", "After “>”, a number or another value is missing.")]
	public void ANumber_IsComparedInItsOwnUnit(string typed, string expected)
	{
		var scope = FormulaScope.Of(_Measured, null, null);
		var formula = Formula.Parse(typed, scope);
		Assert.Equal(expected, formula.Tree is { } tree ? Spaces(Formula.Write(tree, scope, FormulaStyle.Words)) : formula.Problem!.Text);
	}

	/// <summary>The unit isn't in the text, but it is known where it belongs.</summary>
	[Fact]
	public void EachNumber_KnowsItsUnit()
	{
		var scope = FormulaScope.Of(_Measured, null, null);
		Assert.Equal([(2, "m"), (16, "m")], Formula.Parse("10 < height < 50 and crimestat > 2", scope).Units);
		Assert.Empty(Formula.Parse("height < 50 m and shields > 30%", scope).Units);
	}

	[Theory]
	[InlineData("pinki", "Pinky")]
	[InlineData("GearDwn", "Gear down")]
	[InlineData("BrakeLever", "Left stick.Brake lever|Right stick.Brake lever")]
	[InlineData("Left trigger", "Left stick.Left trigger|Right stick.Left trigger")]
	[InlineData("somethingelse", "")]
	public void WhatWasProbablyMeant_IsOffered(string typed, string expected)
	{
		var fixes = Formula.Parse($"[{typed}]", Scope()).Problem!.Fixes;
		Assert.Equal(expected, string.Join('|', fixes.Select(static fix => fix.Label)));
		Assert.All(fixes, static fix => Assert.NotNull(Formula.Parse(fix.IsCompared ? $"{fix.Written} > 0.5" : fix.Written, Scope()).Tree));
	}

	[Theory]
	[InlineData("0.5 < twist <= 0.2", "0.2 < [Twist] <= 0.5")]
	[InlineData("0.2 >= twist > 0.5", "0.2 < [Twist] <= 0.5")]
	[InlineData("0.5 < twist < 0.5", null)]
	public void AnEmptyRange_CanBeTurnedAround(string typed, string? expected) =>
		Assert.Equal(expected, Formula.Parse(typed, Scope()).Problem!.Instead is var (_, text) ? Spaces(text) : null);

	[Fact]
	public void EachLabel_LeadsToItsOwnThing()
	{
		var scope = Scope();
		Assert.Equal(scope.Terms.Length, scope.Terms.Select(static term => term.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count());
		Assert.All(scope.Terms, term => Assert.Same(term, Assert.Single(scope.Find(term.Written[1..^1]))));
		string[] labels = [..scope.Terms.Select(static term => term.Label)];
		Assert.Contains("A key", labels);
		Assert.Contains("Left stick.Button 5", labels);
		Assert.Contains("Pinky", labels);
	}

	[Fact]
	public void TheStateItself_CantBeAPart()
	{
		var problem = Formula.Parse("[Gear down]", Scope(self: "gear")).Problem;
		Assert.Equal("An expression can’t be a part of itself.", problem!.Text);
	}

	[Fact]
	public void WhatTheProfileHasLost_KeepsItsPlace()
	{
		var tree = new GroupSourceDto { Of = CombinationKind.All, Parts = [new LayerSourceDto { Layer = "gone" }, new DeviceButtonSourceDto { Device = "nowhere", Button = 99 }] };
		var scope = Scope(tree);
		var text = Formula.Write(tree, scope, FormulaStyle.Words);
		Assert.DoesNotContain("?", text, StringComparison.Ordinal);
		var problem = Formula.Parse(text, scope).Problem;
		Assert.Equal("This mode was deleted. Choose another one.", problem!.Text);
		Assert.Equal(tree.Parts[1], Formula.Parse(text[(text.IndexOf(" and ", StringComparison.Ordinal) + 5)..], scope).Tree);
	}

	/// <summary>Both views can do the same, so nothing may change on the way from one to the other.</summary>
	[Theory]
	[InlineData(FormulaStyle.Words)]
	[InlineData(FormulaStyle.Signs)]
	public void AnyExpression_IsTheSame_AfterItWasWrittenAndRead(FormulaStyle style)
	{
		var random = new Random(11);
		var all = Scope();
		var buttons = all.Terms.Where(static term => !term.IsCompared).ToArray();
		var axes = all.Terms.Where(static term => term.IsCompared).ToArray();
		for (var round = 0; round < 3000; round++)
		{
			var tree = Make(0);
			var scope = Scope2(tree);
			var wanted = Formula.Canonical(tree);
			var text = Formula.Write(tree, scope, style);
			if (wanted is null)
			{
				Assert.Empty(text);
				continue;
			}

			var formula = Formula.Parse(text, scope);
			Assert.True(formula.Problem is null, $"{text}: {formula.Problem?.Text}");
			Assert.True(wanted.Equals(formula.Tree), text);
			Assert.Equal(text, Formula.Write(formula.Tree!, scope, style));
			Assert.Equal(wanted, Formula.Canonical(wanted));
			Assert.All(formula.Names, static name => Assert.True(name.IsBox));

			// Whatever somebody is writing just then, it is read without a fault.
			var cut = random.Next(text.Length);
			_ = Formula.Parse(text[..cut], scope).At(cut);
			_ = Formula.Parse(text.Remove(cut, 1), scope).At(Math.Min(cut, text.Length - 1));
		}

		FormulaScope Scope2(ButtonSourceDto tree) => tree is LayerSourceDto ? Scope(tree) : all;

		ButtonSourceDto Make(int depth) => random.Next(depth == 0 ? 6 : 11) switch
		{
			< 4 when depth < 4 => new GroupSourceDto { Of = (CombinationKind)random.Next(4), Parts = [..Enumerable.Range(0, random.Next(0, 4)).Select(_ => Make(depth + 1))] },
			4 => new NotSourceDto { Source = Make(depth + 1) },
			5 when axes[random.Next(axes.Length)] is var axis => new CompareSourceDto { Value = (AxisSourceDto)axis.Source, Sign = (CompareSign)random.Next(4), Number = Math.Round(axis.Range!.Value.Low + random.NextDouble() * (1.0 - axis.Range.Value.Low), random.Next(7)) },
			6 when random.Next(axes.Length) is var one => new CompareSourceDto { Value = (AxisSourceDto)axes[one].Source, Sign = (CompareSign)random.Next(4), Other = (AxisSourceDto)axes[(one + 1) % axes.Length].Source },
			7 when random.Next(axes.Length) is var one => new RangeSourceDto { Value = (AxisSourceDto)axes[one].Source, Lower = new() { Number = Math.Round(random.NextDouble() / 2.0, 3), IsIncluded = random.Next(2) == 0 }, Upper = new() { Number = Math.Round(0.6 + random.NextDouble() / 3.0, 3), IsIncluded = random.Next(2) == 0 } },
			8 when random.Next(axes.Length) is var one => new RangeSourceDto { Value = (AxisSourceDto)axes[one].Source, Lower = new() { Other = (AxisSourceDto)axes[(one + 1) % axes.Length].Source, IsIncluded = random.Next(2) == 0 }, Upper = new() { Number = 0.5, IsIncluded = random.Next(2) == 0 } },
			_ => (ButtonSourceDto)buttons[random.Next(buttons.Length)].Source,
		};
	}

	[Theory]
	[InlineData("0.5 |", FormulaPlace.Sign, null)]
	[InlineData("[Pinky] and 0.5 |", FormulaPlace.Sign, null)]
	[InlineData("[Pinky] 0.5 |", FormulaPlace.Nothing, null)]
	[InlineData("[Twist] > 0 or 0.5 < |", FormulaPlace.Beside, null)]
	[InlineData("0.5 < [Twist] |", FormulaPlace.Join, CompareSign.Less)]
	[InlineData("0.5 >= [Twist] |", FormulaPlace.Join, CompareSign.GreaterOrEqual)]
	[InlineData("[Seesaw] < [Twist] |", FormulaPlace.Join, CompareSign.Less)]
	[InlineData("0 < [Twist] < 0.5 |", FormulaPlace.Join, null)]
	[InlineData("0 < [Twist] < [Seesaw] |", FormulaPlace.Join, null)]
	public void AtTheCaret_ARangeCanGoOn(string text, FormulaPlace place, CompareSign? sign)
	{
		var caret = Formula.Parse(text.Replace("|", ""), Scope()).At(text.IndexOf('|'));
		Assert.Equal((place, sign, null), (caret.Place, caret.Range, caret.Axis));
	}

	[Fact]
	public void AtTheSecondSign_TheAxisInTheMiddleIsKnown()
	{
		Assert.Equal("Twist", Formula.Parse("0 < [Twist] < ", Scope()).At(14).Axis?.Label);
		Assert.Equal("Twist", Formula.Parse("[Seesaw] < [Twist] < ", Scope()).At(21).Axis?.Label);
	}

	[Theory]
	[InlineData("|", FormulaPlace.Value, "")]
	[InlineData("pin|", FormulaPlace.Value, "pin")]
	[InlineData("LeftStick.pin|", FormulaPlace.Value, "LeftStick.pin")]
	[InlineData("[Gear d|", FormulaPlace.Value, "Gear d")]
	[InlineData("[Pinky] |", FormulaPlace.Join, "")]
	[InlineData("[Pinky] a|", FormulaPlace.Join, "a")]
	[InlineData("[Pinky] and |", FormulaPlace.Value, "")]
	[InlineData("[Pinky] and (|", FormulaPlace.Value, "")]
	[InlineData("([Pinky]) |", FormulaPlace.Join, "")]
	[InlineData("[Twist] |", FormulaPlace.Sign, "")]
	[InlineData("[Twist] > |", FormulaPlace.Beside, "")]
	[InlineData("[Twist] > se|", FormulaPlace.Beside, "se")]
	[InlineData("[Twist] > 0.5 |", FormulaPlace.Join, "")]
	[InlineData("[Twist] > [Seesaw] |", FormulaPlace.Join, "")]
	[InlineData("not |", FormulaPlace.Value, "")]
	[InlineData("pin| and [Trigger]", FormulaPlace.Value, "pin")]
	public void AtTheCaret_WhatFitsIsKnown(string text, FormulaPlace place, string typed)
	{
		var caret = Formula.Parse(text.Replace("|", ""), Scope()).At(text.IndexOf('|'));
		Assert.Equal((place, typed), (caret.Place, caret.Typed));
		Assert.Equal(place is FormulaPlace.Sign or FormulaPlace.Beside ? "Twist" : null, caret.Axis?.Label);
	}
}
