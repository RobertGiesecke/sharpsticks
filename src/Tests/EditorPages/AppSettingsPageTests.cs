using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The settings of the app as the page changes them. The ways there are in <see cref="SettingsPageTests"/>, and what the app does with them in <see cref="EditorSettingsTests"/>.</summary>
public sealed class AppSettingsPageTests : StartsPageTestBase
{
	private const string Rider = @"C:\Rider\bin\rider64.exe";
	private const string Zed = @"C:\Zed\Zed.exe";

	private readonly FakePrograms _ForCode = new() { StartMenu = [Rider, Zed], There = { Rider, Zed } };
	private StartAtLoginFile? _Login;
	private IVersionPrograms? _Versions;

	private async Task<EditorPage> OpenAsync()
	{
		var page = await OpenAsync(string.Empty, Flight);
		var host = page.Host;
		_Login = new(Path.Combine(host.Folder, "login"));
		_Versions = ((SimulatedBuilds)host.Services.Builds!).ProgramsOf(host.Store);
		host.Services = host.Services with
		{
			Settings = new SettingsForEditor(host.Store.Settings, Path.Combine(host.Folder, "own packages"), new(_ForCode, static () => []), _Login),
			VersionPrograms = _Versions,
		};
		// Only a new connection has them.
		await page.ReloadAsync();
		await ShowAsync(page);
		return page;
	}

	/// <summary>The user installs or removes the tools for programs of versions. The made-up build reads that a moment later.</summary>
	private async Task InstallAsync(EditorPage page, bool sdk, bool native)
	{
		page.Host.SetBuild(more: $$""", "tools": { "sdk": {{(sdk ? "true" : "false")}}, "native": {{(native ? "true" : "false")}} }""");
		await page.UntilAsync(() => _Versions!.ToolsAsync(TestContext.Current.CancellationToken).Result is var tools && (tools.HasSdk, tools.HasNative) == (sdk, native));
	}

