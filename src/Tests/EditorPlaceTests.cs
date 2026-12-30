using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Addresses of places, the names of actions in the search, and how the lists share their width.</summary>
public sealed class EditorPlaceTests
{
	public static TheoryData<Place, string> Places => new()
	{
		{ new() { Profile = "p-1" }, "profile=p-1" },
		{ new() { Profile = "p-1", Mode = "m1", Route = "r7" }, "profile=p-1&mode=m1&route=r7" },
		{ new() { Profile = "p-1", Route = "r7", Stage = "precision" }, "profile=p-1&route=r7&stage=precision" },
		{ new() { Profile = "p-1", Branch = "b2", Tab = EditorTab.Inputs, Group = "device/leftStick", Origin = "Button 5" }, "profile=p-1&branch=b2&tab=inputs&group=device/leftStick&origin=Button+5" },
		{ new() { Profile = "p-1", Tab = EditorTab.Outputs, Group = "keyboard", Origin = "+&=#ä" }, "profile=p-1&tab=outputs&group=keyboard&origin=%2B%26%3D%23%C3%A4" },
		{ new() { Profile = "p-1", Tab = EditorTab.Devices, Device = "output/main" }, "profile=p-1&tab=devices&device=output/main" },
		{ new() { Profile = "p-1", Tab = EditorTab.Profile, Version = "0003" }, "profile=p-1&tab=profile&version=0003" },
		{ new() { Profile = "p-1", Tab = EditorTab.Profile, Extension = "Hunternet.Extensions" }, "profile=p-1&tab=profile&extension=Hunternet.Extensions" },
	};

	[Theory, MemberData(nameof(Places))]
	public void An_address_leads_to_the_place_it_was_made_from(Place place, string address)
	{
		Assert.Equal(address, PlaceUrl.Of(place));
		Assert.Equal((place, null), PlaceUrl.Read("#" + address));
	}

	[Fact]
	public void An_address_has_only_what_its_tab_shows()
	{
		var place = new Place { Profile = "p", Tab = EditorTab.Devices, Route = "r", Group = "g", Origin = "o", Device = "d" };
		Assert.Equal("profile=p&tab=devices&device=d", PlaceUrl.Of(place));
	}

	[Fact]
	public void The_token_and_the_place_share_the_address()
	{
		var (place, token) = PlaceUrl.Read("#token=abc&profile=p&route=r");
		Assert.Equal("abc", token);
		Assert.Equal(new() { Profile = "p", Route = "r" }, place);
		Assert.DoesNotContain("abc", PlaceUrl.Of(place!));
		Assert.Equal((null, "abc"), PlaceUrl.Read("#token=abc"));
	}

	[Theory]
	[InlineData("")]
	[InlineData("#")]
	[InlineData("#profile=")]
	[InlineData("#nonsense")]
	[InlineData("#=x&&&")]
	public void Anything_else_is_no_place(string address) => Assert.Equal((null, null), PlaceUrl.Read(address));

	[Theory]
	[InlineData("holdForZoom")]
	[InlineData("99")]
	public void An_unknown_tab_is_the_first_one(string tab) => Assert.Equal(EditorTab.Routes, PlaceUrl.Read($"#profile=p&tab={tab}").Place!.Tab);

	[Theory]
	[InlineData("Undo the last change (Ctrl+Z)", "Ctrl+Z")]
	[InlineData("Redo (Ctrl+Y or Ctrl+Shift+Z)", "Ctrl+Y")]
	[InlineData("Back to Roll, Main (Alt+Left or mouse back button)", "Alt+Left")]
	[InlineData("Find anything. (Shift twice or Ctrl+K)", "Shift Shift")]
	[InlineData("Choose an input and an output. (Insert)", "Insert")]
	[InlineData("Everything (Alt+1)", "Alt+1")]
	[InlineData("Not found (last seen today)", null)]
	[InlineData("Nothing to go back to", null)]
	[InlineData(null, null)]
	public void The_shortcut_comes_from_the_tooltip(string? tooltip, string? keys) => Assert.Equal(keys, ActionNames.KeysOf(tooltip));

	[Fact]
	public void Controls_without_a_name_of_their_own_are_called_after_their_label()
	{
		Assert.Equal("Edit deadzone", ActionNames.Edit("Deadzone"));
		Assert.Equal("Edit ID", ActionNames.Edit("ID"));
		Assert.Equal("Choose modifier…", ActionNames.Choose("Modifier"));
		Assert.Equal("Set axis range to Signed", ActionNames.Set("axis range", " Signed "));
		Assert.Equal("Turn on smoothing", ActionNames.Toggle("Smoothing", isOn: false));
		Assert.Equal("Turn off smoothing", ActionNames.Toggle("Smoothing", isOn: true));
	}

	[Fact]
	public void A_longer_text_needs_more_room()
	{
		Assert.Equal(0.0, TextWidth.Of(null));
		Assert.True(TextWidth.Of("BasedOnBrakeLever") > TextWidth.Of("BasedOnBrake"));
		Assert.True(TextWidth.Of("Roll", TextWidth.Small) < TextWidth.Of("Roll"));
	}

	[Fact]
	public void A_row_says_what_its_columns_need()
	{
		Assert.Equal("--n1:24;--n2:0;--n3:5;--sum:29", TextWidth.Needs(20.0, 0.0, 0.5));

		// The CSS divides by the sum.
		Assert.Equal("--n1:0;--sum:1", TextWidth.Needs(0.0));
		Assert.Equal("--w1:104fr;--m1:104px;--w2:54fr;--m2:54px;--w3:24fr;--m3:0px", TextWidth.Weights([[10.0, 50.0, 0.0], [100.0, 20.0, 0.0]]));
	}

	[Fact]
	public void Names_that_differ_in_their_last_word_keep_it()
	{
		var same = TextWidth.SameBeginnings(["Wheel press", "Wheel press harder", "Button 1", "Button 12", "Button 1", "Trigger", "Thumb horizontal"]);

		Assert.Equal("Wheel press".Length, TextWidth.KeptEnd("Wheel press harder", same));
		Assert.Equal("Button".Length, TextWidth.KeptEnd("Button 12", same));

		// These can't be taken for another one.
		Assert.Null(TextWidth.KeptEnd("Wheel press", same));
		Assert.Null(TextWidth.KeptEnd("Trigger", same));
		Assert.Null(TextWidth.KeptEnd("Thumb horizontal", same));
	}

	[Fact]
	public void Names_written_as_one_word_keep_their_end_too()
	{
		var same = TextWidth.SameBeginnings(["ThumbStick", "ThumbStickHorizontal", "ThumbStickVertical", "HatEast", "HatWest", "ZoomIn", "LeftToeBrake", "RightToeBrake"]);

		// Not all of a long word, or nothing of the beginning would be left.
		Assert.Equal("ThumbStickHor".Length, TextWidth.KeptEnd("ThumbStickHorizontal", same));
		Assert.Equal("ThumbStickV".Length, TextWidth.KeptEnd("ThumbStickVertical", same));
		Assert.Equal("Hat".Length, TextWidth.KeptEnd("HatEast", same));
		Assert.Null(TextWidth.KeptEnd("ThumbStick", same));
		Assert.Null(TextWidth.KeptEnd("ZoomIn", same));
		Assert.Null(TextWidth.KeptEnd("LeftToeBrake", same));
	}
}
