using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The way from an input to the control that it is a part of.</summary>
public sealed class InputGroupPageTests
{
	private static async Task<EditorPage> OpenAsync(string input)
	{
		var page = await EditorPage.OpenAsync(EditorProfiles.Flight);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All(".ctl-devices button").Single(static button => button.Text == "Right stick"));
		await page.ClickAsync(page.All(".row.ctl").Single(row => row["data-control"] == input));
		return page;
	}

	private static async Task<string[]> PartsAsync(EditorPage page)
	{
		await page.ClickAsync("#input-join");
		return [..page.All("#pick-list .pick-row").Select(static row => row.All("span.nm").First().Text)];
	}

	[Fact]
	public async Task AnAxis_CanOnlyBePartOfAStick_AndTheButtonSaysSo()
	{
		await using var page = await OpenAsync("Rx");

		var join = page.One("#input-join");
		Assert.Equal(("Part of a stick…", "control-group"), (join.Text, join["data-menu"]));
		Assert.Equal("Say that this axis is one direction of a stick, or its twist.", join["title"]);
		Assert.Equal(["New stick, X", "New stick, Y", "New stick, twist"], await PartsAsync(page));
	}

	[Fact]
	public async Task AButton_CanBePartOfAnyKind()
	{
		await using var page = await OpenAsync("Button 1");

		Assert.Equal("Part of a hat, trigger or wheel…", page.Text("#input-join"));
		var parts = await PartsAsync(page);
		Assert.All(Enum.GetValues<DeviceGroupKind>(), kind => Assert.Contains(parts, part => part.StartsWith($"New {GroupParts.KindName(kind).ToLowerInvariant()}, ", StringComparison.Ordinal)));
		Assert.True(Array.IndexOf(parts, "New stick, press") > Array.IndexOf(parts, "New hat switch, up right"));
	}
}
