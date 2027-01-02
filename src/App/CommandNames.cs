using SharpSticks.LinuxOutput;

namespace SharpSticks.App;

/// <summary>What the first argument can be.</summary>
internal static class CommandNames
{
	// RunnerCommand has "run" only together with its options.
	private static readonly string[] _All =
	[
		"run", "check", "editor", "help", DeviceArguments.Verb, SetupCommand.Verb, ButtonRelease.Verb, ListenProcess.Verb, StartLink.RemoveVerb, CustomCommand.Verb, PackageRequests.Verb,
	];

	/// <summary>The line before the help if there is no such command. Null if only what follows it is wrong, or if it is an option.</summary>
	public static string? SayUnknown(ReadOnlySpan<string> arguments) =>
		arguments is [var name, ..] && !name.StartsWith('-') && !_All.Contains(name) ? $"There is no command “{name}”." : null;

	/// <summary>
	/// Why this must not be started with sudo: it would leave files of root in the user's folder, where the user can't change them then.
	/// Somebody who has logged in as root has only that folder.
	/// </summary>
	/// <param name="arguments">Of the program.</param>
	/// <param name="isRoot">Whether it runs as root.</param>
	/// <param name="variable">Gives an environment variable.</param>
	/// <returns>Null if it may go on.</returns>
	public static string? WhyNotAsRoot(ReadOnlySpan<string> arguments, bool isRoot, Func<string, string?> variable) =>
		isRoot && (TrayOptions.FromArguments(arguments) is not null || arguments is ["run" or "editor" or CustomCommand.Verb or PackageRequests.Verb, ..]) && UserBehindRoot.Find(variable) is not null
			? "Start SharpSticks without sudo. Only setup needs it."
			: null;
}
