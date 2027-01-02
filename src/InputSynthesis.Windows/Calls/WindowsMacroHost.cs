using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.InputSynthesis.Windows.Calls;

/// <summary>Sounds, speech and programs with what Windows has. Another profile is for the app.</summary>
public sealed class WindowsMacroHost : IMacroHost
{
	public static readonly WindowsMacroHost Instance = new();

	public IReadOnlyList<string> Voices() => WindowsVoices.Names();

	public IPreparedCall? Prepare(MacroCall call) => call switch
	{
		PlaySoundCall sound => new WindowsSoundCall(sound).BeginReady(),
		SpeakCall speech => new WindowsSpeechCall(speech).BeginReady(),
		StartProgramCall program => new ProgramCall(program),
		_ => null,
	};
}