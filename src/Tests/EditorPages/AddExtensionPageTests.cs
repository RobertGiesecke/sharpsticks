namespace SharpSticks.Tests.EditorPages;

/// <summary>Adding an extension from nuget.org, from a file, or a new one, and packing a release of it.</summary>
public sealed class AddExtensionPageTests : ExtensionsPageTestBase
{
	[Fact]
	public async Task OneFromNuGetOrg_IsAddedAfterTheUserAgreed()
	{
		await using var page = await OpenAsync();
		Assert.Empty(Requests("extensions.search"));
		await page.ClickAsync("#ext-add");
		await page.UntilAsync(() => Names(page).Contains("Contoso.Levers"));
		Assert.Contains("Other.Tools", Names(page));
		Assert.DoesNotContain("Plain.Library", Names(page));
		Assert.Equal(["New extension…", "From a file…"], Names(page)[^2..]);

		await page.FillAsync("#picker-text", "zzz");
		await page.UntilAsync(() => page.Has("#picker-search") && page.Text("#picker-search").Contains("Nothing on nuget.org fits", StringComparison.Ordinal));
		await page.FillAsync("#picker-text", "remember");
		await page.UntilAsync(() => Names(page).Contains("Contoso.Levers"));
		await page.PressAsync("Enter");
		var note = page.Text("#picker-note");
		Assert.All(["Contoso.Levers 3.1.0", "made by contoso, from nuget.org", "Only add it if you trust them", "everything you can do"], part => Assert.Contains(part, note, StringComparison.Ordinal));
		Assert.Null(Version(page, "Contoso.Levers"));

		await page.PressAsync("Enter");
		await page.UntilAsync(() => Version(page, "Contoso.Levers") == "3.1.0" && Row(page, "Contoso.Levers").Contains("nuget.org", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("SharpSticks.Ours", "SharpSticks.Ours 1.0.0 is made by SharpSticks, from nuget.org. Its code can do everything you can do on this PC, and already runs while it is built.")]
	[InlineData("SharpSticks.Theirs", "SharpSticks.Theirs 1.0.0 is made by acme, from nuget.org. Only add it if you trust them. Its code can do everything you can do on this PC, and already runs while it is built. SharpSticks hasn’t checked it.")]
	public async Task OneThatIsOurs_IsAddedWithoutAWarning(string id, string note)
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, id);
		await page.UntilAsync(() => Names(page).Contains(id));
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(row => row.One(".nm").Text == id));
		Assert.Equal(note, page.Text("#picker-note"));
	}

	/// <summary>A path says something about the user, so it is never searched for.</summary>
	[Fact]
	public async Task APackageFile_IsAddedByItsPath_WhichIsNotSentToNuGetOrg()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#ext-add");
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.One(".nm").Text == "From a file…"));
		Assert.Contains("whole path", page.Text("#picker-none"), StringComparison.Ordinal);
		await page.FillAsync("#picker-text", "Other.Pack.1.2.3.nupkg");
		Assert.Empty(Names(page));

		await page.FillAsync("#picker-text", $"\"{PcPath.Of(@"C:\packs\Other.Pack.1.2.3.nupkg")}\"");
		await page.UntilAsync(() => Names(page) is ["Add Other.Pack.1.2.3.nupkg"]);
		await page.PassAsync(2000);
		Assert.DoesNotContain(Requests("extensions.search"), static request => request.ToJsonString().Contains("packs", StringComparison.Ordinal));
		await page.PressAsync("Enter");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => Row(page, "Other.Pack").Contains("pinned 1.2.3", StringComparison.Ordinal));
	}

	[Fact]
	public async Task ANewOne_NeedsAFreeId()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#ext-add");
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.One(".nm").Text == "New extension…"));
		await page.UntilAsync(() => page.One("#picker-text").Value == "YourName.SharpSticks.Adding" && Names(page) is ["Create YourName.SharpSticks.Adding"]);

		await page.FillAsync("#picker-text", "mine.extensions");
		await page.UntilAsync(() => Names(page) is [] && page.Has("#picker-none") && page.Text("#picker-none").Contains("already", StringComparison.Ordinal));
		await page.FillAsync("#picker-text", "no spaces please");
		await page.UntilAsync(() => Names(page) is [] && page.Has("#picker-none") && page.Text("#picker-none") is not ("" or "Checking…"));
		Assert.Empty(Requests("extensions.create"));
	}

	[Fact]
	public async Task ARelease_IsPackedOnce()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("[data-extension='Mine.Extensions']");
		await page.UntilAsync(() => page.Has("#ext-pack"));

		await page.ClickAsync("#ext-pack");
		await page.UntilAsync(() => page.Has("#ext-doing") && page.Text("#ext-doing") == "Packing a release…");
		Assert.True(page.One("#ext-remove").IsDisabled);
		await page.UntilAsync(() => page.All(".toast .toast-text").Any(static toast => toast.Text.Contains("1.0.0 is packed", StringComparison.Ordinal)));
		await page.UntilAsync(() => !page.One("#ext-pack").IsDisabled);
		await page.ClickAsync("#ext-pack");
		await page.UntilAsync(() => page.Has("#ext-failure") && page.Text("#ext-failure").Contains("was packed before", StringComparison.Ordinal));
	}
}
