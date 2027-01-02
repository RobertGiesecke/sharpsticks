namespace SharpSticks.InputSynthesis.Calls;

/// <summary>
/// Does what steps of macros ask for. Whoever runs a setup can give its own one in <c>BuildOptions.MacroHost</c>, otherwise it is the one of
/// the platform. A setup without such steps never asks for it, so it isn't in the program then.
/// </summary>
public interface IMacroHost
{
	/// <summary>Called once for each step while the runtime is built. What takes long, such as reading a file, belongs on another thread.</summary>
	/// <returns>Null if this host knows nothing of this kind.</returns>
	IPreparedCall? Prepare(MacroCall call);

	/// <summary>The names that a <see cref="SpeakCall"/> can choose from, for an editor. Can take a moment, so not for the frame loop.</summary>
	IReadOnlyList<string> Voices() => [];
}

/// <summary>A call that is ready to go. The runtime disposes it at its end, and then it stops what it still does.</summary>
public interface IPreparedCall : IDisposable
{
	/// <summary>
	/// On the frame loop, so it has to return at once and shouldn't allocate: the work is for another thread. While the last one still runs, it
	/// starts over.
	/// </summary>
	void Start();

	/// <summary>From <see cref="Start"/> on, until the sound or the text is over. Read by the frame loop, for a step that waits for the end.</summary>
	bool IsRunning { get; }

	/// <summary>Ends it. On the frame loop too.</summary>
	void Cancel();

	/// <summary>What keeps it from working, as a sentence for the user. Null if nothing does. Read from any thread.</summary>
	string? Problem { get; }
}