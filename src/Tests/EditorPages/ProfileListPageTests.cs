using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The window behind the name of the open profile: finding one with the keys, making one, and copying the open one. That Tab stays inside needs a browser.</summary>
public sealed class ProfileListPageTests
{
	private static string On(EditorPage page) => page.One("#picker-list .row.on .nm").Text;
	private static string[] Rows(EditorPage page) => [..page.All("#picker-list .row").Select(static row => row.One(".nm").Text)];

	private static async Task<string> MakeAsync(EditorPage page, string name)
	{
		await page.ClickAsync("#profile");
		await page.FillAsync("#picker-input", name);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Text("#profile") == name);
		return page.One("#profile")["data-profile"]!;
	}

	[Fact]
	public async Task TheArrows_GoAround_AndLettersFindAProfile()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight, Change("In The Black")));
		await page.ClickAsync("#profile");
		Assert.Equal("picker-input", page.FocusedId);
		var first = On(page);

		await page.PressAsync("ArrowUp");
		Assert.Equal("Settings", On(page));
		await page.PressAsync("ArrowDown");
		Assert.Equal(first, On(page));

		// The letters only have to be there in this order.
		await page.TypeAsync("itblk");
		Assert.Equal("In The Black", On(page));
		await page.PressAsync("Escape");
		Assert.False(page.Has("#profile-picker"));
		Assert.Equal("profile", page.FocusedId);
	}

	[Fact]
	public async Task ANewProfile_HasTheDevices_AndNeitherRoutesNorNamesOfOutputs()
	{
		var paused = ImmutableSortedDictionary<string, PausedAxisDto>.Empty.Add("z", new() { Output = BlockedAxisBehavior.Keep });
		await using var page = await EditorPage.OpenAsync(Flight with
		{
			Outputs = Flight.Outputs!.ToImmutableSortedDictionary(static output => output.Key, output => output.Value with { WhilePaused = paused }),
		});

		var id = await MakeAsync(page, "../../CON");

		var made = page.Host.Stored(id);
		Assert.NotEqual("flight", id);
		Assert.Equal(("../../CON", true), (made.Name, made.Routes is null or { IsEmpty: true }));
		Assert.Equal(Flight.Devices!.Keys, made.Devices!.Keys);
		Assert.Equal(Flight.Devices!["left"].Buttons?.Count, made.Devices["left"].Buttons?.Count);
		// What the outputs are called is about the other game.
		Assert.Equal(Flight.Outputs!.Select(static output => (output.Key, output.Value.DeviceId, output.Value.Name, output.Value.ButtonCount)),
			made.Outputs!.Select(static output => (output.Key, output.Value.DeviceId, output.Value.Name, output.Value.ButtonCount)));
		Assert.All(made.Outputs!.Values, static output => Assert.Equal((null, null, null), (output.AxisNames, output.ButtonNames, output.WhilePaused)));
		Assert.NotNull(page.Host.Stored("flight").Outputs!["vjoy"].AxisNames);
		Assert.True(page.One("#tab-routes").HasClass("on"));
	}

	[Fact]
	public async Task WithoutAName_OneIsProposed()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("#picker-list .row").Single(static row => row.One(".nm").Text == "New profile"));
		Assert.Equal(["Keep the name “New profile”"], Rows(page));

		await page.TypeAsync("Night");
		Assert.Equal(["Save as “Night”"], Rows(page));
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Text("#profile") == "Night");
	}

	[Fact]
	public async Task ACopy_HasWhatThePageShows_AndTheOriginalKeepsItsUndo()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#tab-profile");
		await page.EnterAsync("#pf-name", "Changed");

		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("#picker-list .row").Single(static row => row.One(".nm").Text == "Copy of Changed"));
		Assert.Equal(["Keep the name “Changed copy”"], Rows(page));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Text("#profile") == "Changed copy");
		var copy = page.Host.Stored(page.One("#profile")["data-profile"]!);
		Assert.NotEqual("flight", copy.Id);
		Assert.Equal(Flight.Routes!.Value.Length, copy.Routes!.Value.Length);

		await page.OpenProfileAsync("Changed");
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Host.Stored("flight").Name == "Flight");
	}
}