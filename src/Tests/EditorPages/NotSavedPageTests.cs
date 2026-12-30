using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Whatever the reason is that the app doesn't save what is edited, the header says so, and the page goes on trying.</summary>
public sealed class NotSavedPageTests
{
	private const string NotConfirmed = "SharpSticks has not confirmed the last changes.";

	/// <param name="hasDone">The app has saved it and only doesn't say so.</param>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AnAppThatNeverAnswers(bool hasDone)
	{
		await using var page = await OpenAsync(EditorProfiles.Flight);
		page.Host.Instead = (request, handle) =>
		{
			if (!TypeOf(request).StartsWith("draft.", StringComparison.Ordinal))
			{
				return handle();
			}

			if (hasDone)
			{
				handle();
			}

			return null;
		};
		await RenameAsync(page, "One");
		await WaitAsync(page, 4.5);
		Assert.False(page.Has("#not-saved"));
		Assert.False(page.AsksBeforeLeaving);
		await WaitAsync(page, 1);
		Assert.Equal(("Not saved", NotConfirmed), (page.Text("#not-saved"), page.One("#not-saved")["title"]));
		Assert.True(page.AsksBeforeLeaving);

		page.Host.Instead = null;
		await page.UntilAsync(() => !page.Has("#not-saved"));
		Assert.Equal("One", Stored(page));
		Assert.False(page.AsksBeforeLeaving);
		await EditsAreSavedAsync(page);
	}

