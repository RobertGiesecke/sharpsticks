using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.OutputAbstractions;

// What steps of macros ask of the host: sounds, speech, programs and profiles. Only such a step asks for the host at all, so without one
// nothing of it is in a program.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	private readonly IMacroHost? _GivenMacroHost;
	private readonly IOutputDeviceFactory? _MacroHostFactory;
	private IMacroHost? _MacroHost;
	private List<PreparedStep>? _Calls;

	/// <summary>False for one that only shows or tries something.</summary>
	private readonly bool _OpensExtensions;

	/// <summary>A step wants this runtime to end.</summary>
	private bool _IsStopWanted;

	private sealed class PreparedStep(MacroCall call, IPreparedCall prepared) : IReportsProblem, IDisposable
	{
		public MacroCall Call => call;
		public string? Problem => prepared.Problem;
		public void Dispose() => prepared.Dispose();
	}

	IPreparedCall? IRuntimeContext.Prepare(MacroCall call)
	{
		if (!_OpensExtensions)
		{
			return null;
		}

		_MacroHost ??= _GivenMacroHost ?? _MacroHostFactory?.CreateMacroHost();
		var prepared = _MacroHost?.Prepare(call) ?? call switch
		{
			StopProfileCall => new StopCall(this),
			StartProfileCall other => new ImpossibleCall($"Only the SharpSticks app can start the profile '{other.Profile}'."),
			PlaySoundCall => new ImpossibleCall("Sounds can't be played here."),
			SpeakCall => new ImpossibleCall("Nothing can speak here."),
			_ => new ImpossibleCall("Programs can't be started here."),
		};
		(_Calls ??= new()).Add(new(call, prepared));
		return prepared;
	}

	/// <summary>Ends <see cref="Run"/> after this frame.</summary>
	private sealed class StopCall(Runtime<TInputDevice, TOutputDevice> runtime) : IPreparedCall
	{
		public bool IsRunning => false;
		public string? Problem => null;

		public void Start()
		{
			runtime._IsStopWanted = true;
			// The loop looks at this after each frame already, so a setup without such a step pays nothing.
			runtime._AreWaitHandlesStale = true;
		}

		public void Cancel()
		{
		}

		public void Dispose()
		{
		}
	}

	/// <summary>Sounds and texts end with the runtime.</summary>
	private void DisposeCalls()
	{
		foreach (var call in _Calls ?? [])
		{
			call.Dispose();
		}

		_Calls = null;
	}
}