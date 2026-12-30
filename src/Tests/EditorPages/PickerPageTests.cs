using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The lines of a picker: which inputs a text finds, and what they say about it.</summary>
public sealed class PickerPageTests
{
	private static GroupPartDto Part(int button, HatDirection direction) => new() { Button = button, Hat = 1, Direction = direction };

	/// <summary>The hat of the right stick is reported as buttons too. Button 18 has a name and a route.</summary>
	private static ProfileDocument WithHat(GroupShownAs showAs = GroupShownAs.Part) => EditorProfiles.Flight with
	{
		Devices = EditorProfiles.Flight.Devices!.SetItem("right", EditorProfiles.Flight.Devices["right"] with
		{
			Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("hat", new()
			{
				Kind = DeviceGroupKind.Hat,
				ShowAs = showAs,
				Parts = ImmutableSortedDictionary<string, GroupPartDto>.Empty
					.Add("up", Part(16, HatDirection.Up)).Add("down", Part(17, HatDirection.Down)).Add("right", Part(18, HatDirection.Right)).Add("left", Part(19, HatDirection.Left)),
			}),
		}),
	};

	/// <summary>What the line of an input of the right stick says after its name, and what the device calls it, with the letters that were found in both.</summary>
	private static async Task<(string About, string? Hardware, string Found)> FindAsync(ProfileDocument profile, string name, string typed)
	{
		await using var page = await EditorPage.OpenAsync(profile);
		await page.ClickAsync("#route-add");
		await page.TypeAsync(typed);
		var row = page.All("#pick-list .pick-row").Single(row => row.All("span.nm").ToArray() is var texts && texts[0].Text == name && texts[1].Text.StartsWith("Right stick", StringComparison.Ordinal));
		return (row.All("span.nm").ElementAt(1).Text, row.All(".hw").SingleOrDefault()?.Text, string.Concat(row.All("mark").Select(static mark => mark.Text)));
	}

	[Theory]
	[InlineData("button 17", "Button 17")]
	[InlineData("b17", "Button 17")]
	[InlineData("right 17", "17Right")]
	[InlineData("right b17", "Button 17Right")]
	[InlineData("hat 1 down", "Hat 1 down")]
	[InlineData("h1 down", "Hat 1 down")]
	[InlineData("right", "Right")]
	public async Task WhatTheDeviceCallsAPart_StandsBehindItsName_AndFindsIt(string typed, string found) =>
		Assert.Equal(("Right stick", "Button 17", found), await FindAsync(WithHat(), "Hat 1 down", typed));

	[Fact]
	public async Task WithANameOfItsOwn_ItStandsBehindThePart()
	{
		Assert.Equal(("Right stick, Hat 1 rightButton 18", "Button 18", "Hat 1 right"), await FindAsync(WithHat(), "Hat east", "hat 1 right"));
		Assert.Equal(("Right stick, Hat 1 rightButton 18", "Button 18", "Button 18"), await FindAsync(WithHat(), "Hat east", "b18"));
	}

	[Fact]
	public async Task AGroupShownAsItsButtons_SaysTheDirection() =>
		Assert.Equal(("Right stick", "Hat 1 down", "Hat 1 down"), await FindAsync(WithHat(GroupShownAs.Input), "Button 17", "h1 down"));

	[Fact]
	public async Task AnInputWithoutAGroup_IsAsBefore() =>
		Assert.Equal(("Right stick", null, "Button 17"), await FindAsync(EditorProfiles.Flight, "Button 17", "b17"));

	[Fact]
	public async Task AControlWithoutANameOfItsOwn_HasOnlyItsDeviceBesideIt()
	{
		await using var page = await EditorPage.OpenAsync(EditorProfiles.WithButtons(8));
		await page.ClickAsync("#route-add");
		await page.TypeAsync("button");
		Assert.Equal("Left stick", Place("#pick-list", "Button 5"));
		Assert.Equal("Left stick, Button 2", Place("#pick-list", "Gimbal button"));

		// All of it still finds the control.
		await page.FillAsync("#picker-text", "left stick button 5");
		Assert.Equal("Button 5", page.Text("#pick-list .row.on .nm"));
		await page.FillAsync("#picker-text", "f9");
		Assert.Equal("F9 key", page.Text("#pick-list .row.on .nm"));
		Assert.Equal("Keyboard", Place("#pick-list", "F9 key"));
		await page.PressAsync("Escape");

		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("button 5");
		Assert.Equal("Left stick", Place("#search-list", "Button 5"));

		string Place(string list, string name) => page.All($"{list} .row").First(row => row.One(".nm").Text == name).One(".nm.d").Text;
	}
}