	[Fact]
	public async Task AnAppThatAlwaysSaysThatItHasANewerState()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight);
		page.Host.Instead = (request, handle) => TypeOf(request) == "draft.save" ? Error(request, "draft.stale", "The profile was changed in another window just now.") : handle();
		await RenameAsync(page, "One");
		await WaitAsync(page, 4.5);
		Assert.False(page.Has("#not-saved"));
		await WaitAsync(page, 1);
		Assert.Equal(NotConfirmed, page.One("#not-saved")["title"]);

		page.Host.Instead = null;
		await page.UntilAsync(() => !page.Has("#not-saved"));
		Assert.Equal("One", Stored(page));
		await EditsAreSavedAsync(page);
	}

	/// <summary>The page doesn't understand the answer. It asks for the state then, which has the edit.</summary>
	[Fact]
	public async Task AnAnswerWithoutASerial_IsMadeUpFor()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight);
		page.Host.Instead = (request, handle) => TypeOf(request) == "draft.save" ? Without("serial", handle()) : handle();
		await RenameAsync(page, "One");
		for (var turn = 0; turn < 40; turn++)
		{
			await page.PassAsync(250);
			Assert.False(page.Has("#not-saved"));
		}

		await RenameAsync(page, "Two");
		await page.UntilAsync(() => Stored(page) == "Two");
		await WaitAsync(page, 10);
		Assert.Equal("Two", Stored(page));
		Assert.False(page.Has("#not-saved"));
		Assert.False(page.Has("#conflict-show"));
	}

	[Fact]
	public async Task NoAnswerHasASerial()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight);
		page.Host.Instead = (_, handle) => Without("serial", handle());
		await RenameAsync(page, "One");
		await WaitAsync(page, 5.5);
		Assert.Equal(NotConfirmed, page.One("#not-saved")["title"]);

		page.Host.Instead = null;
		await page.UntilAsync(() => !page.Has("#not-saved"));
		await EditsAreSavedAsync(page);
	}

	/// <summary>The app has applied it, and the page finds that out by itself.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ApplyWithoutAnAnswerThatThePageUnderstands(bool isLost)
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(EditorProfiles.Flight) { IsRunning = true });
		await page.ClickAsync("#tab-devices");
		await RenameAsync(page, "One");
		await page.UntilAsync(() => page.Host.Store.ReadDraft("flight", "main") is not null);
		if (isLost)
		{
			page.Host.Holds = "profile.apply";
			await page.ClickAsync("#apply");
			await page.UntilAsync(() => page.Host.Held == 1);
			page.Host.Holds = null;
			page.Host.Lose();
		}
		else
		{
			page.Host.Instead = (request, handle) => TypeOf(request) == "profile.apply" ? Without("serial", handle()) : handle();
			await page.ClickAsync("#apply");
			page.Host.Instead = null;
		}

		await page.UntilAsync(() => page.Host.HasPage && page.Text("#apply") == "Applied");
		Assert.Equal("One", Stored(page));
		await RenameAsync(page, "Two");
		await page.UntilAsync(() => page.Text("#apply") == "Apply 1" && page.Host.Store.ReadDraft("flight", "main")?.Contains("Two", StringComparison.Ordinal) == true);
		await WaitAsync(page, 6);
		Assert.False(page.Has("#not-saved"));
		Assert.False(page.Has("#conflict-show"));
	}

	[Theory]
	[InlineData("draft.", false)]
	[InlineData("deviceFile.save", true)]
	public async Task AnAnswerAfterTwoSeconds_NeedsNoWords(string type, bool hasLibrary)
	{
		await using var page = await OpenAsync(EditorProfiles.Flight, hasLibrary);
		for (var edit = 1; edit <= 3; edit++)
		{
			page.Host.Holds = type;
			await RenameAsync(page, $"Name {edit}");
			await page.UntilAsync(() => page.Host.Held == 1);
			for (var turn = 0; turn < 8; turn++)
			{
				await page.PassAsync(250);
				Assert.False(page.Has("#not-saved"));
			}

			page.Host.LetGo();
			await page.PassAsync(250);
			Assert.False(page.Has("#not-saved"));
		}
	}

	/// <summary>The page gives up waiting, asks for the state and finds its own save there. The answer that comes later counts for nothing.</summary>
	[Fact]
	public async Task AnAnswerThatComesAfterAll_SetsNoOldState()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight);
		page.Host.Holds = "draft.";
		await RenameAsync(page, "One");
		await page.UntilAsync(() => page.Host.Held == 1);
		await WaitAsync(page, 5.5);
		Assert.Equal(NotConfirmed, page.One("#not-saved")["title"]);
		page.Host.Holds = null;
		await page.UntilAsync(() => !page.Has("#not-saved"));
		await RenameAsync(page, "Two");
		await page.UntilAsync(() => Stored(page) == "Two");

		page.Host.LetGo();
		await WaitAsync(page, 3);
		await EditsAreSavedAsync(page);
	}

	/// <summary>
	/// It takes half a minute to write the file, and everything else that the app is asked waits for that. Then nothing is saved
	/// twice.
	/// </summary>
	[Fact]
	public async Task AnAppThatIsOnlySlow_IsSentTheEditOnce()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight);
		var saves = 0;
		page.Host.Instead = (request, handle) =>
		{
			saves += TypeOf(request).StartsWith("draft.", StringComparison.Ordinal) ? 1 : 0;
			return handle();
		};
		page.Host.Holds = string.Empty;
		await RenameAsync(page, "One");
		await WaitAsync(page, 30);
		Assert.True(page.Has("#not-saved"));
		page.Host.LetGo();
		await page.UntilAsync(() => !page.Has("#not-saved"));
		await WaitAsync(page, 10);
		Assert.Equal(("One", 1), (Stored(page), saves));
		await EditsAreSavedAsync(page);
	}

	/// <summary>"deviceFile: …" is a place in the profile's file, which means nothing here.</summary>
	[Fact]
	public async Task TheReason_NamesNoPlaceInAFile()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight, hasLibrary: true);

		// The new text is written beside the file first, and nothing can be written there.
		var obstacle = Directory.CreateDirectory(Path.Combine(page.Host.Folder, DeviceLibrary.FileName + ".new"));
		await RenameAsync(page, "One");
		await page.UntilAsync(() => page.Has("#not-saved"));
		var reason = page.One("#not-saved")["title"]!;
		Assert.StartsWith("The device settings can’t be saved to library.devices.json: ", reason, StringComparison.Ordinal);
		Assert.DoesNotContain("deviceFile", reason, StringComparison.Ordinal);

		obstacle.Delete();
		await page.UntilAsync(() => !page.Has("#not-saved"));
		Assert.Equal("One", page.Host.Library["left"].Name);
	}

	/// <summary>With so slow an app there is always something under way. The oldest edit that isn't confirmed is never that old.</summary>
	[Fact]
	public async Task EditsWithoutAPause_AreNoOldOnes()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight);
		for (var edit = 1; edit <= 20; edit++)
		{
			page.Host.LetGo("draft.");
			await RenameAsync(page, $"Name {edit}");
			for (var turn = 0; turn < 6; turn++)
			{
				await page.PassAsync(250);
				Assert.False(page.Has("#not-saved"));
			}
		}
	}

	[Fact]
	public async Task ARefusal_IsSaidAtOnce_AndTriedAgainWithGrowingGaps()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight);
		var tries = 0;
		page.Host.Instead = (request, handle) =>
		{
			if (TypeOf(request) != "draft.save")
			{
				return handle();
			}

			tries++;
			return Error(request, "profile.readOnly", "The file is read-only.");
		};
		await RenameAsync(page, "One");
		await WaitAsync(page, 1.5);
		const string reason = "Your changes can’t be saved: The file is read-only.";
		Assert.Equal(reason, page.One("#not-saved")["title"]);
		Assert.Equal(1, tries);
		Assert.False(page.Has("[data-about=notSaved]"));

		await WaitAsync(page, 28);
		Assert.Equal(4, tries);
		await WaitAsync(page, 90);
		Assert.InRange(tries, 6, 8);

		// The reason is among the notices, for the keyboard too, and a second click takes it away.
		await page.ClickAsync("#not-saved");
		Assert.Equal(reason, page.Text("[data-about=notSaved] .toast-text"));
		await page.ClickAsync("#not-saved");
		Assert.False(page.Has("[data-about=notSaved]"));
		await page.ClickAsync("#not-saved");

		page.Host.Instead = null;
		await page.ClickAsync("[data-about=notSaved] .toast-actions .b");
		Assert.Equal("One", Stored(page));
		Assert.False(page.Has("#not-saved"));
		Assert.False(page.Has("[data-about=notSaved]"));
		Assert.False(page.AsksBeforeLeaving);
		await EditsAreSavedAsync(page);
	}

	[Fact]
	public async Task ARefusalOfTheLibrary_SaysWhichFile()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight, hasLibrary: true);
		page.Host.Instead = (request, handle) => TypeOf(request) == "deviceFile.save" ? Error(request, "deviceFile.invalid", "The file is read-only.") : handle();
		await RenameAsync(page, "One");
		await WaitAsync(page, 1.5);
		Assert.Equal("The device settings can’t be saved to library.devices.json: The file is read-only.", page.One("#not-saved")["title"]);

		// Taken back, nothing is left to save.
		await page.PressAsync("Ctrl+z");
		await WaitAsync(page, 0.5);
		Assert.False(page.Has("#not-saved"));
		Assert.False(page.AsksBeforeLeaving);
	}

	/// <summary>The app has the edits as a draft. Only the errors keep them from the profile, which "1 to fix" says.</summary>
	[Fact]
	public async Task ADraftWithErrors_IsSaved()
	{
		await using var page = await OpenAsync(EditorProfiles.Change("Flight",
			more: """{ "kind": "button", "id": "nowhere", "layer": "main", "source": { "kind": "button", "device": "gone", "button": 1 }, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }"""));
		await RenameAsync(page, "One");
		await WaitAsync(page, 12);
		Assert.Equal("1 to fix", page.Text("#to-fix"));

		Assert.False(page.Has("#not-saved"));
		Assert.False(page.AsksBeforeLeaving);
	}

	[Fact]
	public async Task HalfANumber_DoesNotCount()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight);
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=roll]");
		page.Host.Instead = (request, handle) => TypeOf(request).StartsWith("draft.", StringComparison.Ordinal) ? null : handle();
		for (var digit = 1; digit < 9; digit++)
		{
			await page.FillAsync("#p-max", $"0.{digit}");
			await WaitAsync(page, 1);
			Assert.False(page.Has("#not-saved"));
		}

		await WaitAsync(page, 7);
		Assert.True(page.Has("#not-saved"));
	}

	/// <summary>The header says already that the connection is lost. The browser asks all the same: only the page has the edit.</summary>
	[Fact]
	public async Task WithoutAConnection_OnlyThatIsSaid()
	{
		await using var page = await OpenAsync(EditorProfiles.Flight);
		page.Host.Lose();
		await page.UntilAsync(() => page.Text("#run-state").Contains("Lost connection", StringComparison.Ordinal));
		Assert.False(page.AsksBeforeLeaving);
		await RenameAsync(page, "One");
		await page.PassAsync(250);
		Assert.False(page.Has("#not-saved"));
		Assert.True(page.AsksBeforeLeaving);

		await page.UntilAsync(() => Stored(page) == "One" && !page.AsksBeforeLeaving);
		Assert.False(page.Has("#not-saved"));
	}

	private static async Task EditsAreSavedAsync(EditorPage page)
	{
		await RenameAsync(page, "Last");
		await page.UntilAsync(() => Stored(page) == "Last");
		await WaitAsync(page, 6);
		Assert.False(page.Has("#not-saved"));
		Assert.False(page.Has("#conflict-show"));
		Assert.Empty(page.Host.Store.List().Single().Branches);
	}

	private static string TypeOf(JsonNode request) => request["type"]!.GetValue<string>();

	private static string Error(JsonNode request, string code, string message) =>
		new JsonObject { ["type"] = "error", ["id"] = request["id"]!.DeepClone(), ["code"] = code, ["message"] = message }.ToJsonString();

	private static string Without(string property, string reply)
	{
		if (reply.Length == 0)
		{
			return reply;
		}

		var node = JsonNode.Parse(reply)!.AsObject();
		node.Remove(property);
		return node.ToJsonString();
	}

	private static async Task WaitAsync(EditorPage page, double seconds)
	{
		for (var turn = 0; turn < seconds * 4; turn++)
		{
			await page.PassAsync(250);
		}
	}

	/// <summary>The name of the left stick as the app has it.</summary>
	private static string? Stored(EditorPage page) => page.Host.Stored("flight").Devices!["left"].Name;

	private static async Task RenameAsync(EditorPage page, string name)
	{
		await page.ClickAsync("[data-device='device/left']");
		await page.EnterAsync("#device-name", name);
	}

	private static async Task<EditorPage> OpenAsync(ProfileDocument flight, bool hasLibrary = false)
	{
		var page = await EditorPage.OpenAsync(hasLibrary
			? new EditorHost(flight with { DeviceFile = DeviceLibrary.FileName, Devices = flight.Devices!.ToImmutableSortedDictionary(static device => device.Key, static _ => new DeviceDto()) }).WithLibrary(flight.Devices!)
			: new EditorHost(flight));
		await page.ClickAsync("#tab-devices");
		return page;
	}
}