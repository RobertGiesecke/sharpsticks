using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

public class NameCutsTests
{
	[Theory]
	[InlineData("ThumbStickHorizontal", "ThumbStickVertical", 80, "…Horizontal", "…Vertical")]
	[InlineData("ThumbStickHorizontal", "ThumbStickVertical", 110, "…StickHorizontal", "…StickVertical")]
	[InlineData("Thumb horizontal", "Thumb vertical", 85, "…horizontal", "…vertical")]
	[InlineData("weapon_group_one", "weapon_group_two", 50, "…one", "…two")]
	[InlineData("SwitchToWeaponGroup3", "SwitchToWeaponGroup4", 70, "…Group3", "…Group4")]
	[InlineData("SwitchToWeaponGroup3", "SwitchToWeaponGroup4", 50, "…3", "…4")]
	[InlineData("SwitchToWeaponGroup3", "SwitchToWeaponGroup4", 200, "SwitchToWeaponGroup3", "SwitchToWeaponGroup4")]
	[InlineData("CounterMeasureHatEast", "CounterMeasureHatEnd", 50, "…East", "…End")]
	[InlineData("MainHUDLeft", "MainHUDRight", 75, "…HUDLeft", "…HUDRight")]
	public void The_end_stays_from_a_word_on(string one, string other, double room, string shownOne, string shownOther)
	{
		var cuts = Of(one, other);

		Assert.Equal((shownOne, shownOther), (Shown(cuts, one, room), Shown(cuts, other, room)));
	}

	[Fact]
	public void Where_no_word_tells_a_name_apart_as_many_letters_as_fit_do()
	{
		var cuts = Of("GimbalHorizontalFine", "GimbalVerticalFine", "GimbalHorizontal", "GimbalVertical");

		Assert.Equal("…HorizontalFine", Shown(cuts, "GimbalHorizontalFine", 115));
		Assert.Equal("…izontalFine", Shown(cuts, "GimbalHorizontalFine", 78));
		Assert.Equal("…VerticalFine", Shown(cuts, "GimbalVerticalFine", 100));
		Assert.Equal("…erticalFine", Shown(cuts, "GimbalVerticalFine", 78));
	}

	[Fact]
	public void A_name_that_goes_on_leaves_out_the_other_one()
	{
		var cuts = Of("Wheel press", "Wheel press harder", "Wheel press longer");

		Assert.Equal(("…harder", "…longer"), (Shown(cuts, "Wheel press harder", 70), Shown(cuts, "Wheel press longer", 70)));
		Assert.Null(cuts["Wheel press"]);
	}

	[Fact]
	public void The_beginning_stays_while_the_word_that_differs_is_whole()
	{
		var cuts = Of("Hold to talk to the others", "Hold for landing", "Hold for gimbals");

		Assert.Equal("Hold to talk to th…", Shown(cuts, "Hold to talk to the others", TextWidth.Of("Hold to talk to th") + Dots + 1.0));
		Assert.Equal("Hold to…", Shown(cuts, "Hold to talk to the others", cuts["Hold to talk to the others"]!.Tells));
		Assert.Equal("…landing", Shown(cuts, "Hold for landing", 70));
	}

	/// <summary>Not only a digit, and nothing that another name shows too.</summary>
	[Theory]
	[InlineData("SwitchToWeaponGroup1", "SwitchToWeaponGroup2", "…Group1")]
	[InlineData("Hold to talk to the others", "Hold for landing", "…others")]
	[InlineData("ThumbStickHorizontal", "ThumbStickVertical", "…Horizontal")]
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
		var cuts = Of("ThumbStickHorizontal", "ThumbStickVertical", "Trigger", "LeftToeBrake", "RightToeBrake", "ZoomIn", "");

		Assert.NotNull(cuts["ThumbStickHorizontal"]);
		Assert.NotNull(cuts["ThumbStickVertical"]);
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
		string[] names = ["CounterMeasureHatHorizontal", "CounterMeasureHatVertical"];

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
