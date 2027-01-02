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
	/// Executable file name, compared case-insensitively; ".exe" may be left out. With folders in front of it, as in
	/// <c>bin/game.exe</c>, only a program in these folders is meant, wherever they are. Both kinds of slashes are the same.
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

	/// <summary>Whether the name says in which folder the program is. Then its file name alone is not enough for <see cref="Matches"/>.</summary>
	public bool HasFolder => ProcessName.AsSpan().ContainsAny('/', '\\');

	/// <summary>
	/// Whether <paramref name="executable"/>, a file name such as "Game.exe" or a whole path, is this program,
	/// case-insensitively, with or without the ".exe" extension on either side.
	/// </summary>
	public bool Matches(ReadOnlySpan<char> executable)
	{
		var expected = TrimExe(ProcessName.AsSpan());
		var actual = TrimExe(executable);
		if (actual.Length > expected.Length)
		{
			// Only whole folders: "bin/game" is not in "cabin/game".
			if (actual[^(expected.Length + 1)] is not ('/' or '\\'))
			{
				return false;
			}

			actual = actual[^expected.Length..];
		}

		if (actual.Length != expected.Length)
		{
			return false;
		}

		for (var rest = expected; !rest.IsEmpty;)
		{
			var slash = rest.IndexOfAny('/', '\\');
			var length = slash < 0 ? rest.Length : slash;
			var start = expected.Length - rest.Length;
			if (!rest[..length].Equals(actual.Slice(start, length), StringComparison.OrdinalIgnoreCase)
			    || slash >= 0 && actual[start + length] is not ('/' or '\\'))
			{
				return false;
			}

			rest = slash < 0 ? default : rest[(slash + 1)..];
		}

		return true;

		static ReadOnlySpan<char> TrimExe(ReadOnlySpan<char> name) =>
			name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
	}

	public IRuntimeCondition OpenCondition(IHostInputFactory? hostInput) =>
		hostInput?.OpenProcessCondition(this)
		?? throw new NotSupportedException(
			$"Process conditions ({ProcessName} {Kind}) are not supported on this platform.");

	public override string ToString() => $"{ProcessName} {Kind}";
}