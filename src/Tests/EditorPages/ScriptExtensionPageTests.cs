namespace SharpSticks.Tests.EditorPages;

/// <summary>Extensions that the app packs from a script, and again after that has changed.</summary>
public sealed class ScriptExtensionPageTests : ExtensionsPageTestBase
{
	[Fact]
	public async Task AScript_IsPacked_AfterItsIdAndTheAnswer()
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, $"\"{PcPath.Of(@"C:\Scripts\mouse-assist.cs")}\"");
		await page.UntilAsync(() => Names(page) is ["Make a package from mouse-assist.cs"]);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.One("#picker-text").Value == "YourName.SharpSticks.MouseAssist");
		Assert.Contains("stays where it is", page.Text("#picker-note"), StringComparison.Ordinal);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Names(page) is ["Only Adding", "All profiles", "Cancel"]);
		Assert.Contains("runs its code", page.Text("#picker-note"), StringComparison.Ordinal);
		Assert.Empty(Requests("extensions.packScript"));

		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has("#ext-doing") && page.Text("#ext-doing") == "Packing the script…");
		await page.UntilAsync(() => Row(page, "YourName.SharpSticks.MouseAssist").Contains("pinned 1.0.1", StringComparison.Ordinal));
		var request = Assert.Single(Requests("extensions.packScript"));
		Assert.Equal(("YourName.SharpSticks.MouseAssist", PcPath.Of(@"C:\Scripts\mouse-assist.cs"), "profile"), (request["package"]!.GetValue<string>(), request["path"]!.GetValue<string>(), request["scope"]!.GetValue<string>()));
		Assert.Equal(("script mouse-assist.cs", PcPath.Of(@"C:\Scripts\mouse-assist.cs")), (page.Text("#ext-from"), page.One("#ext-from")["title"]));
		Assert.False(page.Has("#ext-stale"));
	}

	[Fact]
	public async Task AScriptThatHasChanged_IsPackedAgain_AndOneThatIsGoneIsNot()
	{
		await using var page = await OpenAsync();
		Assert.Contains("script changed", Row(page, "Old.Script"), StringComparison.Ordinal);
		await page.ClickAsync("[data-extension='Gone.Script']");
		await page.UntilAsync(() => page.Has("#ext-from"));
		Assert.Contains("gone", page.Text("#ext-from"), StringComparison.Ordinal);
		Assert.False(page.Has("#ext-pack-again"));

		await page.ClickAsync("[data-extension='Old.Script']");
		await page.UntilAsync(() => page.Has("#ext-stale"));
		Assert.Contains("The script changed since it was packed.", page.Text("#ext-stale"), StringComparison.Ordinal);
		await page.ClickAsync("#ext-pack-again");

		await page.UntilAsync(() => Row(page, "Old.Script").Contains("pinned 1.0.4", StringComparison.Ordinal) && !page.Has("#ext-stale"));
		Assert.Null(Assert.Single(Requests("extensions.packScript"))["path"]);
	}
}
