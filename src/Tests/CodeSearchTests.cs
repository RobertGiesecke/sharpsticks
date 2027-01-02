using System.Collections.Immutable;
using System.Runtime.Versioning;
using System.Text;
using SharpSticks.App;
using SharpSticks.App.Windows;

namespace SharpSticks.Tests;

/// <summary>What is installed, as a test says it.</summary>
internal sealed class FakePrograms : IInstalledPrograms
{
	public string[] StartMenu { get; set; } = [];
	public Dictionary<string, string[]> Openers { get; } = [];
	public HashSet<string> There { get; } = [];

	public IEnumerable<string> Shortcuts() => StartMenu;
	public IEnumerable<string> OpenersOf(string extension) => Openers.GetValueOrDefault(extension) ?? [];
	public bool Exists(string path) => There.Contains(path);
	public string NameOf(string path) => $"Name of {path.Split('\\')[^1]}";
}

/// <summary>Which programs are found for the user's code, and what they are started with. None of them is started.</summary>
public sealed class CodeSearchTests
{
	private const string Rider = @"C:\Rider\bin\rider64.exe";
	private const string OldRider = @"C:\Old\bin\rider64.exe";
	private const string Zed = @"C:\Zed\Zed.exe";
	private const string ZedLauncher = @"C:\Zed\bin\zed.exe";
	private const string Studio = @"D:\vs\devenv.exe";
	private const string Pad = @"C:\Pad\pad.exe";

	private readonly FakePrograms _System = new();

	private CodeSearch Search(params ImmutableArray<InstalledProgram> usual)
	{
		var search = new CodeSearch(_System, () => usual);
		search.Search();
		return search;
	}

	private static InstalledProgram Default => new() { Id = CodePrograms.Default, Name = "Default program", Path = "shell:open", OpensSolution = true };

	[Fact]
	public void ShortcutsAndOpeners_AreFoundOnce()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has them.");
		_System.StartMenu = [@"C:\Tools\calc.exe", Zed, Rider];
		_System.Openers[".sln"] = [OldRider, Studio, @"C:\Common\VSLauncher.exe", @"C:\Gone\gone.exe"];
		_System.Openers[".cs"] = [Studio, Pad, @"\\server\share\Code.exe", @"\\server\share\pad.exe"];
		_System.There.UnionWith([@"C:\Tools\calc.exe", Zed, ZedLauncher, Rider, OldRider, Studio, Pad, @"C:\Common\VSLauncher.exe", @"\\server\share\Code.exe", @"\\server\share\pad.exe"]);

