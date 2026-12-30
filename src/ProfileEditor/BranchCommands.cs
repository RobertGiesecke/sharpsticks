using Microsoft.AspNetCore.Components;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What a new branch starts as, if not as what is shown now.</summary>
/// <param name="Version">The kept version that it comes from. Null for another branch as it is now.</param>
/// <param name="Document">The state in that version.</param>
/// <param name="Label">What the user calls the version.</param>
public sealed record BranchStart(string? Version, ProfileDocument Document, string Label);

/// <summary>What can be done with the branches of the open profile. The page does it, and several of its parts offer it.</summary>
public sealed record BranchCommands
{
	/// <summary>Shows another branch in this window.</summary>
	public required EventCallback<string> Open { get; init; }

	/// <summary>Asks for the name of a new branch. Null starts it from now.</summary>
	public required EventCallback<BranchStart?> Ask { get; init; }

	/// <summary>Starts a new branch and shows it. Null starts it from now.</summary>
	public required EventCallback<(string Name, BranchStart? From)> Start { get; init; }

	public required EventCallback<(string Branch, string Name)> Rename { get; init; }
	public required EventCallback<string> Remove { get; init; }

	/// <summary>Shows what a branch has that the shown one doesn't, to take it over.</summary>
	public required EventCallback<string> Merge { get; init; }

	/// <summary>Shows another branch, and there what the one that is shown now would bring.</summary>
	public required EventCallback<string> MergeInto { get; init; }

	/// <summary>Something of another branch was taken over, out of this comparison with it.</summary>
	public required EventCallback<(string Branch, BranchState State)> Taken { get; init; }

	/// <summary>What another branch still has that isn't here isn't wanted here.</summary>
	public required EventCallback<(string Branch, BranchState State)> KeepRest { get; init; }

	/// <summary>Asks for the name of a new profile, which starts as a version.</summary>
	public required EventCallback<BranchStart> AskForProfile { get; init; }

	/// <summary>Gives the user this state as a file for another PC.</summary>
	public required EventCallback<ProfileDocument> ExportProfile { get; init; }

	/// <summary>Gives the user this state as a C# script.</summary>
	public required EventCallback<ProfileDocument> Export { get; init; }
}
