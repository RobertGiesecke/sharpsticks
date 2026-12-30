using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>How the page says that own code is being built, doesn't build, needs a permission, is out of date or has thrown.</summary>
public sealed class CustomBuildPageTests
{
	private const string Kinds = """{ "type": "globals.soft", "category": "modifier", "properties": [{ "name": "limit", "value": "ratio", "required": false, "default": 1, "min": 0, "max": 1 }] }""";
	private const string Error = """{ "file": "globals/Extensions/Soft.cs", "line": 12, "code": "CS0103", "message": "The name 'x' does not exist in the current context" }""";
	private const string State = "#custom-state";
	private const string Reload = "#custom-reload";

	private static readonly ProfileDocument _Profile = Change("Build", $$"""
		"layers": [{ "id": "main" }], "layerControls": [], "routes": [
		  {{AxisRoute("own", "left", "x", "x", more: """, "modifier": { "kind": "custom", "type": "globals.soft", "values": {} }""")}}, {{AxisRoute("plain", "left", "y", "y")}} ]
		""");

	private static async Task<EditorPage> OpenAsync(bool isRunning = false)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Kinds, _Profile) { IsRunning = isRunning }.With(Connected));
		await page.ClickAsync("main [data-route=own]");
		await page.UntilAsync(() => page.Has("#custom-path"));
		return page;
	}

	private static async Task ShowsAsync(EditorPage page, string selector, string? text) => await page.UntilAsync(() => text is null ? !page.Has(selector) : page.Has(selector) && page.Text(selector) == text);
	private static string Failure(EditorPage page) => page.Text(".toast.bad[data-about=failure] .toast-text");

	/// <summary>What the page asks of this kind from now on.</summary>
	private static List<JsonNode> Asked(EditorPage page, string type)
	{
		var asked = new List<JsonNode>();
		page.Host.Instead = (request, ask) =>
		{
			if ((string?)request["type"] == type)
			{
				asked.Add(request.DeepClone());
			}

			return ask();
		};
		return asked;
	}

	/// <summary>An edit that waits for Apply.</summary>
	private static async Task EditAsync(EditorPage page)
	{
		await page.EnterAsync("#p-scale", "0.5");
		await page.UntilAsync(() => page.Text("#apply") == "Apply 1");
	}

	[Fact]
	public async Task CodeThatDoesNotBuild_HasItsErrorsWithTheirPlace_AndApplySaysWhy()
	{
		await using var page = await OpenAsync(isRunning: true);
		await EditAsync(page);

		page.Host.SetBuild("building");
		await ShowsAsync(page, State, "Building extensions…");
		Assert.False(page.One("#apply").IsDisabled);

		page.Host.SetBuild("failed", Error);
		await ShowsAsync(page, State, "Extensions: 1 error");
		await page.ClickAsync(State);
		Assert.Contains("globals/Extensions/Soft.cs, line 12", page.Text("aside"), StringComparison.Ordinal);
		Assert.Contains("The name 'x' does not exist", page.Text("aside"), StringComparison.Ordinal);
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Has(".toast.bad[data-about=failure]"));
		Assert.Contains("doesn’t build", Failure(page), StringComparison.Ordinal);
	}

	[Fact]
	public async Task PackagesThatNeedPermission_AreAskedFor_AlsoByApply()
	{
		await using var page = await OpenAsync(isRunning: true);
		await EditAsync(page);

		page.Host.SetBuild("failed", packages: """{ "id": "Contoso.Smooth", "version": "1.2.0" }""");
		await page.UntilAsync(() => page.Has(State));
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Has(".toast.bad[data-about=failure]"));
		Assert.StartsWith("This profile’s extensions need your permission.", Failure(page), StringComparison.Ordinal);

		Assert.True(page.Has("#packages-agree"));
		Assert.Contains("Contoso.Smooth", page.Text("#packages"), StringComparison.Ordinal);
		Assert.Contains("1.2.0", page.Text("#packages"), StringComparison.Ordinal);
		var asked = Asked(page, "packages.agree");
		await page.ClickAsync("#packages-agree");
		await ShowsAsync(page, State, null);
		var package = Assert.Single(Assert.Single(asked)["packages"]!.AsArray());
		Assert.Equal(("Contoso.Smooth", "1.2.0"), ((string?)package!["id"], (string?)package["version"]));
	}

	[Fact]
	public async Task FilesThatWereSavedSince_AreBuilt_AndUsedAfterReload()
	{
		await using var page = await OpenAsync();

		page.Host.SetBuild(more: """, "newer": "building" """);
		await ShowsAsync(page, State, "Building extensions…");
		Assert.Equal("span", page.One(State).Tag);
		page.Host.SetBuild(errors: Error, more: """, "newer": "failed" """);
		await ShowsAsync(page, State, "Extensions: 1 error");
		page.Host.SetBuild(more: """, "newer": "ready" """);
		await ShowsAsync(page, Reload, "Reload extensions");
		Assert.False(page.Has(State));
		Assert.Contains("The editor still uses the code from", page.One(Reload)["title"], StringComparison.Ordinal);

		await page.ClickAsync(Reload);
		await ShowsAsync(page, Reload, null);
		await ShowsAsync(page, State, null);
	}

	/// <summary>Apply takes the code that is loaded, so it says so. The list of problems has a way to the newer code too, and what threw works again with it.</summary>
	[Fact]
	public async Task Apply_SaysWhichCodeItUses_AndTheProblemsLeadToTheNewerOne()
	{
		await using var page = await OpenAsync(isRunning: true);
		await EditAsync(page);
		await page.Host.ChangeBuildAsync(more: """, "throws": { "message": "Too much", "file": "globals/Extensions/Soft.cs", "line": 52 }""");
		await page.EnterAsync("aside [data-setting=limit] input[type=number]", "50");
		await page.UntilAsync(() => page.Has("#custom-curve-note.bad") && page.Has("#to-fix"));
		await page.ClickAsync("#to-fix");
		Assert.Contains("threw InvalidOperationException", page.Text("aside"), StringComparison.Ordinal);
		Assert.False(page.Has("#custom-apply-note"));

		page.Host.SetBuild(more: """, "newer": "ready" """);
		await page.UntilAsync(() => page.Has("#custom-apply-note") && page.Text("#custom-apply-note").Contains("Newer code is built.", StringComparison.Ordinal));
		Assert.Contains("Uses the extensions loaded at", page.One("#apply")["title"], StringComparison.Ordinal);

		var asked = Asked(page, "custom.reload");
		await page.ClickAsync("#custom-reload-list");
		await page.UntilAsync(() => !page.Has("#custom-apply-note") && !page.Text("aside").Contains("threw", StringComparison.Ordinal));
		Assert.Single(asked);
		Assert.DoesNotContain("Uses the extensions", page.One("#apply")["title"], StringComparison.Ordinal);
		await page.ClickAsync(".problems-head .q");
		await page.UntilAsync(() => page.Has("#custom-path"));
	}

	[Fact]
	public async Task CodeThatThrows_IsAProblemWithItsPlace_AndWhatItWrote_IsInTheLog()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("main [data-route=plain]");

		// It writes each time it is opened, so it is only opened once: the lines come a moment later, also after others were cleared.
		await page.Host.ChangeBuildAsync(more: """, "throws": { "message": "Too much", "file": "globals/Extensions/Soft.cs", "line": 52 }, "writes": ["one", "two"]""");
		await page.PassAsync(100);
		await page.ClickAsync("main [data-route=own]");
		await page.UntilAsync(() => page.Has("main [data-route=own] .bad"));
		await page.UntilAsync(() => page.Has("#custom-curve-note") && page.Text("#custom-curve-note").Contains("Stopped by an error", StringComparison.Ordinal));
		Assert.False(page.Has("#custom-path"));
		// The profile can be applied all the same.
		Assert.DoesNotContain("to fix", page.Text("#to-fix"), StringComparison.Ordinal);

		await page.ClickAsync("#to-fix");
		Assert.Contains("threw InvalidOperationException: Too much", page.Text("aside"), StringComparison.Ordinal);
		Assert.Contains("Soft.cs, line 52", page.Text("aside"), StringComparison.Ordinal);
		await page.UntilAsync(() => page.Text("#custom-output").Contains("2 new", StringComparison.Ordinal));
		Assert.False(page.Has("#custom-log"));
		await page.ClickAsync("#custom-output");
		Assert.Contains("Soft", page.Text(".custom-log-line"), StringComparison.Ordinal);
		Assert.DoesNotContain("new", page.Text("#custom-output"), StringComparison.Ordinal);
		await page.ClickAsync("#custom-output-clear");
		Assert.False(page.Has(".custom-log-line"));
	}
}