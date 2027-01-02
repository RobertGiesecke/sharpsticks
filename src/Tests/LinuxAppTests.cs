using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>What the app writes for a Linux desktop, with a temporary folder as the user's home.</summary>
public sealed class LinuxAppTests : IDisposable
{
	private readonly string _Home = Path.Combine(Path.GetTempPath(), $"sharpsticks-home-{Guid.NewGuid():N}");

	public void Dispose()
	{
		if (Directory.Exists(_Home))
		{
			Directory.Delete(_Home, recursive: true);
		}
	}

	[Fact]
	public void StartAtLogin_IsADesktopFile_InTheAutostartFolder()
	{
		var entry = new AutostartEntry(Path.Combine(_Home, ".config"), "/home/me/apps/sharpsticks/sharpsticks");
		Assert.False(entry.IsEnabled);

		entry.IsEnabled = true;
		var file = Path.Combine(_Home, ".config", "autostart", "sharpsticks.desktop");
		Assert.Equal(Path.GetFullPath(file), Path.GetFullPath(entry.File));
		Assert.Equal(
			"[Desktop Entry]\nType=Application\nName=SharpSticks\nComment=Runs joystick profiles with their programs\n"
			+ "Exec=\"/home/me/apps/sharpsticks/sharpsticks\" --at-login\nTerminal=false\n",
			File.ReadAllText(file));
		Assert.True(entry.IsEnabled);

		entry.IsEnabled = false;
		Assert.False(File.Exists(file));
		Assert.False(entry.IsEnabled);
		// Off twice is no error.
		entry.IsEnabled = false;
	}

	[Fact]
	public void AnEntryOfAnotherCopy_IsNotOurs_AndSwitchingOnTakesOver()
	{
		var config = Path.Combine(_Home, ".config");
		new AutostartEntry(config, "/old/sharpsticks").IsEnabled = true;
		var entry = new AutostartEntry(config, "/new/sharpsticks");
		Assert.False(entry.IsEnabled);

		entry.IsEnabled = true;
		Assert.True(entry.IsEnabled);
		Assert.False(new AutostartEntry(config, "/old/sharpsticks").IsEnabled);
	}

	[Fact]
	public void StartedWithoutTheEditor_TheEntryStartsItSo_AndEitherEntryCounts()
	{
		var config = Path.Combine(_Home, ".config");
		var with = new AutostartEntry(config, "/opt/sharp sticks", new());
		var without = new AutostartEntry(config, "/opt/sharp sticks", new() { HasEditor = false });

		without.IsEnabled = true;
		Assert.Contains("Exec=\"/opt/sharp sticks\" --no-editor --at-login", File.ReadAllLines(with.File));
		Assert.True(without.IsEnabled);
		Assert.True(with.IsEnabled);

		with.IsEnabled = true;
		Assert.Contains("Exec=\"/opt/sharp sticks\" --at-login", File.ReadAllLines(with.File));
		Assert.True(without.IsEnabled);

		without.IsEnabled = false;
		Assert.False(with.IsEnabled);
	}

	[Theory]
	[InlineData("")]
	[InlineData(" --no-editor")]
	public void AnEntryFromBeforeThereWasAnOptionForIt_StillCounts(string arguments)
	{
		var entry = new AutostartEntry(Path.Combine(_Home, ".config"), "/opt/sharpsticks");
		Directory.CreateDirectory(Path.GetDirectoryName(entry.File)!);
		File.WriteAllText(entry.File, $"[Desktop Entry]\nExec=\"/opt/sharpsticks\"{arguments}\n");
		Assert.True(entry.IsEnabled);
	}

	[Theory]
	[InlineData("/opt/sharpsticks", "\"/opt/sharpsticks\"")]
	[InlineData("/home/a b/sharp sticks", "\"/home/a b/sharp sticks\"")]
	[InlineData("/odd/$HOME`x`\"y\"\\z", "\"/odd/\\$HOME\\`x\\`\\\"y\\\"\\\\z\"")]
	[InlineData("/100%/sharpsticks", "\"/100%%/sharpsticks\"")]
	public void TheProgram_IsQuotedAsADesktopFileWantsIt(string path, string expected) => Assert.Equal(expected, AutostartEntry.Quote(path));

	[Theory]
	[InlineData("/home/me/.settings", "/home/me", "/home/me/.settings")]
	[InlineData(null, "/home/me", "/home/me/.config")]
	[InlineData("", "/home/me/", "/home/me/.config")]
	// Its specification says that a path that isn't a full one is to be ignored.
	[InlineData("settings", "/home/me", "/home/me/.config")]
	public void TheFolderForSettings_IsTheOneOfTheDesktop(string? xdgConfigHome, string home, string expected) =>
		Assert.Equal(expected, AutostartEntry.ConfigHomeOf(xdgConfigHome, home));

	[Fact]
	public void ASecondStart_ReadsWhereTheEditorOfTheFirstIs()
	{
		var first = new RunningEditorFile(Path.Combine(_Home, "run", "sharpsticks"));
		Assert.Null(first.Read());

		first.Write("http://127.0.0.1:5123/#token=abc");
		Assert.Equal("http://127.0.0.1:5123/#token=abc", new RunningEditorFile(Path.Combine(_Home, "run", "sharpsticks")).Read());
		// The next start of the app writes over what a crash left.
		first.Write("http://127.0.0.1:5124/#token=def");
		Assert.Equal("http://127.0.0.1:5124/#token=def", first.Read());

		first.Remove();
		Assert.Null(first.Read());
		first.Remove();
	}

	[Theory]
	[InlineData("/run/user/1000", "sharpsticks")]
	[InlineData(null, "sharpsticks-me")]
	[InlineData("", "sharpsticks-me")]
	public void TheAddressOfTheEditor_IsKeptWhereOnlyTheUserReads(string? runtimeFolder, string expectedName) =>
		Assert.Equal(expectedName, Path.GetFileName(RunningEditorFile.FolderOf(runtimeFolder, Path.GetTempPath(), "me")));
}
