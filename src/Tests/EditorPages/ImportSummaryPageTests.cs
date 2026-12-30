using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The summary of a profile that was imported from a script, which is no difference between its versions.</summary>
public sealed class ImportSummaryPageTests
{
	/// <summary>It was imported from a script, and nobody has read the summary yet.</summary>
	private static readonly ProfileDocument _Imported = EditorProfiles.Flight with { Origin = new() { Script = "flight.cs" } };

	private static readonly ProfileDocument _Read = _Imported with { Ui = new JsonObject { [EditorSession.ImportDoneKey] = true } };

	private static async Task<EditorPage> OpenAsync(ProfileDocument now, ProfileDocument version)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(now).WithVersion("20260101-120000-000", version));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.All("#pf-versions .pf-version").Count == 2);
		return page;
	}

	private static Task SelectAsync(EditorPage page, int line) => page.ClickAsync(page.All("#pf-versions .pf-version")[line]);

	[Fact]
	public async Task TheSummaryOfAnImport_IsNoDifferenceToAVersion()
	{
		await using var page = await OpenAsync(_Read, _Imported);

		await SelectAsync(page, 1);

		await page.UntilAsync(() => page.Has("#ver-same"));
		Assert.True(page.One("#pf-back").IsDisabled);
	}

	[Fact]
	public async Task GoingBackToAVersion_DoesNotShowTheSummaryAgain()
	{
		await using var page = await OpenAsync(_Read, _Imported with { Routes = [.._Imported.Routes!.Value[1..]] });

		await SelectAsync(page, 1);
		await page.UntilAsync(() => page.Has("#pf-back") && !page.One("#pf-back").IsDisabled);
		await page.ClickAsync("#pf-back");
		await page.UntilAsync(() => page.Host.Stored("flight").Routes!.Value.Length == _Imported.Routes!.Value.Length - 1);

		await SelectAsync(page, 0);
		Assert.False(page.Has("#import-summary"));
	}

	[Fact]
	public async Task ASummaryThatNobodyHasRead_IsThere_UntilItIsClosed()
	{
		await using var page = await OpenAsync(_Imported, _Imported);
		Assert.True(page.Has("#import-summary"));

		await page.ClickAsync("#import-done");

		Assert.False(page.Has("#import-summary"));
		Assert.True(page.One("#undo").IsDisabled);
		await page.UntilAsync(() => page.Host.Stored("flight").Ui?.ContainsKey(EditorSession.ImportDoneKey) == true);
	}

	[Fact]
	public async Task WhatHasChangedSinceTheLastVersion_IsBelowTheSummary()
	{
		await using var page = await OpenAsync(_Imported, _Imported with { Routes = [.._Imported.Routes!.Value[1..]] });

		await page.UntilAsync(() => page.Has("#import-summary") && page.All(".ver-change").Count == 1);
	}

	[Fact]
	public async Task ClosingTheSummary_WhileTheProfileRuns_IsNothingToApply_AlsoAfterAReload()
	{
		var host = new EditorHost(_Imported) { IsRunning = true };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");

		await page.ClickAsync("#import-done");
		await page.UntilAsync(() => host.Store.ReadDraft("flight", BranchList.MainId) is not null);

		Assert.False(page.Has("#import-summary"));
		Assert.True(page.One("#apply").IsDisabled);
		Assert.DoesNotContain("not applied", page.Text("#frame"));

		await page.ReloadAsync();
		await page.ClickAsync("#tab-profile");
		Assert.False(page.Has("#import-summary"));
		Assert.True(page.One("#apply").IsDisabled);
		Assert.True(page.One("#undo").IsDisabled);
	}
}
