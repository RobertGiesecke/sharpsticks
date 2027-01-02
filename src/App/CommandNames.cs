namespace SharpSticks.App;

/// <summary>What the first argument can be.</summary>
internal static class CommandNames
{
	// RunnerCommand has "run" only together with its options.
	private static readonly string[] _All =
	[
		"run", "check", "editor", "help", DeviceArguments.Verb, SetupCommand.Verb, ButtonRelease.Verb, ListenProcess.Verb, StartLink.RemoveVerb, CustomCommand.Verb,
	];

	/// <summary>The line before the help if there is no such command. Null if only what follows it is wrong, or if it is an option.</summary>
	public static string? SayUnknown(ReadOnlySpan<string> arguments) =>
		arguments is [var name, ..] && !name.StartsWith('-') && !_All.Contains(name) ? $"There is no command “{name}”." : null;
}
