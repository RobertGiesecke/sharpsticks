using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SharpSticks.App;

/// <summary>Replaces a file as a whole, so that a crash leaves either the old or the new one.</summary>
internal static class SafeWrite
{
	/// <summary>For a second: a busy PC can keep the reader that long.</summary>
	private const int Tries = 50;
	private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(20);

	/// <summary>
	/// Written next to the file and moved over it. While another program reads the old one, such as a backup or a
	/// virus scanner, Windows refuses that. Edits are saved all the time, so this happens, and is over in a moment.
	/// </summary>
	/// <param name="isPrivate">Nobody but the user may read it, wherever it is.</param>
	/// <param name="wait">Lets this time pass after each time it was refused. Null just waits.</param>
	/// <exception cref="IOException">It can't be written, or somebody keeps it open for longer.</exception>
	/// <exception cref="UnauthorizedAccessException">As above.</exception>
	public static void Replace(string path, string text, bool isPrivate = false, Action<TimeSpan>? wait = null)
	{
		var temporary = path + ".new";
		if (isPrivate)
		{
			WritePrivate(temporary, text);
		}
		else
		{
			File.WriteAllText(temporary, text);
		}

		for (var left = Tries;; left--)
		{
			try
			{
				File.Move(temporary, path, overwrite: true);
				return;
			}
			catch (Exception exception) when (left > 1 && exception is IOException or UnauthorizedAccessException)
			{
				(wait ?? Thread.Sleep)(Wait);
			}
		}
	}

	/// <summary>Writes a new file that only the user can read, from its first moment on.</summary>
	/// <exception cref="IOException">It can't be written.</exception>
	/// <exception cref="UnauthorizedAccessException">As above.</exception>
	public static void WritePrivate(string path, string text)
	{
		File.Delete(path);
		using var stream = OperatingSystem.IsWindows()
			? CreateOnWindows(path)
			: new(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
		using var writer = new StreamWriter(stream);
		writer.Write(text);
	}

	[SupportedOSPlatform("windows")]
	private static FileStream CreateOnWindows(string path)
	{
		using var user = WindowsIdentity.GetCurrent();
		var security = new FileSecurity();
		// Without what the folder gives to others.
		security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
		security.AddAccessRule(new(user.User!, FileSystemRights.FullControl, AccessControlType.Allow));
		return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, security);
	}
}