	private static async Task ShowAsync(EditorPage page)
	{
		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("#picker-list .row").Single(static row => row.One(".nm").Text == "Settings"));
		await page.UntilAsync(() => page.Has("#settings-kept-applied") && page.Has("#settings-programs-size") && page.Text("#settings-code-look") == "Look again");
	}

	private static HostSettings Stored(EditorPage page) => page.Host.Store.Settings.Current;

	private static string Folder(EditorPage page, string name, params string[] files)
	{
		var folder = Directory.CreateDirectory(Path.Combine(page.Host.Folder, "..", name)).FullName;
		foreach (var file in files)
		{
			File.WriteAllText(Path.Combine(folder, file), string.Empty);
		}

		return folder;
	}

	[Theory]
	[InlineData("applied")]
	[InlineData("automatic")]
	[InlineData("programs")]
	public async Task HowManyStay_IsStored_AndNoneIsRefused(string what)
	{
		var page = await OpenAsync();
		int Kept() => what switch { "applied" => Stored(page).KeptApplied, "automatic" => Stored(page).KeptAutomatic, _ => Stored(page).KeptPrograms };
		Assert.Equal($"{Kept()}", page.One($"#settings-kept-{what}").Value);

		await page.EnterAsync($"#settings-kept-{what}", "12");
		await page.UntilAsync(() => Kept() == 12);
		await page.EnterAsync($"#settings-kept-{what}", "0");

		// The page has what is stored a moment after the app.
		await page.UntilAsync(() => page.One($"#settings-kept-{what}").Value == "12");
		Assert.Equal(12, Kept());
		await page.FocusAsync($"#settings-kept-{what}");
		await page.PressAsync("Escape");
		Assert.False(page.Has("#settings"));
	}

	[Fact]
	public async Task TheSound_AndTheStartAtLogin_AreSwitched()
	{
		var page = await OpenAsync();
		Assert.True(page.One("#settings-sound").IsChecked);
		await page.ClickAsync("#settings-sound");
		await page.UntilAsync(() => !Stored(page).PlaysSound);

		Assert.False(page.One("#settings-login-on").IsChecked);
		await page.ClickAsync("#settings-login-on");
		await page.UntilAsync(() => _Login!.IsEnabled && page.One("#settings-login-on").IsChecked);

		// The menu of the icon has the same switch.
		await page.ShowWindowAsync(isInFront: false);
		_Login!.IsEnabled = false;
		await page.ShowWindowAsync(isInFront: true);
		await page.UntilAsync(() => !page.One("#settings-login-on").IsChecked);
	}

	[Theory]
	[InlineData(false, "the Start menu", "\"C:\\Program Files\\")]
	[InlineData(true, "your system’s menu", "/usr/bin/code ")]
	public async Task TheProgramForCode_IsAskedFor_InTheWordsOfTheSystem(bool isLinux, string menu, string example)
	{
		var page = await OpenAsync();
		page.Host.Services = page.Host.Services with { IsLinux = isLinux };
		await page.ReloadAsync();
		await ShowAsync(page);
		Assert.Contains($"These are in {menu}, or open", page.Text("#settings-code p"), StringComparison.Ordinal);
		Assert.StartsWith(example, page.One("#settings-code-command")["placeholder"], StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheProgramForCode_IsChosen_AndSaidIfItIsGone()
	{
		var page = await OpenAsync();
		string[] Choices() => [..page.All("#settings-code .check").Select(static choice => choice.One("span").Text)];
		PageElement Choice(string id) => page.One($"#settings-code input[value='{id}']");
		Assert.Equal(["The one you used last", "Rider", "Zed"], Choices()[..3]);
		Assert.True(page.All("#settings-code input").First().IsChecked);

		await page.ClickAsync(page.All("#settings-code .check").Single(static choice => choice.Text.StartsWith("Rider", StringComparison.Ordinal)).One("input"));
		await page.UntilAsync(() => Stored(page).CodeProgram is { Id: "rider", Path: Rider });
		Assert.Equal(["The one you used last", "Rider", "Zed"], Choices()[..3]);
		Assert.True(Choice("rider").IsChecked);

		_ForCode.There.Remove(Rider);
		await page.ClickAsync("#settings-code-look");
		await page.UntilAsync(() => page.Has("#settings-code-gone"));
		Assert.Equal("Rider isn’t on this PC anymore. Choose another program.", page.Text("#settings-code-gone"));

		await page.ClickAsync(page.All("#settings-code .check").First().One("input"));
		await page.UntilAsync(() => Stored(page).CodeProgram is null && !page.Has("#settings-code-gone"));
	}

	[Fact]
	public async Task AnOwnCommand_NeedsAWholePath()
	{
		var page = await OpenAsync();
		const string Failure = ".toast[data-about=failure]";
		Assert.True(page.One("#settings-code-save").IsDisabled);
		Assert.False(page.Has("#settings-code-remove"));

		await page.FillAsync("#settings-code-command", "editor.exe {file}");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has(Failure));
		Assert.Contains("whole path", page.Text(Failure), StringComparison.Ordinal);
		Assert.Equal("editor.exe {file}", page.One("#settings-code-command").Value);

		var command = $"\"{Path.Combine(Folder(page, "editor", "My Editor.exe"), "My Editor.exe")}\" {{file}}:{{line}}";
		await page.FillAsync("#settings-code-command", command);
		await page.ClickAsync("#settings-code-save");
		await page.UntilAsync(() => Stored(page).CodeCommand == command && !page.Has(Failure));
		Assert.True(page.One("#settings-code input[value=own]").IsChecked);

		await page.ClickAsync("#settings-code-remove");
		await page.UntilAsync(() => Stored(page).CodeCommand.Length == 0);
		Assert.Equal(string.Empty, page.One("#settings-code-command").Value);
		Assert.False(page.Has("#settings-code input[value=own]"));
	}

	[Fact]
	public async Task AFolderWithPackages_IsAdded_AndForgotten()
	{
		var page = await OpenAsync();
		string[] Rows() => [..page.All(".settings-folder").Select(static row => row.Text)];
		Assert.Contains("always used", Assert.Single(Rows()), StringComparison.Ordinal);

		var folder = Folder(page, "shared", "Contoso.Smooth.1.0.0.nupkg");
		await page.FillAsync("#settings-folder", folder);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Rows() is [_, var added] && added.Contains("1 package", StringComparison.Ordinal));
		Assert.Equal([folder], Stored(page).PackageFolders);
		Assert.Equal((folder, string.Empty), (page.One($".settings-folder[data-folder] .path-text")["title"], page.One("#settings-folder").Value));

		// What can't be used stays in the field.
		var nowhere = Path.Combine(folder, "nowhere");
		await page.FillAsync("#settings-folder", nowhere);
		await page.ClickAsync("#settings-add-folder");
		await page.UntilAsync(() => page.Text("#frame").Contains("There is no folder", StringComparison.Ordinal));
		Assert.Equal(nowhere, page.One("#settings-folder").Value);

		await page.ClickAsync(".settings-folder[data-folder] button");
		await page.UntilAsync(() => Rows().Length == 1);
		Assert.Empty(Stored(page).PackageFolders);
		Assert.True(Directory.Exists(folder));
	}

	/// <summary>What is missing is named, and looked for again when the user has installed it.</summary>
	[Fact]
	public async Task WithoutTheTools_NoProgramCanBeMade()
	{
		var page = await OpenAsync();
		await InstallAsync(page, sdk: true, native: false);
		await page.ClickAsync("#settings-close");
		await page.ReloadAsync();
		await ShowAsync(page);
		Assert.Contains("Desktop development with C++", page.Text("#settings-no-native"), StringComparison.Ordinal);
		Assert.False(page.Has("#settings-no-sdk"));

		await InstallAsync(page, sdk: false, native: false);
		await page.ClickAsync("#settings-no-native button");
		await page.UntilAsync(() => page.Has("#settings-no-sdk"));
		Assert.False(page.Has("#settings-no-native"));
		Assert.StartsWith("https://dotnet.microsoft.com", page.One("#settings-no-sdk a")["href"], StringComparison.Ordinal);
		Assert.All(page.All(".settings-make"), static make => Assert.True(make.IsDisabled));

		await InstallAsync(page, sdk: true, native: true);
		await page.ClickAsync("#settings-no-sdk button");
		await page.UntilAsync(() => !page.Has("#settings-no-sdk") && !page.Has("#settings-no-native"));
	}

	[Fact]
	public async Task AProgramOfAVersion_IsMade_Listed_AndDeleted()
	{
		var page = await OpenAsync();
		Assert.Equal("There are no programs yet.", page.Text("#settings-programs-size"));
		Assert.Contains("nothing was applied in this profile yet", page.One(".settings-make")["title"], StringComparison.Ordinal);
		await page.ClickAsync("#settings-close");

		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("#picker-list .row").Single(static row => row.One(".nm").Text == "Save a version…"));
		await page.TypeAsync("Good one");
		await page.PressAsync("Enter");
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.All("#pf-versions .pf-version").Any(static version => version.Text.Contains("Good one", StringComparison.Ordinal)));
		await page.ClickAsync(page.All("#pf-versions .pf-version").First(static version => version.Text.Contains("Good one", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Has("#ver-program-make"));
		await page.ClickAsync("#ver-program-make");
		await page.UntilAsync(() => page.Has("#ver-program-making"));
		await page.UntilAsync(() => page.Has("#ver-program-show"));
		Assert.Contains("native, 10.2 MB", page.Text("#ver-program"), StringComparison.Ordinal);

		await page.ClickAsync("#ver-program-all");
		await page.UntilAsync(() => page.Has(".settings-program"));
		Assert.Equal("1 program uses 10.2 MB.", page.Text("#settings-programs-size"));
		Assert.Contains("Good one", page.Text(".settings-program"), StringComparison.Ordinal);
		Assert.Contains("made for you", page.Text(".settings-program"), StringComparison.Ordinal);
		await page.ClickAsync(page.All(".settings-program button").Single(static button => button.Text == "Delete"));
		await page.UntilAsync(() => !page.Has(".settings-program") && page.Text("#settings-programs-size") == "There are no programs yet.");
	}
}