using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Asks in a terminal which programs the steps of a profile may start on this PC, where there is no editor to do it.</summary>
internal static class ProgramRequests
{
	/// <summary>What nobody has allowed yet, also what was refused: whoever runs this command may have changed their mind.</summary>
	public static ImmutableArray<ProgramPermission> Open(IProgramPermissions permissions, ProfileDocument profile) =>
		[..ProgramPermission.In(profile).Where(command => permissions.Find(command) != true)];

	/// <param name="permissions">Has the answers.</param>
	/// <param name="commands">Those of <see cref="Open"/>.</param>
	/// <param name="isAgreed">Says yes without asking, for a script.</param>
	/// <param name="input">Where the answer is typed.</param>
	/// <param name="output">Where the question is written.</param>
	/// <returns>Whether all of them may start now.</returns>
	public static bool Ask(IProgramPermissionStore permissions, ImmutableArray<ProgramPermission> commands, bool isAgreed, TextReader input, TextWriter output)
	{
		var isAllowed = true;
		foreach (var command in commands)
		{
			output.WriteLine("This profile wants to start a program:");
			output.WriteLine($"    {command.Command}");
			if (command.WorkingFolder is { } folder)
			{
				output.WriteLine($"    in {folder}");
			}

			output.WriteLine("It can do everything you can do on this PC. Another command is asked about again.");
			if (isAgreed || PackageRequests.IsYes("Allow this command on this PC?", input, output))
			{
				permissions.Set(command with { IsAllowed = true });
				output.WriteLine("Allowed.");
			}
			else
			{
				isAllowed = false;
				output.WriteLine("Nothing was changed.");
			}
		}

		return isAllowed;
	}
}
