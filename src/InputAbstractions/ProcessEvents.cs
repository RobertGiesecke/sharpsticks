namespace SharpSticks.InputAbstractions;

/// <summary>
/// Conditions on another process, used as button sources:
/// <code>
/// var game = ProcessEvents.For("Infinity Battlescape.exe");
/// game.Focused.UseLayer(flight);            // layer held while the game is in front
/// game.Running.ComplexRoute(new() { OnPress = [...], OnRelease = [...] });
/// </code>
/// They are states, not events: a press is "started" / "got focus", a release "stopped" /
/// "lost focus". If the condition already holds when the runtime starts, it reads as
/// pressed on the first frame, so the profile catches up with the current situation.
/// </summary>
public sealed record ProcessEvents
{
	private ProcessEvents(string processName) => ProcessName = processName;

	/// <summary>
	/// Executable file name, compared case-insensitively; ".exe" may be left out.
	/// </summary>
	public string ProcessName { get; }

	public static ProcessEvents For(string processName)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(processName);
		return new(processName.Trim());
	}

	/// <summary>Pressed while at least one process with this name exists.</summary>
	public ProcessCondition Running => new() { ProcessName = ProcessName, Kind = ProcessConditionKind.Running };

	/// <summary>Pressed while the foreground window belongs to a process with this name.</summary>
	public ProcessCondition Focused => new() { ProcessName = ProcessName, Kind = ProcessConditionKind.Focused };
}

public enum ProcessConditionKind
{
	Running,
	Focused,
}

public sealed record ProcessCondition : IConditionSource
{
	public required string ProcessName { get; init; }
	public required ProcessConditionKind Kind { get; init; }

	/// <summary>
	/// Whether <paramref name="executableFileName"/> (e.g. "Game.exe") names this process,
	/// case-insensitively, with or without the ".exe" extension on either side.
	/// </summary>
	public bool Matches(ReadOnlySpan<char> executableFileName)
	{
		var expected = TrimExe(ProcessName.AsSpan());
		var actual = TrimExe(executableFileName);
		return expected.Equals(actual, StringComparison.OrdinalIgnoreCase);

		static ReadOnlySpan<char> TrimExe(ReadOnlySpan<char> name) =>
			name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
	}

	public IRuntimeCondition OpenCondition(IHostInputFactory? hostInput) =>
		hostInput?.OpenProcessCondition(this)
		?? throw new NotSupportedException(
			$"Process conditions ({ProcessName} {Kind}) are not supported on this platform.");

	public override string ToString() => $"{ProcessName} {Kind}";
}