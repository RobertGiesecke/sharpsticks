namespace SharpSticks.Profiles;

// What is in MacroMore.cs.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		private void CheckMacro(MacroRouteDto macro, string path)
		{
			CheckSource(macro.Source, $"{path}.source");
			CheckActions(macro.OnPress, $"{path}.onPress");
			CheckActions(macro.OnRelease, $"{path}.onRelease");
			if (macro.Repeat is not { } repeat)
			{
				return;
			}

			switch (repeat)
			{
				case { How: MacroRepeatKind.Times, Times: null }:
					Error("value.missing", $"{path}.repeat", "This needs the number of times.");
					break;
				case { How: MacroRepeatKind.Times, Times: < 2 }:
					Error("value.range", $"{path}.repeat.times", "A macro that repeats runs at least 2 times.");
					break;
				case { How: not MacroRepeatKind.Times, Times: not null }:
					Error("value.unexpected", $"{path}.repeat.times", "Here the button says when it ends, so there is no number of times.");
					break;
			}

			CheckDuration(repeat.PauseMs, $"{path}.repeat.pauseMs");
			CheckNamed(repeat.Settings, SharedSettingTypes.Macros, $"{path}.repeat.settings");
		}

		private void CheckMacroStep(MacroActionDto action, string path)
		{
			switch (action)
			{
				case WaitHeldDto held:
					CheckNamed(held.Settings, SharedSettingTypes.Macros, $"{path}.settings");
					break;
				case WaitForPressDto wait:
					// Nothing else has a button that could be pressed again. A step in the settings of another one has no parts either.
					if (!IsInPressOfMacro(path))
					{
						Error("macro.next-press", path, "Only a macro can wait for the next press, in the steps for when its button is pressed.");
					}

					CheckDuration(wait.StartOverAfterMs, $"{path}.startOverAfterMs", allowZero: false);
					break;
				case WaitForReleaseDto:
					if (!IsInPressOfMacro(path))
					{
						Error("macro.release-wait", path, "Only a macro can wait until its button is let go, in the steps for when it is pressed.");
					}

					break;
				case MoveAxisDto move:
					CheckTarget(new AxisTargetDto { Output = move.Output, Axis = move.Axis }, path);
					CheckRange(move.To, -1, 1, $"{path}.to");
					CheckDuration(move.OverMs, $"{path}.overMs");
					break;
				case PlaySoundDto sound:
					if (string.IsNullOrWhiteSpace(sound.File))
					{
						Error("sound.file", $"{path}.file", "Choose a sound.");
					}
					else if (sound.File.AsSpan().IndexOfAny("/\\:") >= 0)
					{
						Error("sound.file", $"{path}.file", "A sound is a file beside the profile, so it has only a name and no folder.");
					}
					else if (!ProfileSounds.IsFileName(sound.File))
					{
						Error("sound.file", $"{path}.file", "A sound is a WAV, MP3 or FLAC file.");
					}

					CheckRange(sound.Volume, 0, 1, $"{path}.volume");
					break;
				case SayDto say:
					if (say.Text is null ? !path.StartsWith("layers[", StringComparison.Ordinal) : string.IsNullOrWhiteSpace(say.Text))
					{
						Error("say.text", $"{path}.text", "This needs a text. Only the steps of a mode can leave it out, and then say the name of the mode.");
					}

					CheckRange(say.Speed, 0, 10, $"{path}.speed", includeMin: false);
					break;
				case StartProgramDto start:
					if (string.IsNullOrWhiteSpace(start.Program))
					{
						Error("start.program", $"{path}.program", "Choose a program.");
					}
					// Not an error: it can be right on another PC, and all the rest works.
					else if (InputSynthesis.Calls.ProgramCall.WhyNot(new() { Program = start.Program }) is { } problem)
					{
						Warning("start.program.path", $"{path}.program", problem);
					}

					break;
				case StartProfileDto start:
					if (string.IsNullOrWhiteSpace(start.Profile))
					{
						Error("start.profile", $"{path}.profile", "Choose a profile.");
					}
					else if (ProfileIds.Comparer.Equals(start.Profile, _Document.Id))
					{
						Error("start.profile", $"{path}.profile", "This profile runs already. Choose another one.");
					}

					break;
			}
		}

		private static bool IsInPressOfMacro(string path) =>
			path.StartsWith("routes[", StringComparison.Ordinal) && path.Contains("].onPress[", StringComparison.Ordinal) && path.Count(static c => c == '.') == 1;

		private void CheckMouseMove(MouseMoveTargetDto move, string path)
		{
			CheckRange(move.Direction, 0, 360, $"{path}.direction", includeMax: false);
			CheckPositive(move.Speed, $"{path}.speed");
		}

		/// <summary>The axes of the mouse that a steady movement goes along. None for one that is no direction.</summary>
		private static IEnumerable<CircleControl> MouseControls(MouseMoveTargetDto move)
		{
			if (move.Direction % 180.0 != 0.0)
			{
				yield return CircleControl.Of(MouseAxis.X);
			}

			if ((move.Direction + 90.0) % 180.0 != 0.0)
			{
				yield return CircleControl.Of(MouseAxis.Y);
			}
		}
	}
}