		Assert.Equal(
			[("zed", ZedLauncher, false), ("rider", Rider, true), ($"app:{Studio}", Studio, true), ($"app:{Pad}", Pad, false), (CodePrograms.Default, "shell:open", true)],
			Search(Default).All(HostSettings.Default).Select(static program => (program.Id, program.Path, program.OpensSolution)));
	}

	[Fact]
	public void TheChosenOne_ComesFirst_WhateverWasUsedLast()
	{
		_System.StartMenu = [Zed, Rider];
		_System.There.UnionWith([Zed, Rider]);
		var settings = HostSettings.Default with { CodeProgram = new() { Id = "rider", Name = "Rider", Path = Rider, OpensSolution = true } };
		Assert.Equal([("rider", true), ("zed", false)], Search().All(settings).Select(static program => (program.Id, program.IsChosen)));
		Assert.Equal([(CodePrograms.Default, true), ("zed", false), ("rider", false)],
			Search(Default).All(settings with { CodeProgram = new() { Id = CodePrograms.Default } }).Select(static program => (program.Id, program.IsChosen)));

		var root = Directory.CreateTempSubdirectory("sharpsticks programs").FullName;
		try
		{
			File.WriteAllText(Path.Combine(root, ".open-with"), "zed");
			Assert.Equal(["zed", "rider"], Ids(HostSettings.Default));
			Assert.Equal(["rider", "zed"], Ids(settings));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}

		IEnumerable<string> Ids(HostSettings current) => new CustomCode(root, "1.0.0", () => Search().All(current), static (_, _) => { }).Programs().Select(static program => program.Id);
	}

	/// <summary>Nothing is searched to open code: the path is stored with the choice.</summary>
	[Fact]
	public void TheChosenOne_IsKnownWithoutASearch_UntilItIsGone()
	{
		_System.There.UnionWith([Pad, Rider, OldRider]);
		var search = new CodeSearch(_System, static () => [new() { Id = "rider", Name = "Rider", Path = OldRider, OpensSolution = true }]);
		var settings = HostSettings.Default with { CodeProgram = new() { Id = $"app:{Pad}", Name = "Pad", Path = Pad } };
		Assert.Equal([Pad, OldRider], search.All(settings).Select(static program => program.Path));
		Assert.Equal([Rider], search.All(settings with { CodeProgram = new() { Id = "rider", Path = Rider } }).Select(static program => program.Path));

		_System.There.ExceptWith([Pad, Rider]);
		Assert.Equal([(OldRider, false)], search.All(settings).Select(static program => (program.Path, program.IsChosen)));
		Assert.Equal([(OldRider, true)], search.All(settings with { CodeProgram = new() { Id = "rider", Path = Rider } }).Select(static program => (program.Path, program.IsChosen)));
	}

	[Fact]
	public void EachProgram_GetsTheLineItsOwnWay()
	{
		var folder = Path.Combine(Path.GetTempPath(), "code");
		var solution = Path.Combine(folder, "My.slnx");
		var file = Path.Combine(folder, "Extensions", "Chord.cs");
		Assert.Equal([folder, "-g", $"{file}:7"], Arguments("vscode", folder));
		Assert.Equal([solution, "--line", "7", file], Arguments("rider", solution));
		Assert.Equal([folder, "--file", Path.Combine("Extensions", "Chord.cs"), "--caret", "7:1"], Arguments("passenger", solution));
		Assert.Equal([folder, $"{file}:7"], Arguments("zed", folder));
		Assert.Equal([file], Arguments("app:pad", folder));
		Assert.Null(Arguments("app:studio", solution));

		IReadOnlyList<string>? Arguments(string id, string opened) =>
			CodePrograms.ArgumentsFor(new() { Id = id, Name = id, Path = id, OpensSolution = opened == solution }, opened, file, 7);
	}

	[Theory]
	[InlineData("\"C:\\My Pad\\pad.exe\" \"%1\"", @"C:\My Pad\pad.exe")]
	[InlineData(@"C:\My Pad\pad.exe %1", @"C:\My Pad\pad.exe")]
	[InlineData("pad.exe %1", null)]
	[InlineData("\"C:\\cut", null)]
	[InlineData("", null)]
	[SupportedOSPlatform("windows")]
	public void TheProgram_IsReadFromTheCommandOfAFileKind(string command, string? expected)
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Paths of Windows");
		Assert.Equal(expected, WindowsPrograms.ProgramOf(command));
	}

	[Fact]
	[SupportedOSPlatform("windows")]
	public void AShortcut_IsReadWithoutTheShell()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Shortcuts of Windows");
		Assert.Equal(Rider, ShortcutFile.TargetOf(Shortcut(Rider, isUnicode: false)));
		Assert.Equal(@"C:\Zoë 時\Zed.exe", ShortcutFile.TargetOf(Shortcut(@"C:\Zoë 時\Zed.exe", isUnicode: true)));
		var whole = Shortcut(Rider, isUnicode: true);
		// Wherever it is cut off, it leads nowhere or to the same place, and nothing is thrown.
		Assert.All(Enumerable.Range(0, whole.Length), length => Assert.True(ShortcutFile.TargetOf(whole.AsSpan(0, length)) is null));
		Assert.Null(ShortcutFile.TargetOf(Encoding.UTF8.GetBytes(new string('x', 500))));

		static byte[] Shortcut(string path, bool isUnicode)
		{
			var ansi = Encoding.Latin1.GetBytes(isUnicode ? "?\0" : path + "\0");
			var unicode = Encoding.Unicode.GetBytes(path + "\0");
			var header = isUnicode ? 0x24 : 0x1C;
			using var file = new MemoryStream();
			using var writer = new BinaryWriter(file);
			writer.Write(0x4C);
			writer.Write(new byte[16]);
			// An id list, and the part with the path.
			writer.Write(0x3);
			writer.Write(new byte[0x4C - 0x18]);
			writer.Write((ushort)4);
			writer.Write(0);
			writer.Write(header + ansi.Length + 1 + (isUnicode ? unicode.Length + 2 : 0));
			writer.Write(header);
			writer.Write(1);
			writer.Write(0);
			writer.Write(header);
			writer.Write(0);
			writer.Write(header + ansi.Length);
			if (isUnicode)
			{
				writer.Write(header + ansi.Length + 1);
				writer.Write(header + ansi.Length + 1 + unicode.Length);
			}

			writer.Write(ansi);
			writer.Write((byte)0);
			if (isUnicode)
			{
				writer.Write(unicode);
				writer.Write((ushort)0);
			}

			return file.ToArray();
		}
	}
}
