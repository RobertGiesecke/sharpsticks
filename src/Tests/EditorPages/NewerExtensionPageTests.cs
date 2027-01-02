using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A newer version of an extension: where the page says it, and the one question before it is used.</summary>
public sealed class NewerExtensionPageTests
{
	private const string Extensions =
		"""
		"packages": [
			{ "package": "Their.Light", "version": "1.0.0-alpha.6", "agreed": true, "by": "Them" },
			{ "package": "Their.Light", "version": "1.0.0-alpha.7", "by": "Them", "notes": "Green too.\nAnd amber." },
			{ "package": "Big.Tools", "version": "1.0.0", "agreed": true }, { "package": "Big.Tools", "version": "2.0.0", "needs": "1.5.0", "notes": "Bigger." },
			{ "package": "Shared.One", "version": "1.0.0", "agreed": true, "by": "Them" }
		],
		"online": [ { "package": "Acme.Curves", "versions": [ "2.0.0-beta.1", "1.5.0", "1.0.0" ], "by": "acme", "agreed": true, "notes": "Rounder." } ]
		""";

	private static ProfileDocument Uses(params string[] packages) =>
		Change("Extensions", $$""" "packages": [ {{string.Join(", ", packages.Select(static package => package.Split(' ') is var parts ? $$"""{ "id": "{{parts[0]}}", "version": "{{parts[1]}}" }""" : null))}} ] """);

	private const string Light = "Their.Light 1.0.0-alpha.6";
	private const string Dot = "#tab-news";
	private const string Notice = ".toast.ask";

	private static async Task<EditorPage> OpenAsync(EditorHost host, string extension)
	{
		var page = await EditorPage.OpenAsync(host);
		await ShowAsync(page, extension);
		return page;
	}

