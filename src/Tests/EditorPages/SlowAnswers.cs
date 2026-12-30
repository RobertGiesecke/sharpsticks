using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>For the tests with an app that answers late, see <see cref="EditorHost.Holds"/>: a page with three devices to rename. What the user does until then must be neither lost nor taken back, also not for undo.</summary>
internal static class SlowAnswers
{
	/// <summary>The names of the devices at first.</summary>
	public static string[] Before { get; } = ["Left stick", "Right stick", "Pedals"];

	/// <summary>The type of the request whose answer waits, whether the devices are in the library, whose file is saved first, and whether the profile has errors, so that it stays a draft.</summary>
	public static TheoryData<string, bool, bool> Cases => new()
	{
		{ "draft.", false, false }, { "draft.", false, true }, { "draft.", true, false }, { "draft.", true, true }, { "deviceFile.save", true, false }, { "deviceFile.save", true, true },
	};

	/// <summary>The app gets these names once the answers come, and the page has them when it is loaded again.</summary>
	public static async Task LetGoAndReloadAsync(EditorPage page, params string[] names)
	{
		page.Host.LetGo();
		await page.UntilAsync(() => Stored(page).SequenceEqual(names));
		await page.ReloadAsync();
		await page.ClickAsync("#tab-devices");
		Assert.Equal(names, Names(page));
	}

	/// <summary>The names that the app has, with the draft and the library.</summary>
	public static string[] Stored(EditorPage page)
	{
		var profile = page.Host.Store.ReadDraft("flight", "main") is { } draft
			? ProfileJson.Parse(JsonNode.Parse(draft)!["document"]!.ToJsonString())
			: page.Host.Stored("flight");
		var devices = profile.DeviceFile is null ? profile.Devices! : DeviceLibrary.Whole(page.Host.Library, profile.Devices);
		return [..((string[])["left", "right", "pedals"]).Select(alias => devices[alias].Name!)];
	}

	public static async Task<EditorPage> OpenAsync(string type, bool hasLibrary, bool hasErrors)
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
			await page.UntilAsync(() => (page.Host.Store.ReadDraft("flight", "main") ?? page.Host.Store.Read("flight"))!.Contains("Left stick", StringComparison.Ordinal));
		}

		return page;
	}

	public static async Task RenameAsync(EditorPage page, string alias, string name)
	{
		await page.ClickAsync($"[data-device='device/{alias}']");
		await page.EnterAsync("#device-name", name);
	}

	public static string[] Names(EditorPage page) =>
		[..((string[])["left", "right", "pedals"]).Select(alias => page.One($"[data-device='device/{alias}']").All(".nm").ElementAt(1).Text)];

	/// <summary>Those of <see cref="Cases"/>. The last value says whether the app is started again too, which makes no difference for errors.</summary>
	public static TheoryData<string, bool, bool, bool> CasesOfLoss
	{
		get
		{
			var cases = new TheoryData<string, bool, bool, bool>();
			foreach (var (type, hasLibrary, hasErrors) in Cases.Select(static row => row.Data))
			{
				cases.Add(type, hasLibrary, hasErrors, false);
				if (!hasErrors)
				{
					cases.Add(type, hasLibrary, hasErrors, true);
				}
			}

			return cases;
		}
	}

	/// <summary>The app saves the name, and its answer waits.</summary>
	public static async Task SaveWithoutAnswerAsync(EditorPage page, string type, string alias, string name)
	{
		page.Host.Holds = type;
		await RenameAsync(page, alias, name);
		await page.UntilAsync(() => page.Host.Held == 1);
		Assert.Contains(name, Stored(page));
	}

	public static void Lose(EditorPage page, bool restarts)
	{
		page.Host.Holds = null;
		if (restarts)
		{
			page.Host.Restart();
		}
		else
		{
			page.Host.Lose();
		}
	}

	/// <summary>The page and the app both have these names once they are connected again, and it stays that way. Nobody was asked anything.</summary>
	public static async Task SavedAsync(EditorPage page, params string[] names)
	{
		await page.UntilAsync(() => page.Host.HasPage && Stored(page).SequenceEqual(names) && Names(page).SequenceEqual(names));
		await page.PassAsync(5000);
		Assert.Equal(names, Stored(page));
		Assert.Equal(names, Names(page));
		Assert.False(page.Has("#conflict-show"));
		Assert.Empty(page.Host.Store.List().Single().Branches);
	}
}
