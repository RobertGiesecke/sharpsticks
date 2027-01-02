using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

public class NameCutsTests
{
	[Theory]
	[InlineData("weapon_group_one", "weapon_group_two", 50, "…one", "…two")]
	[InlineData("SwitchToWeaponGroup3", "SwitchToWeaponGroup4", 70, "…Group3", "…Group4")]
	[InlineData("SwitchToWeaponGroup3", "SwitchToWeaponGroup4", 50, "…3", "…4")]
	[InlineData("SwitchToWeaponGroup3", "SwitchToWeaponGroup4", 200, "SwitchToWeaponGroup3", "SwitchToWeaponGroup4")]
	[InlineData("CounterMeasureHatEast", "CounterMeasureHatEnd", 50, "…East", "…End")]
	[InlineData("CounterMeasureHatHorizontal", "CounterMeasureHatVertical", 80, "…Horizontal", "…HatVertical")]
	[InlineData("Mouse X", "Mouse Y", 41, "…X", "…Y")]
	[InlineData("MainHUDLeft", "MainHUDRight", 75, "…HUDLeft", "…HUDRight")]
	public void The_end_stays_from_a_word_on(string one, string other, double room, string shownOne, string shownOther)
	{
		var cuts = Of(one, other);

		Assert.Equal((shownOne, shownOther), (Shown(cuts, one, room), Shown(cuts, other, room)));
	}

	[Fact]
	public void Where_no_word_tells_a_name_apart_as_many_letters_as_fit_do()
	{
		var cuts = Of("counterweights", "counterweighty");

		Assert.Matches("^…[a-z]*ghts$", Shown(cuts, "counterweights", 60));
		Assert.Matches("^…[a-z]*ghty$", Shown(cuts, "counterweighty", 60));
	}

	/// <summary>"Thumb horiz…" says more than "…horizontal".</summary>
	[Theory]
	[InlineData("Thumb horizontal", "Thumb vertical")]
	[InlineData("ThumbStickHorizontal", "ThumbStickVertical")]
	[InlineData("GimbalHorizontalFine", "GimbalVerticalFine")]
	[InlineData("Hold to talk to the others", "Hold for landing")]
	[InlineData("Thumb", "Thumb vertical")]
	public void A_name_is_cut_at_its_end_if_that_tells_it_apart_in_about_the_same_room(string one, string other)
	{
		var cuts = Of(one, other);

		Assert.Null(cuts[one]);
		Assert.Null(cuts[other]);
	}

	[Fact]
	public void A_name_that_goes_on_leaves_out_the_other_one()
	{
		var cuts = Of("Wheel press", "Wheel press harder", "Wheel press longer");

		Assert.Equal(("…harder", "…longer"), (Shown(cuts, "Wheel press harder", 70), Shown(cuts, "Wheel press longer", 70)));
		Assert.Null(cuts["Wheel press"]);
	}

	[Fact]
	public void The_beginning_stays_while_two_letters_of_what_differs_are_seen()
	{
		var cuts = Of("Wheel press harder", "Wheel press longer");
		var tells = cuts["Wheel press harder"]!.Tells;

		Assert.Equal("Wheel press ha…", Shown(cuts, "Wheel press harder", tells));
		Assert.Equal("…press harder", Shown(cuts, "Wheel press harder", tells - 1));
	}

	/// <summary>Not only a digit, and nothing that another name shows too.</summary>
	[Theory]
	[InlineData("SwitchToWeaponGroup1", "SwitchToWeaponGroup2", "…Group1")]
	[InlineData("Wheel press harder", "Wheel press longer", "…harder")]
	[InlineData("Button 71", "Button 72", "Button 71")]
	public void The_shortest_form_still_tells_which_one_it_is(string name, string other, string shown)
	{
		var cuts = Of(name, other);

		Assert.Equal(shown, Shown(cuts, name, cuts[name]!.Shortest));
	}

	[Fact]
	public void In_the_monospace_font_every_letter_needs_the_same()
	{
		var cut = new NameCuts(["SwitchToWeaponGroup1", "SwitchToWeaponGroup2"], TextWidth.Small, isMono: true)["SwitchToWeaponGroup2"]!;

		// 20 letters, and "…Group2", with 7.2 pixels for each and one more for rounding.
		Assert.Equal((145, 52), (cut.Need, cut.Shortest));
	}

	[Fact]
	public void Only_names_that_would_look_the_same_change()
	{
		var cuts = Of("WeaponGroupNext", "WeaponGroupLast", "Trigger", "LeftToeBrake", "RightToeBrake", "ZoomIn", "");

		Assert.NotNull(cuts["WeaponGroupNext"]);
		Assert.NotNull(cuts["WeaponGroupLast"]);
		Assert.All(["Trigger", "LeftToeBrake", "RightToeBrake", "ZoomIn", ""], name => Assert.Null(cuts[name]));
	}

	[Theory]
	[InlineData("counterweights", "counterweighty")]
	[InlineData("Button 12", "Button 13")]
	public void More_room_never_shows_less(string one, string other)
	{
		var cuts = Of(one, other);

		var lengths = Enumerable.Range(40, 160).Select(room => Shown(cuts, one, room).TrimStart('…').Length).ToArray();

		Assert.Equal(lengths.Order(), lengths);
		Assert.True(lengths[0] > 0);
		Assert.Equal(one.Length, lengths[^1]);
	}

	[Fact]
	public void The_same_names_give_equal_cuts()
	{
		// Otherwise every row would be drawn again whenever the profile changes.
		string[] names = ["CounterMeasureHatEast", "CounterMeasureHatEnd"];

		Assert.Equal(Of(names)[names[0]], Of(names)[names[0]]);
		Assert.NotEqual(Of(names)[names[0]], Of(names)[names[1]]);
	}

	// "…" in the font of the page.
	private const double Dots = 0.876 * TextWidth.Plain;

	private static NameCuts Of(params string[] names) => new(names, TextWidth.Plain);

	/// <summary>What names.css makes of it.</summary>
	private static string Shown(NameCuts cuts, string name, double room)
	{
		var cut = cuts[name]!;
		if (room >= cut.Need)
		{
			return name;
		}

		if (room >= cut.Tells)
		{
			return $"{name[..Enumerable.Range(1, name.Length).Last(length => TextWidth.Of(name[..length]) + Dots <= room)].TrimEnd()}…";
		}

		var start = cut.Parts.Where(part => part.Room <= room).Select(static part => part.Start).DefaultIfEmpty(cut.Parts[^1].Start).First();
		return $"…{name[start..]}";
	}
}
