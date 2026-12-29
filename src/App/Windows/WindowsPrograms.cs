using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace SharpSticks.App.Windows;

/// <summary>The Start menu, and the programs that Windows offers for a kind of file. Only reads, and starts nothing.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsPrograms : IInstalledPrograms
{
	private const string FileKinds = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts";

	/// <summary>A shortcut has a few kilobytes.</summary>
	private const long MaxShortcut = 1 << 20;

	private static readonly EnumerationOptions _Everywhere = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };

	public IEnumerable<string> Shortcuts() =>
		// The user's own come first.
		((Environment.SpecialFolder[])[Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms])
		.Select(Environment.GetFolderPath).Where(Directory.Exists)
		.SelectMany(static folder => Directory.EnumerateFiles(folder, "*.lnk", _Everywhere).Order(StringComparer.OrdinalIgnoreCase))
		.Select(Target).OfType<string>();

	private static string? Target(string shortcut)
	{
		try
		{
			return new FileInfo(shortcut).Length <= MaxShortcut ? ShortcutFile.TargetOf(File.ReadAllBytes(shortcut)) : null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public IEnumerable<string> OpenersOf(string extension) =>
		Kinds(extension).Distinct(StringComparer.OrdinalIgnoreCase).Select(static kind => Text(Registry.ClassesRoot, $@"{kind}\shell\open\command", null))
			.Select(static command => command is null ? null : ProgramOf(command)).OfType<string>();

	/// <summary>The names under which Windows keeps how such a file is opened.</summary>
	private static IEnumerable<string> Kinds(string extension) =>
	[
		..new[] { Text(Registry.CurrentUser, $@"{FileKinds}\{extension}\UserChoice", "ProgId"), Text(Registry.ClassesRoot, extension, null) }.OfType<string>().Where(static kind => kind.Length > 0),
		..Names(Registry.CurrentUser, $@"{FileKinds}\{extension}\OpenWithProgids"),
		..Names(Registry.ClassesRoot, $@"{extension}\OpenWithProgids"),
	];

	/// <summary><c>"C:\Program Files\Editor\editor.exe" "%1"</c> gives the path. Null for one without a whole path.</summary>
	internal static string? ProgramOf(string command)
	{
		command = Environment.ExpandEnvironmentVariables(command.Trim());
		var end = command.StartsWith('"') ? command.IndexOf('"', 1) : command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) + 4;
		var path = end < 4 ? string.Empty : command[..end].Trim('"');
		return Path.IsPathFullyQualified(path) ? path : null;
	}

	private static string? Text(RegistryKey root, string key, string? name) => Read(root, key, opened => opened.GetValue(name) as string);

	private static string[] Names(RegistryKey root, string key) => Read(root, key, static opened => opened.GetValueNames()) ?? [];

	private static T? Read<T>(RegistryKey root, string key, Func<RegistryKey, T?> read) where T : class
	{
		try
		{
			using var opened = root.OpenSubKey(key);
			return opened is null ? null : read(opened);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
		{
			return null;
		}
	}

	public bool Exists(string path) => File.Exists(path);

	public string NameOf(string path)
	{
		try
		{
			return FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } name ? name.Trim() : Path.GetFileNameWithoutExtension(path);
		}
		catch (IOException)
		{
			return Path.GetFileNameWithoutExtension(path);
		}
	}
}
