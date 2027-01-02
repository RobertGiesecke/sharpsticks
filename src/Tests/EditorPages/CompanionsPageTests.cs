using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The switches of what runs with a profile, in its Profile tab.</summary>
public sealed class CompanionsPageTests
{
	private const string Kinds =
		"""
		{ "type": "contoso.lamp", "category": "companion", "package": "Contoso.Lamp", "label": "Lamp", "switch": "Light the lamp while this profile runs", "properties": [
			{ "name": "level", "value": "integer", "required": false, "default": 5, "label": "Brightness" } ] },
		{ "type": "contoso.driver", "category": "companion", "package": "Contoso.Lamp", "label": "Driver", "switch": "Hide the sticks from games", "needed": true, "properties": [] }
		""";

	private const string Packages = """ "packages": [{ "id": "Contoso.Lamp", "version": "1.0.0" }] """;
	private const string Extensions = """ "packages": [{ "package": "Contoso.Lamp", "version": "1.0.0" }] """;
	private const string Lamp = "[data-companion='contoso.lamp/contoso.lamp']";
	private const string Driver = "[data-companion='contoso.lamp/contoso.driver']";

	private static async Task<EditorPage> OpenAsync(string parts = "", Action<EditorHost>? prepare = null)
	{
		var host = new EditorHost(Kinds, Extensions, [EditorProfiles.Change("Lights", Packages + parts)]);
		prepare?.Invoke(host);
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has("#pf-companions"));
		return page;
	}

	[Fact]
	public async Task ASwitch_BringsItsSettings_AndKeepsThemUntilItIsOnAgain()
	{
		await using var page = await OpenAsync();
		Assert.Equal(["Hide the sticks from games", "Light the lamp while this profile runs"], page.All("#pf-companions .pf-check").Select(static box => box.Text));
		Assert.False(page.Has($"{Lamp} [data-setting=level]"));

		await page.ClickAsync($"{Lamp} .pf-check input");
		await page.UntilAsync(() => page.Has($"{Lamp} [data-setting=level] input"));
		await page.EnterAsync($"#{page.One($"{Lamp} [data-setting=level] input").Id}", "9");
		await page.ClickAsync($"{Lamp} .pf-check input");
		await page.UntilAsync(() => !page.Has($"{Lamp} [data-setting=level]"));
		await page.ClickAsync($"{Lamp} .pf-check input");
		await page.UntilAsync(() => page.Has($"{Lamp} [data-setting=level] input"));

		await page.UntilAsync(() => page.Host.Edited("lights").Companions is [{ Type: "contoso.lamp", Package: "Contoso.Lamp" } lamp] && lamp.Settings["level"]?.GetValue<int>() == 9);
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => !page.Has($"{Lamp} [data-setting=level]"));
	}

	[Fact]
	public async Task OneThatIsNeeded_SaysSo_AndWhatFailsIsSaidAtIt()
	{
		LiveRun? run = null;
		await using var page = await OpenAsync(""", "companions": [{ "type": "contoso.driver", "package": "Contoso.Lamp", "settings": {} }]""", host => run = new(host));
		Assert.Contains("doesn’t run without it", page.Text(Driver), StringComparison.Ordinal);
		await page.UntilAsync(() => run!.Asked.Count > 0);

		run!.Say((SetupPartKind.Companion, "contoso.lamp/contoso.driver", "The driver isn’t installed."));
		run.Restart();

		await page.UntilAsync(() => page.Has($"{Driver} .live-problem"));
		Assert.Equal("The driver isn’t installed.", page.Text($"{Driver} .live-problem"));
		Assert.False(page.Has($"{Lamp} .live-problem"));
	}

	[Fact]
	public async Task OneWithoutItsExtension_IsAProblem_AndCanBeSwitchedOff()
	{
		await using var page = await OpenAsync(""", "companions": [{ "type": "gone.thing", "package": "Contoso.Lamp", "settings": {} }]""");
		await page.UntilAsync(() => page.Has("#to-fix"));
		await page.ClickAsync("#pf-companions [data-companion='contoso.lamp/gone.thing'] input");
		await page.UntilAsync(() => !page.Has("#to-fix") && page.All(".pf-companion").Count == 2);
	}

	[Fact]
	public async Task ItsExtension_SaysThatItIsSwitchedOn()
	{
		await using var page = await OpenAsync(""", "companions": [{ "type": "contoso.lamp", "package": "Contoso.Lamp", "settings": {} }]""");
		await page.UntilAsync(() => page.Has("[data-extension='Contoso.Lamp']"));
		Assert.Contains("switched on", page.Text("[data-extension='Contoso.Lamp']"), StringComparison.Ordinal);
		await page.ClickAsync("[data-extension='Contoso.Lamp']");
		await page.UntilAsync(() => page.Has("#extension-details"));
		await page.ClickAsync("#ext-uses a.ext-use");
		await page.UntilAsync(() => page.Has(Lamp));
	}

	[Fact]
	public async Task TheSearch_LeadsToTheSwitch()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Kinds, Extensions, [EditorProfiles.Change("Lights", Packages)]));
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("light the lamp");
		await page.UntilAsync(() => page.Text("#search").Contains("Light the lamp", StringComparison.Ordinal));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has(Lamp) && page.FocusedId == page.One($"{Lamp} .pf-check input").Id);
	}
}
