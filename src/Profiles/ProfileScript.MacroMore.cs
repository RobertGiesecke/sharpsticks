namespace SharpSticks.Profiles;

// What is in MacroMore.cs.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		/// <summary>Settings of a ButtonMacroRoute.</summary>
		private IEnumerable<string?> MacroMore(MacroRouteDto macro)
		{
			yield return macro.Repeat is { } repeat ? Setting("Repeat", Repeat(repeat)) : null;
			yield return macro.OthersWait == true ? Setting("OthersWait", true) : null;
		}

		private string Repeat(MacroRepeatDto repeat)
		{
			var pause = repeat.PauseMs is { } milliseconds ? ScriptNames.Duration(milliseconds) : null;
			var again = repeat.How switch
			{
				MacroRepeatKind.Times => Call("MacroRepeat.Times", (repeat.Times ?? 1).ToString(Invariant), pause),
				MacroRepeatKind.WhileHeld => Call("MacroRepeat.WhileHeld", pause),
				_ => Call("MacroRepeat.UntilPressedAgain", pause),
			};
			return ChosenSettings(repeat.Settings) is { } settings ? $"{again} with {{ Follows = {settings} }}" : again;
		}

		/// <summary>The steps of MacroMore.cs.</summary>
		private string MacroStep(MacroActionDto action)
		{
			switch (action)
			{
				case WaitHeldDto held:
					return Call("WaitWhileHolding", ChosenSettings(held.Settings));
				case WaitForPressDto wait:
					return Call("WaitForNextPress", wait.StartOverAfterMs is { } late ? ScriptNames.Duration(late) : null);
				case WaitForReleaseDto:
					return "WaitForRelease()";
				case MoveAxisDto move:
					return Call(Target(new AxisTargetDto { Output = move.Output, Axis = move.Axis }) + ".MoveTo", ScriptNames.Number(move.To),
						move.OverMs is > 0.0 and var over ? ScriptNames.Duration(over) : null);
				case PlaySoundDto sound:
					_Notes.Add($"The sounds are in the folder “{ProfileSounds.Folder}” beside the profile. Copy it to where you start this script.");
					return Call("PlaySound", ScriptNames.Literal($"{ProfileSounds.Folder}/{sound.File}"), Argument("volume", sound.Volume), sound.WaitForEnd == true ? "waitForEnd: true" : null);
				case SayDto say:
					return Call("Say", ScriptNames.Literal(say.Text ?? string.Empty), Argument("voice", say.Voice is { } voice ? ScriptNames.Literal(voice) : null), Argument("speed", say.Speed),
						say.WaitForEnd == true ? "waitForEnd: true" : null);
				case StartProgramDto start:
					return Call("StartProgram", ScriptNames.Literal(start.Program), start.Arguments is { Length: > 0 } arguments ? ScriptNames.Literal(arguments) : null,
						Argument("folder", start.WorkingFolder is { Length: > 0 } folder ? ScriptNames.Literal(folder) : null));
				case StartProfileDto:
					throw new NotWrittenException("Only the app can start another profile.");
				case StopProfileDto:
					return "StopProfile()";
				default:
					throw Unknown(action);
			}
		}

		private static string MouseMove(MouseMoveTargetDto move) => move.Direction % 45.0 == 0.0
			? $"MouseMoveTarget.Towards(MouseMoveDirection.{(MouseMoveDirection)(int)(move.Direction / 45.0)}, {ScriptNames.Number(move.Speed)})"
			: $"new MouseMoveTarget {{ Direction = {ScriptNames.Number(move.Direction)}, Speed = {ScriptNames.Number(move.Speed)} }}";
	}
}
