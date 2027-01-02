using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.Profiles;

// What is in MacroMore.cs.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		/// <summary>Only called for a macro that repeats or lets others wait.</summary>
		private ButtonMacroRoute WithMore(ButtonMacroRoute route, MacroRouteDto macro) => route with
		{
			Repeat = macro.Repeat is { } repeat ? ToRepeat(repeat) : MacroRepeat.Once, OthersWait = macro.OthersWait == true,
		};

		private MacroRepeat ToRepeat(MacroRepeatDto repeat) => new()
		{
			Kind = repeat.How switch
			{
				MacroRepeatKind.Times => InputAbstractions.MacroRepeatKind.Count,
				MacroRepeatKind.WhileHeld => InputAbstractions.MacroRepeatKind.WhileHeld,
				MacroRepeatKind.UntilPressedAgain => InputAbstractions.MacroRepeatKind.UntilPressedAgain,
				_ => throw Unknown(repeat),
			},
			Count = repeat.Times ?? 1,
			PauseMs = repeat.PauseMs,
			Follows = Chosen<MacroTimes>(repeat.Settings),
		};

		/// <summary>The steps of <see cref="ToMacroStep"/>.</summary>
		private static bool IsMacroStep(MacroActionDto action) =>
			action is WaitHeldDto or WaitForPressDto or WaitForReleaseDto or MoveAxisDto or PlaySoundDto or SayDto or StartProgramDto or StartProfileDto or StopProfileDto;

		/// <param name="action">The step.</param>
		/// <param name="mode">The mode whose step it is, for a <see cref="SayDto"/> without a text. Null in a macro.</param>
		private IMacroAction ToMacroStep(MacroActionDto action, LayerDto? mode) => action switch
		{
			WaitHeldDto => Macros.WaitWhileHolding(),
			WaitForPressDto wait => Macros.WaitForNextPress(Duration(wait.StartOverAfterMs)),
			WaitForReleaseDto => Macros.WaitForRelease(),
			MoveAxisDto move => Target(new AxisTargetDto { Output = move.Output, Axis = move.Axis }).MoveTo(move.To, Duration(move.OverMs) ?? TimeSpan.Zero),
			//TODO: a program that was made for one version of a profile has no sounds beside it yet, because nothing copies them there.
			PlaySoundDto sound => Macros.PlaySound(Path.Combine(profile.SoundFolder ?? Path.Combine(AppContext.BaseDirectory, ProfileSounds.Folder), sound.File), sound.Volume ?? 1.0, sound.WaitForEnd == true),
			SayDto say => Macros.Say(say.Text ?? (mode is null ? string.Empty : MacroStepEdits.NameOf(mode)), say.Voice, say.Speed ?? 1.0, say.WaitForEnd == true),
			StartProgramDto start => Macros.StartProgram(start.Program, start.Arguments ?? string.Empty, start.WorkingFolder),
			StartProfileDto start => Macros.StartProfile(start.Profile),
			StopProfileDto => Macros.StopProfile(),
			_ => throw Unknown(action),
		};

		private static ButtonTarget ToMouseMove(MouseMoveTargetDto move) => new MouseMoveTarget { Direction = move.Direction, Speed = move.Speed };
	}
}
