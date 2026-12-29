using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The app answers late. What the user does until then must be neither lost nor taken back, also not for undo.</summary>
public sealed class SlowAnswersTests
{
	private static readonly string[] _Before = ["Left stick", "Right stick", "Pedals"];

	/// <param name="type">The request whose first answer waits, see <see cref="EditorHost.Holds"/>.</param>
	/// <param name="hasLibrary">The devices are in the library, whose file is saved first.</param>
	/// <param name="hasErrors">The profile stays a draft.</param>
	[Theory]
	[MemberData(nameof(Cases))]
	public async Task WhatIsEditedWhileASaveIsUnderWay_IsNotLost(string type, bool hasLibrary, bool hasErrors)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		var host = page.Host;
		host.Holds = type;
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => host.Held == 1);
		await RenameAsync(page, "right", "Two");
		await page.PassAsync(3000);
		await RenameAsync(page, "pedals", "Three");
		Assert.Equal(["One", "Two", "Three"], Names(page));

		host.LetGo();
		await page.PassAsync(3000);
		Assert.Equal(["One", "Two", "Three"], Names(page));
		await page.UntilAsync(() => page.Host.Held == 0);

		// Undo takes them back one by one, and redo brings them again.
		await page.PressAsync("Ctrl+z");
		Assert.Equal(["One", "Two", "Pedals"], Names(page));
		await page.PressAsync("Ctrl+z");
		Assert.Equal(["One", "Right stick", "Pedals"], Names(page));
		await page.PressAsync("Ctrl+z");
		Assert.Equal(_Before, Names(page));
		await page.PressAsync("Ctrl+y", "Ctrl+y", "Ctrl+y");
		Assert.Equal(["One", "Two", "Three"], Names(page));

		// The app has them too.
		await page.PassAsync(3000);
		await page.ReloadAsync();
		await page.ClickAsync("#tab-devices");
		Assert.Equal(["One", "Two", "Three"], Names(page));
	}

	public static TheoryData<string, bool, bool> Cases => new()
	{
		{ "draft.", false, false }, { "draft.", false, true }, { "draft.", true, false }, { "draft.", true, true }, { "deviceFile.save", true, false }, { "deviceFile.save", true, true },
	};

	/// <summary>Back to what the app had before, so that nothing seems to be left to save.</summary>
	[Theory]
	[MemberData(nameof(Cases))]
	public async Task AnEditThatIsTakenBackWhileItIsSaved_IsTakenBackInTheAppToo(string type, bool hasLibrary, bool hasErrors)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		page.Host.Holds = type;
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => page.Host.Held == 1);
		await page.PressAsync("Ctrl+z");
		Assert.Equal(_Before, Names(page));
		await LetGoAndReloadAsync(page);
		Assert.Equal(_Before, Names(page));
	}

	[Theory]
	[MemberData(nameof(Cases))]
	public async Task TheOldNameTypedAgain_IsSavedToo(string type, bool hasLibrary, bool hasErrors)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		page.Host.Holds = type;
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => page.Host.Held == 1);
		await RenameAsync(page, "left", "Left stick");
		await LetGoAndReloadAsync(page);
		Assert.Equal(_Before, Names(page));
	}

	/// <summary>The same with redo: what is being saved is the state before.</summary>
	[Theory]
	[MemberData(nameof(Cases))]
	public async Task ARedoWhileTheUndoIsSaved_IsSavedToo(string type, bool hasLibrary, bool hasErrors)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		await RenameAsync(page, "left", "One");
		await page.PassAsync(3000);
		page.Host.Holds = type;
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Host.Held == 1);
		await page.PressAsync("Ctrl+y");
		await LetGoAndReloadAsync(page);
		Assert.Equal(["One", "Right stick", "Pedals"], Names(page));
	}

	[Theory]
	[MemberData(nameof(Cases))]
	public async Task AnEditInTheMomentOfTheAnswer_IsNotLost(string type, bool hasLibrary, bool hasErrors)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		page.Host.Holds = type;
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => page.Host.Held == 1);
		await page.ClickAsync("[data-device='device/right']");
		await page.FillAsync("#device-name", "Two");

		// The answer comes while the field still has the focus, and once more right before an edit.
		page.Host.LetGo(hasLibrary ? "deviceFile.save" : type);
		await page.PressAsync("Tab");
		await page.UntilAsync(() => page.Host.Held == 1);
		page.Host.LetGo();
		await RenameAsync(page, "pedals", "Three");
		await LetGoAndReloadAsync(page);
		Assert.Equal(["One", "Two", "Three"], Names(page));
	}

	/// <summary>The file has the number already, and the page doesn't know that yet.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ARangeChosenBeforeTheAnswer_IsKept(bool isLeft)
	{
		await using var page = await OpenAsync("draft.", false, false);
		await page.ClickAsync("[data-device='device/left']");
		const string range = "[data-axis=Slider1] [data-rest=range]";
		const string at = "[data-axis=Slider1] [data-rest=at]";
		await page.ChooseAsync(range, "Signed, −1 to 1");
		await page.ChooseAsync(at, "Other…");
		await page.PassAsync(3000);
		page.Host.Holds = "draft.";
		await page.FillAsync("[data-axis=Slider1] input", "-0.8");
		if (isLeft)
		{
			await page.PressAsync("Tab");
		}

		await page.UntilAsync(() => page.Host.Held == 1);
		Assert.Equal(-0.8, page.Host.Stored("flight").Devices!["left"].Axes!["slider1"].Neutral!.Value);
		await page.ChooseAsync(range, "Not set, −1 to 1");
		Assert.False(page.Has(at));
		page.Host.LetGo();
		await page.PassAsync(3000);
		Assert.False(page.Has(at));
		Assert.Null(page.Host.Stored("flight").Devices!["left"].Axes!["slider1"].Neutral);
	}

	private static async Task LetGoAndReloadAsync(EditorPage page)
	{
		page.Host.LetGo();
		await page.PassAsync(4000);
		await page.ReloadAsync();
		await page.ClickAsync("#tab-devices");
	}

	private static async Task<EditorPage> OpenAsync(string type, bool hasLibrary, bool hasErrors)
	{
		var flight = hasErrors
			? EditorProfiles.Change("Flight", more: """{ "kind": "button", "id": "nowhere", "layer": "main", "source": { "kind": "button", "device": "gone", "button": 1 }, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }""")
			: EditorProfiles.Flight;
		var host = new EditorHost(hasLibrary
			? flight with { DeviceFile = DeviceLibrary.FileName, Devices = flight.Devices!.ToImmutableSortedDictionary(static device => device.Key, static _ => new DeviceDto()) }
			: flight);
		var page = await EditorPage.OpenAsync(hasLibrary ? host.WithLibrary(flight.Devices!) : host);
		await page.ClickAsync("#tab-devices");
		if (type == "draft." && hasLibrary)
		{
			// A device of the profile itself, or only the library would be saved.
			await page.ClickAsync("[data-device='device/left']");
			await page.ChooseAsync("#device-source", "Only in this profile");
			await page.PassAsync(3000);
		}

		return page;
	}

	private static async Task RenameAsync(EditorPage page, string alias, string name)
	{
		await page.ClickAsync($"[data-device='device/{alias}']");
		await page.EnterAsync("#device-name", name);
	}

	private static string[] Names(EditorPage page) =>
		[..((string[])["left", "right", "pedals"]).Select(alias => page.One($"[data-device='device/{alias}']").All(".nm").ElementAt(1).Text)];
}