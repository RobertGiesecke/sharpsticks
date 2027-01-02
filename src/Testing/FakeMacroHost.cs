using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.Testing;

/// <summary>Writes down what macros ask for, in place of doing it: no sound, no speech and no program in a test.</summary>
public sealed class FakeMacroHost : IMacroHost
{
	private readonly List<Call> _Calls = [];

	/// <summary>Every step that was made ready, in the order of the setup.</summary>
	public IReadOnlyList<Call> Calls => _Calls;

	/// <summary>What was started, in order.</summary>
	public List<MacroCall> Started { get; } = [];

	/// <summary>Says for each call what keeps it from working. Null: nothing.</summary>
	public Func<MacroCall, string?> ProblemOf { get; init; } = static _ => null;

	/// <summary>False for calls that this host doesn't know.</summary>
	public Func<MacroCall, bool> Knows { get; init; } = static _ => true;

	public IPreparedCall? Prepare(MacroCall call)
	{
		if (!Knows(call))
		{
			return null;
		}

		var prepared = new Call(this, call);
		_Calls.Add(prepared);
		return prepared;
	}

	public sealed class Call(FakeMacroHost host, MacroCall what) : IPreparedCall
	{
		public MacroCall What => what;
		public bool IsRunning { get; private set; }
		public int Cancels { get; private set; }
		public bool IsDisposed { get; private set; }
		public string? Problem => host.ProblemOf(what);

		public void Start()
		{
			IsRunning = true;
			host.Started.Add(what);
		}

		/// <summary>The sound or the text is over.</summary>
		public void End() => IsRunning = false;

		public void Cancel()
		{
			IsRunning = false;
			Cancels++;
		}

		public void Dispose() => IsDisposed = true;
	}
}