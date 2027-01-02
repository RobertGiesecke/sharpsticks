using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>The app with the tray icon, started with and without the editor. No server here ever listens, and no browser opens.</summary>
public sealed class TrayEditorTests : IDisposable
{
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks tray").FullName;
	private int _Created;

	private string Page => Path.Combine(_Home, "page");

	public void Dispose() => Directory.Delete(_Home, recursive: true);

	private TrayEditor Start(params string[] arguments) => new(TrayOptions.FromArguments(arguments)!, () =>
	{
		_Created++;
		return new EditorServer(Page, new ProfileStore(new(Path.Combine(_Home, "profiles")), static () => null));
	});

	private void AddPage()
	{
		Directory.CreateDirectory(Page);
		File.WriteAllText(Path.Combine(Page, "index.html"), "<html></html>");
	}

	[Fact]
	public void TheEditor_IsLeftOutOnlyWithTheOption()
	{
		Assert.True(TrayOptions.FromArguments([])!.HasEditor);
		Assert.False(TrayOptions.FromArguments(["--no-editor"])!.HasEditor);
		Assert.True(TrayOptions.FromArguments(["--at-login"]) is { HasEditor: true, IsAtLogin: true });
		Assert.True(TrayOptions.FromArguments(["--no-editor", "--at-login"]) is { HasEditor: false, IsAtLogin: true });
	}

	[Theory]
	[InlineData("--no-editor", "--no-editor")]
	[InlineData("--no-editor", "editor")]
	[InlineData("editor", "--no-editor")]
	[InlineData("run", "profile.json", "--no-editor")]
	[InlineData("--no-editor", "run", "profile.json")]
	[InlineData("--No-Editor")]
	[InlineData("--no-editor=true")]
	[InlineData("")]
	public void TheOption_StandsAlone(params string[] arguments) => Assert.Null(TrayOptions.FromArguments(arguments));

	[Theory]
	[InlineData("\"C:\\Sharp Sticks\\sharpsticks.exe\"", true)]
	[InlineData("\"c:\\sharp sticks\\SharpSticks.exe\" --no-editor", true)]
	[InlineData("\"C:\\Sharp Sticks\\sharpsticks.exe\" editor", false)]
	[InlineData("\"C:\\Old\\sharpsticks.exe\" --no-editor", false)]
	[InlineData("", false)]
	[InlineData(null, false)]
	public void StartAtLogin_IsOn_WithAndWithoutTheEditor(string? entry, bool expected) =>
		Assert.Equal(expected, TrayOptions.IsCommandOf("\"C:\\Sharp Sticks\\sharpsticks.exe\"", entry, StringComparison.OrdinalIgnoreCase));

	[Fact]
	public void StartAtLogin_StartsTheAppAsItRuns()
	{
		Assert.Equal("\"a.exe\"", TrayOptions.FromArguments([])!.CommandOf("\"a.exe\""));
		Assert.Equal("\"a.exe\" --no-editor", TrayOptions.FromArguments(["--no-editor"])!.CommandOf("\"a.exe\""));
	}

	[Fact]
	public void WithTheOption_NoServerIsMade_WhateverTheUserDoes()
	{
		AddPage();
		using var editor = Start("--no-editor");

		editor.Open();
		editor.Open(EditorServer.SettingsPage);
		Assert.Equal("SharpSticks is already running, without the editor.", editor.OnSecondStart(wantsEditor: true));
		Assert.Equal("SharpSticks is already running, without the editor.", editor.OnSecondStart(wantsEditor: false));

		Assert.Equal(0, _Created);
		Assert.Null(editor.Server);
		Assert.False(editor.CanOpen);
		Assert.Equal("Open &editor (started with --no-editor)", editor.MenuText);
	}

	[Fact]
	public void WithoutTheOption_TheEditorIsThere()
	{
		AddPage();
		using var editor = Start();

		Assert.Equal(1, _Created);
		Assert.True(editor.CanOpen);
		Assert.Equal("Open &editor", editor.MenuText);
		// Who starts a second one without the editor doesn't want to see it.
		Assert.StartsWith("SharpSticks is already running.", editor.OnSecondStart(wantsEditor: false), StringComparison.Ordinal);
	}

	[Fact]
	public void AnAppWithoutThePage_CanNotOpenIt()
	{
		using var editor = Start();

		Assert.False(editor.CanOpen);
		editor.Open();
		Assert.StartsWith("SharpSticks is already running.", editor.OnSecondStart(wantsEditor: true), StringComparison.Ordinal);
	}
}