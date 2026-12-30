using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// Ctrl+Z in a field that stores its text only when it is left: the browser takes back what was typed, and the page leaves the
/// profile alone. Once the text is stored, the keys are the page's.
/// </summary>
public sealed class TypedUndoPageTests
{
	private const string Kinds =
		"""
		{ "type": "globals.pull", "category": "source", "output": "axis", "centered": false, "properties": [{ "name": "label", "value": "text", "required": false, "default": "" }] },
		{ "type": "test.text", "category": "modifier", "properties": [{ "name": "text", "value": "text", "required": false, "default": "" }] }
		""";

	private const string Version = "20201220-100000-000";

	private static readonly ProfileDocument _Profile = WithWheel(Change("Undo",
		"""
		"computed": { "cs-1": { "name": "Pull", "type": "globals.pull", "settings": {} } }
		""",
		$$"""
		{{AxisRoute("own", "left", "x", "x", more: """, "modifier": { "kind": "custom", "type": "test.text", "values": { "text": "old" } }""")}},
		{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "y" }, "zones": [
		  { "id": "z1", "min": 0.5, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }] }
		"""));

	private static ProfileDocument WithWheel(ProfileDocument profile) => profile with
	{
		Devices = profile.Devices!.SetItem("right", profile.Devices["right"] with
		{
			Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("wheel", new()
			{
				Kind = DeviceGroupKind.Wheel,
				Name = "Wheel",
				Parts = ImmutableSortedDictionary<string, GroupPartDto>.Empty.Add("up", new() { Button = 14 }).Add("down", new() { Button = 15 }),
			}),
		}),
	};

	private static string ProfileName(EditorPage page) => page.Text("#profile");

	/// <summary>Shows the field, after an edit somewhere else.</summary>
	private static async Task<EditorPage> OpenAsync(string field)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Kinds, _Profile).WithVersion(Version, _Profile).With(Connected));
		if (field == "#state-name")
		{
			await page.ClickAsync("main [data-route=zones]");
			await page.ClickAsync("#zone-0-state-add");
		}

		await page.ClickAsync("#tab-profile");
		await page.EnterAsync("#pf-name", "Edited");
		switch (field)
		{
			case "#ver-name" or "#ver-note":
				await page.UntilAsync(() => page.Has($"#pf-version-{Version}"));
				await page.ClickAsync($"#pf-version-{Version}");
				await page.UntilAsync(() => page.Has(field));
				break;
			case "#computed-name":
				await page.ClickAsync("#tab-inputs");
				await page.ClickAsync("[data-device=Computed]");
				await page.ClickAsync("main .row.ctl");
				break;
			case "#state-name":
				await page.ClickAsync("#tab-states");
				await page.ClickAsync("main .row.ctl");
				break;
			case "#group-name":
				await page.ClickAsync("#tab-devices");
				await page.ClickAsync("[data-device='device/right']");
				await page.ClickAsync("[data-group=wheel] .gr-row");
				break;
			case "#nmIn" or "#nmOut":
				await page.ClickAsync("#tab-routes");
				await page.ClickAsync("main [data-route=roll]");
				break;
			case not "#br-name":
				await page.ClickAsync("#tab-routes");
				await page.ClickAsync("main [data-route=own]");
				await page.UntilAsync(() => page.Has(field));
				break;
		}

		Assert.Equal("Edited", ProfileName(page));
		return page;
	}

	private const string OwnText = "[id^=custom-routes-][id$=-modifier-values-text]";

	[Theory]
	[InlineData("#nmIn")]
	[InlineData("#nmOut")]
	[InlineData("#computed-name")]
	[InlineData("#state-name")]
	[InlineData("#group-name")]
	[InlineData("#br-name")]
	[InlineData("#ver-name")]
	[InlineData("#ver-note")]
	[InlineData(OwnText)]
	public async Task WhatIsNotStoredYet_IsTheBrowsers_AndTheEditBeforeStays(string field)
	{
		await using var page = await OpenAsync(field);
		await page.FocusAsync(field);
		var before = page.One(field).Value;
		await page.TypeAsync("xyz");
		var typed = page.One(field).Value;
		Assert.NotEqual(before, typed);

		foreach (var again in new[] { "Ctrl+y", "Ctrl+Shift+Z" })
		{
			await page.PressAsync("Ctrl+z");
			Assert.Equal((before, "Edited", false), (page.One(field).Value, ProfileName(page), page.HasTakenKey));
			await page.PressAsync(again);
			Assert.Equal((typed, "Edited", false), (page.One(field).Value, ProfileName(page), page.HasTakenKey));
		}

		// Nothing is left of the typing, so the next one is for the profile.
		await page.PressAsync("Ctrl+z", "Ctrl+z");
		Assert.Equal((before, "Undo", true), (page.One(field).Value, ProfileName(page), page.HasTakenKey));
		await page.PressAsync("Ctrl+y");
		Assert.Equal((before, "Edited", true), (page.One(field).Value, ProfileName(page), page.HasTakenKey));
	}

	[Theory]
	[InlineData("#nmIn")]
	[InlineData("#nmOut")]
	[InlineData("#computed-name")]
	[InlineData("#state-name")]
	[InlineData("#group-name")]
	[InlineData(OwnText)]
	public async Task WhatIsStored_IsThePages(string field)
	{
		await using var page = await OpenAsync(field);
		await page.FocusAsync(field);
		var before = page.One(field).Value;
		await page.TypeAsync("xyz");
		await page.PressAsync("Enter");
		var stored = page.One(field).Value;

		await page.PressAsync("Ctrl+z");
		Assert.Equal((before, "Edited", true), (page.One(field).Value, ProfileName(page), page.HasTakenKey));
		await page.PressAsync("Ctrl+Shift+Z");
		Assert.Equal((stored, "Edited", true), (page.One(field).Value, ProfileName(page), page.HasTakenKey));
		await page.PressAsync("Ctrl+z", "Ctrl+z");
		Assert.Equal((before, "Undo", true), (page.One(field).Value, ProfileName(page), page.HasTakenKey));
	}

	/// <summary>What is typed after that isn't stored again.</summary>
	[Fact]
	public async Task TypingOn_AfterItWasStored_IsTheBrowsersAgain()
	{
		await using var page = await OpenAsync("#nmIn");
		await page.FocusAsync("#nmIn");
		await page.TypeAsync("x");
		await page.PressAsync("Enter");
		var stored = page.One("#nmIn").Value;
		await page.TypeAsync("yz");

		await page.PressAsync("Ctrl+z");
		Assert.Equal((stored, false), (page.One("#nmIn").Value, page.HasTakenKey));
		await page.PressAsync("Ctrl+z");
		Assert.True(page.HasTakenKey);
		Assert.NotEqual(stored, page.One("#nmIn").Value);
	}

	/// <summary>A name that another modifier has isn't stored, also with Enter.</summary>
	[Fact]
	public async Task ATextThatIsRefused_IsStillTheBrowsers()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#tab-profile");
		await page.EnterAsync("#pf-name", "Edited");
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=roll]");
		await page.FillAsync("#shared-name", "Precision");
		await page.PressAsync("Enter");
		Assert.True(page.Has("#shared-name-problem"));

		await page.PressAsync("Ctrl+z");
		Assert.Equal(("Stick", "Edited"), (page.One("#shared-name").Value, ProfileName(page)));
	}
}