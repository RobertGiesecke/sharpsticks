using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The question whether a profile may start a program on this PC.</summary>
public static class ProgramPages
{
	public const string WhatProgramsCan = "A program can do everything on this PC that you can. Only allow what you know.";

	public static string Wants(int count) => count == 1 ? "This profile wants to start a program on this PC:" : "This profile wants to start programs on this PC:";

	/// <param name="work">The profile.</param>
	/// <param name="command">What it wants to start. The question shows all of it.</param>
	public static PickerPage Ask(Workspace work, ProgramPermission command)
	{
		return new()
		{
			// The command is at the end, so that nothing in its arguments can look like a part of the question.
			Title = $"May this profile start this on this PC{(command.WorkingFolder is { } folder ? $", in the folder {folder}" : null)}? {command.Command}",
			Note = WhatProgramsCan,
			IsFixed = true,
			StartsOnCancel = true,
			Items =
			[
				Answer("Allow on this PC", "until anything in the command changes", true),
				Answer("Don’t allow", "the step does nothing, and the rest of the profile works", false),
				PickerItem.Cancel with { Text = "Decide later" },
			],
		};

		PickerItem Answer(string text, string sub, bool isAllowed) => new()
		{
			Text = text, Sub = sub,
			Choose = () =>
			{
				_ = AnswerAsync(isAllowed);
				return null;
			},
		};

		async Task AnswerAsync(bool isAllowed)
		{
			try
			{
				await work.Calls!.AnswerAsync(command, isAllowed);
			}
			catch (HostException exception)
			{
				work.Say(exception.Message, NoticeKind.Bad);
			}
		}
	}
}
