using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.Profiles;

// What is in MacroMore.cs.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		private static MacroRouteDto WithMore(MacroRouteDto macro, ButtonMacroRoute route) => macro with { Repeat = ToRepeat(route.Repeat), OthersWait = Unless(route.OthersWait, false) };

		/// <returns>Null for one that runs once.</returns>
		private static MacroRepeatDto? ToRepeat(MacroRepeat? repeat)
		{
			if (repeat is null or { Kind: InputAbstractions.MacroRepeatKind.Once } or { Kind: InputAbstractions.MacroRepeatKind.Count, Count: < 2 })
			{
				return null;
			}

			return new()
			{
				How = repeat.Kind switch
				{
					InputAbstractions.MacroRepeatKind.Count => MacroRepeatKind.Times,
					InputAbstractions.MacroRepeatKind.WhileHeld => MacroRepeatKind.WhileHeld,
					_ => MacroRepeatKind.UntilPressedAgain,
				},
				Times = repeat.Kind == InputAbstractions.MacroRepeatKind.Count ? repeat.Count : null,
				//TODO: take the named settings over, once the exporter does that for the others. Until then their pause counts only here.
				PauseMs = repeat.PauseMs ?? repeat.Follows?.PauseMs,
			};
		}

		/// <returns>Null for everything else.</returns>
		private MacroActionDto? ToMacroStep(IMacroAction action) => action switch
		{
			Macros.HoldAction { HeldMs: null, Follows: null } => new WaitHeldDto(),
			Macros.HoldAction hold => new WaitDto { DurationMs = hold.HeldMs ?? hold.Follows!.HeldMs },
			Macros.NextPressAction next => new WaitForPressDto { StartOverAfterMs = next.StartOverAfter?.TotalMilliseconds },
			Macros.MoveAxisAction move when Target(move.Axis) is var target => new MoveAxisDto
			{
				Output = target.Output, Axis = target.Axis, To = Math.Clamp(move.Position, -1.0, 1.0), OverMs = move.Duration > TimeSpan.Zero ? move.Duration.TotalMilliseconds : null,
			},
			Macros.CallAction { Call: PlaySoundCall sound } call when Path.GetFileName(sound.File) is var file && ProfileSounds.IsFileName(file) => ToSound(sound, file, call.WaitsForEnd),
			Macros.CallAction { Call: SpeakCall say } call => new SayDto { Text = say.Text, Voice = say.Voice, Speed = Unless(say.Speed, 1.0), WaitForEnd = Unless(call.WaitsForEnd, false) },
			Macros.CallAction { Call: StartProgramCall start } => new StartProgramDto
			{
				Program = start.Program, Arguments = start.Arguments.Length > 0 ? start.Arguments : null, WorkingFolder = start.Folder is { Length: > 0 } folder ? folder : null,
			},
			Macros.CallAction { Call: StartProfileCall start } => new StartProfileDto { Profile = start.Profile },
			Macros.CallAction { Call: StopProfileCall } => new StopProfileDto(),
			_ => null,
		};

		private PlaySoundDto ToSound(PlaySoundCall sound, string file, bool waitsForEnd)
		{
			// An export takes no files of a script along.
			OriginNoteDto note = new() { Code = "sound.not-exported", Text = $"the file of the sound '{file}', which belongs in the folder '{ProfileSounds.Folder}' beside the profiles" };
			if (!_OwnNotes.Contains(note))
			{
				_OwnNotes.Add(note);
			}

			return new() { File = file, Volume = Unless(sound.Volume, 1.0), WaitForEnd = Unless(waitsForEnd, false) };
		}

		/// <inheritdoc cref="ToMacroStep"/>
		private static ButtonTargetDto? ToMouseMove(ButtonTarget target) =>
			target is MouseMoveTarget move ? new MouseMoveTargetDto { Direction = (move.Direction % 360.0 + 360.0) % 360.0, Speed = move.Speed } : null;
	}
}
