namespace SharpSticks.App;

/// <summary>Where the system keeps which program opens links that begin with "sharpsticks:".</summary>
internal interface IStartLink
{
	/// <summary>The command that opens them. Null: none. Setting null removes everything that was registered.</summary>
	/// <exception cref="IOException">The system doesn't take it.</exception>
	/// <exception cref="UnauthorizedAccessException">The same.</exception>
	string? Command { get; set; }
}

/// <summary>For checks: SHARPSTICKS_LINK_FILE names a file that has the command. Nothing of the system is touched.</summary>
internal sealed class StartLinkFile(string path) : IStartLink
{
	public static StartLinkFile? FromEnvironment() =>
		Environment.GetEnvironmentVariable("SHARPSTICKS_LINK_FILE") is { Length: > 0 } path ? new(path) : null;

	public string? Command
	{
		get => File.Exists(path) ? File.ReadAllText(path) : null;
		set
		{
			if (value is null)
			{
				File.Delete(path);
			}
			else
			{
				File.WriteAllText(path, value);
			}
		}
	}
}

/// <summary>
/// The link "sharpsticks:", with which the page that the browser shows while the app doesn't run can start it. Any page
/// can have such a link, so it only does what a double-click on the program does, whatever stands behind the colon.
/// </summary>
//TODO: on Linux too, with a .desktop file that has MimeType=x-scheme-handler/sharpsticks. It waits for a Linux desktop to try it on.
internal static class StartLink
{
	public const string Scheme = "sharpsticks";
	public const string RemoveVerb = "remove-link";

	public static bool IsLink(string argument) => argument.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase);

	/// <summary>Without a place for the link itself, so that nothing of it gets to the program.</summary>
	public static string CommandOf(string executable) => $"\"{executable}\"";

	/// <summary>Registers this program. If that fails, only the button of that page does nothing, which it says.</summary>
	public static void Register(IStartLink link, string executable)
	{
		try
		{
			var command = CommandOf(executable);
			// Mostly it is there already.
			if (!IsSame(link.Command, command))
			{
				link.Command = command;
			}
		}
		catch (Exception exception) when (IsRefusal(exception))
		{
		}
	}

	/// <summary>Removes the link, unless it starts another copy of the program.</summary>
	/// <param name="link">Null where the system has none.</param>
	/// <param name="executable">This program.</param>
	/// <returns>What to say, and whether nothing of this program is left.</returns>
	public static (bool IsGone, string Message) Remove(IStartLink? link, string executable)
	{
		try
		{
			if (link?.Command is not { } command)
			{
				return (true, "The link sharpsticks: is not registered.");
			}

			if (!IsSame(command, CommandOf(executable)))
			{
				return (true, $"The link sharpsticks: starts another program and stays: {command}");
			}

			link.Command = null;
			return (true, "The link sharpsticks: is removed. It comes back when SharpSticks serves the editor again.");
		}
		catch (Exception exception) when (IsRefusal(exception))
		{
			return (false, $"The link sharpsticks: can't be removed: {exception.Message}");
		}
	}

	private static bool IsSame(string? one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

	private static bool IsRefusal(Exception exception) => exception is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}