	private static async Task ShowAsync(EditorPage page, string extension)
	{
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"[data-extension='{extension}']"));
		await page.ClickAsync($"[data-extension='{extension}']");
		await page.UntilAsync(() => page.Has("#extension-details"));
	}

	/// <summary>An older version gives its numbers as axes. What compares such a number has the way to the version that gives it as one.</summary>
	[Fact]
	public async Task WhatNeedsANewerVersion_LeadsToIt()
	{
		const string kinds = """
			{ "type": "their.old", "category": "source", "output": "axis", "centered": false, "package": "Their.Light", "label": "Their value", "properties": [{ "name": "field", "value": "text", "required": true }],
			  "entries": [{ "name": "Crimes", "values": { "field": "crime" } }] }
			""";
		var host = new EditorHost(kinds, Extensions, [Change("Extensions", """
			"packages": [{ "id": "Their.Light", "version": "1.0.0-alpha.6" }],
			"computed": { "crime": { "type": "their.old", "package": "Their.Light", "name": "Crimes so far", "settings": { "field": "crime" } },
			  "expression1": { "type": "expression", "settings": { "condition": { "kind": "compare", "value": { "kind": "computed", "source": "crime" }, "sign": "greater", "number": 2 } } } }
			""")]);
		await using var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => page.Has(Notice) && page.Has("#to-fix"));
		await page.ClickAsync("#to-fix");
		await page.UntilAsync(() => page.Has("[id='problem-newer-Their.Light']"));
		Assert.Equal("Take 1.0.0-alpha.7", page.Text("[id='problem-newer-Their.Light']"));

		await page.ClickAsync("#tab-states");
		await page.ClickAsync("main .row.ctl[data-control=EXPRESSION1]");
		await page.ClickAsync("[id$=condition-0-what], [id$=condition-what]");
		await page.FillAsync("#picker-text", "crimes");
		Assert.Equal("This version of the extension can’t compare it. Take 1.0.0-alpha.7", page.One("#pick-list .pick-why").Text);
		await page.ClickAsync(page.One("#pick-list .pick-row:has(.fix)"));
		Assert.Contains("Update Their.Light from 1.0.0-alpha.6 to 1.0.0-alpha.7?", page.Text("#picker"), StringComparison.Ordinal);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Version(page, "Their.Light") == "1.0.0-alpha.7");
	}

	private static string State(EditorPage page, string extension) => page.Text($"[data-extension='{extension}'] .ext-state");
	private static string? Version(EditorPage page, string id) => page.Host.Edited("extensions").Packages!.Value.FirstOrDefault(package => package.Id == id)?.Version;

	[Fact]
	public async Task AFileOnThisPc_IsSaidOnce_AndUsedAfterOneQuestion()
	{
		var host = new EditorHost(string.Empty, Extensions, [Uses(Light)]);
		await using var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => page.Has(Notice));
		Assert.Contains("Their.Light 1.0.0-alpha.7 is available.", page.Text(Notice), StringComparison.Ordinal);
		Assert.StartsWith("Their.Light 1.0.0-alpha.7 is available.", page.One("#tab-profile")["title"], StringComparison.Ordinal);
		Assert.True(page.Has(Dot));

		await page.ClickAsync($"{Notice} [data-action='Show the newer version of Their.Light']");
		await page.UntilAsync(() => page.Has("#ext-update"));
		Assert.False(page.Has(Notice));
		Assert.Equal("1.0.0-alpha.7 available", State(page, "Their.Light"));
		Assert.Equal("Update to 1.0.0-alpha.7", page.Text("#ext-update"));
		Assert.Contains("Green too. And amber.", page.Text("#ext-news"), StringComparison.Ordinal);

		await page.ClickAsync("#ext-update");
		await page.UntilAsync(() => page.Has("#picker"));
		var question = page.Text("#picker");
		Assert.Contains("Update Their.Light from 1.0.0-alpha.6 to 1.0.0-alpha.7?", question, StringComparison.Ordinal);
		Assert.Contains("1.0.0-alpha.7 is a file on this PC, made by Them. Its code can do everything you can do on this PC, and already runs while it is built. SharpSticks hasn’t checked it.", question, StringComparison.Ordinal);
		await page.PressAsync("Escape");
		Assert.Equal("1.0.0-alpha.6", Version(page, "Their.Light"));

		await page.ClickAsync("#ext-update");
		await page.UntilAsync(() => page.Has("#picker"));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Version(page, "Their.Light") == "1.0.0-alpha.7" && !page.Has(Dot));
		// Nobody is asked a second time before the code runs.
		await page.UntilAsync(() => !State(page, "Their.Light").Contains("not allowed", StringComparison.Ordinal));
		Assert.False(page.Has("#ext-update"));
		await page.UntilAsync(() => page.Has(".toast.done"));
		Assert.Contains("Their.Light is 1.0.0-alpha.7 now.", page.Text(".toast.done"), StringComparison.Ordinal);
		Assert.False(page.Has(".toast.done [data-action^='Go back']"));

		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => Version(page, "Their.Light") == "1.0.0-alpha.6" && page.Has(Dot));
		Assert.False(page.Has(Notice));
	}

	[Fact]
	public async Task ASecondWindow_KeepsQuiet_ButHasTheDot()
	{
		var host = new EditorHost(string.Empty, Extensions, [Uses(Light)]);
		await using var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => page.Has(Notice));

		await page.ReloadAsync();
		await page.UntilAsync(() => page.Has(Dot));
		await page.PassAsync(1000);
		Assert.False(page.Has(Notice));
	}

	[Fact]
	public async Task WhileItIsBuilt_NothingIsSaid_AndAFailureHasTheWayBack()
	{
		var host = new EditorHost(string.Empty, Extensions, [Uses(Light)]);
		await using var page = await OpenAsync(host, "Their.Light");
		await host.ChangeBuildAsync("building");
		await page.ClickAsync("#ext-update");
		await page.UntilAsync(() => page.Has("#picker"));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Version(page, "Their.Light") == "1.0.0-alpha.7");
		await page.PassAsync(1000);
		Assert.DoesNotContain(page.All(".toast"), static toast => toast.Text.Contains("alpha.7", StringComparison.Ordinal));

		await host.ChangeBuildAsync("failed", """{ "code": "CS0103", "message": "No such name." }""");
		await page.UntilAsync(() => page.Has(".toast.bad"));
		Assert.Contains("Their.Light 1.0.0-alpha.7 can’t be built.", page.Text(".toast.bad"), StringComparison.Ordinal);
		await page.ClickAsync(".toast.bad [data-action='Show why Their.Light can’t be built']");
		await page.UntilAsync(() => page.Has(".problems-head"));

		await page.ClickAsync(".toast.bad [data-action='Go back to Their.Light 1.0.0-alpha.6']");
		await page.UntilAsync(() => Version(page, "Their.Light") == "1.0.0-alpha.6");
		Assert.False(page.Has(".toast.bad"));
	}

	[Fact]
	public async Task OneForANewerSharpSticks_IsNamed_WithoutAButton()
	{
		await using var page = await OpenAsync(new EditorHost(string.Empty, Extensions, [Uses("Big.Tools 1.0.0")]), "Big.Tools");
		Assert.Equal("2.0.0 needs a newer SharpSticks", State(page, "Big.Tools"));
		Assert.Contains("Bigger.", page.Text("#ext-news"), StringComparison.Ordinal);
		var other = page.One("#ext-version").All("option").Single(static option => option["value"] == "2.0.0");
		Assert.Equal(("2.0.0, needs a newer SharpSticks", true), (other.Text, other.IsDisabled));
		Assert.False(page.Has("#ext-update"));
		Assert.False(page.Has(Dot));
		Assert.False(page.Has(Notice));
	}

	[Fact]
	public async Task OnlyWhatIsFromNuGetOrg_IsAskedAboutThere()
	{
		var host = new EditorHost(string.Empty, Extensions, [Uses(Light, "Shared.One 1.0.0", "Acme.Curves 1.0.0")]);
		await using var page = await OpenAsync(host, "Acme.Curves");
		await page.UntilAsync(() => page.Has("#ext-update"));
		// The beta is for those who use one.
		Assert.Equal("Update to 1.5.0", page.Text("#ext-update"));
		Assert.StartsWith("There are newer versions of 2 extensions: ", page.One("#tab-profile")["title"], StringComparison.Ordinal);
		Assert.Equal(["Acme.Curves"], ((SimulatedBuilds)host.Services.Builds!).Looked);

		await page.ClickAsync("#ext-update");
		await page.UntilAsync(() => page.Has("#picker"));
		Assert.Contains("1.5.0 is from acme on nuget.org.", page.Text("#picker"), StringComparison.Ordinal);
		Assert.Contains("SharpSticks hasn’t checked it", page.Text("#picker"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task ANewerVersionOfOurs_NeedsNoWarning()
	{
		const string ours = """ "online": [ { "package": "SharpSticks.Curves", "versions": [ "1.5.0", "1.0.0" ], "owners": [ "RobertGiesecke" ], "agreed": true } ] """;
		await using var page = await OpenAsync(new EditorHost(string.Empty, ours, [Uses("SharpSticks.Curves 1.0.0")]), "SharpSticks.Curves");
		await page.UntilAsync(() => page.Has("#ext-update"));
		await page.ClickAsync("#ext-update");
		await page.UntilAsync(() => page.Has("#picker"));
		Assert.Equal("1.5.0 is from RobertGiesecke on nuget.org. Its code can do everything you can do on this PC, and already runs while it is built.", page.Text("#picker-note"));
	}

	[Fact]
	public async Task AnotherOrigin_IsSaid_AndTheQuestionStartsOnCancel()
	{
		var here = Extensions.Replace("\"packages\": [", """ "packages": [ { "package": "Acme.Curves", "version": "3.0.0", "by": "acme" }, """, StringComparison.Ordinal);
		await using var page = await OpenAsync(new EditorHost(string.Empty, here, [Uses("Acme.Curves 1.0.0")]), "Acme.Curves");
		await page.ClickAsync("#ext-update");
		await page.UntilAsync(() => page.Has("#picker"));
		Assert.Contains("1.0.0, which is in use, is from nuget.org. 3.0.0 is a file on this PC, made by acme. Its code can", page.Text("#picker"), StringComparison.Ordinal);

		await page.PressAsync("Enter");
		Assert.False(page.Has("#picker"));
		Assert.Equal("1.0.0", Version(page, "Acme.Curves"));
	}

	[Fact]
	public async Task AGlobalOne_SaysThatItIsForAllProfiles()
	{
		var extensions = $$"""{{Extensions}}, "global": [ { "package": "Their.Light", "version": "1.0.0-alpha.6" } ]""";
		await using var page = await OpenAsync(new EditorHost(string.Empty, extensions, [Change("Extensions")]), "Their.Light");
		await page.UntilAsync(() => page.Has("#ext-update"));
		Assert.Equal("Update for all profiles to 1.0.0-alpha.7", page.Text("#ext-update"));
		await page.ClickAsync("#ext-update");
		await page.UntilAsync(() => page.Has("#picker"));
		Assert.Contains("to 1.0.0-alpha.7 for all profiles?", page.Text("#picker"), StringComparison.Ordinal);

		// Undo is about the profile, which doesn't have this one.
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has(".toast.done"));
		Assert.Contains("Their.Light is 1.0.0-alpha.7 now, for all profiles.", page.Text(".toast.done"), StringComparison.Ordinal);
		await page.ClickAsync(".toast.done [data-action='Go back to Their.Light 1.0.0-alpha.6']");
		await page.UntilAsync(() => page.Has("#ext-update"));
	}

	[Fact]
	public async Task TurnedOffInTheSettings_NobodyIsAsked_UntilItIsOnAgain()
	{
		var host = new EditorHost(string.Empty, Extensions, [Uses("Acme.Curves 1.0.0")]);
		host.Store.Settings.Change(static settings => settings with { LooksForNewer = false });
		await using var page = await OpenAsync(host, "Acme.Curves");
		await page.PassAsync(1000);
		var asked = ((SimulatedBuilds)host.Services.Builds!).Looked;
		Assert.Empty(asked);
		Assert.False(page.Has("#ext-update"));

		// Asked by hand, it does.
		await page.ClickAsync("#ext-look");
		await page.UntilAsync(() => page.Has("#ext-update"));
		Assert.Single(asked);
	}
}
