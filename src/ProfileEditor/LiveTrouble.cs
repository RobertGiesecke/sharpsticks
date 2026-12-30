using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the user can do about it.</summary>
public enum LiveTroubleHelp
{
	None,
	ShowProblems,
	ShowError,
	ShowPackage,
	ShowDevice,
	TryAgain,
}

/// <summary>Why the page shows no live inputs, as a sentence, and the way out of it.</summary>
public sealed record LiveTrouble(string Text, LiveTroubleHelp Help = LiveTroubleHelp.None)
{
	/// <summary>Everything that was said about it, if the sentence has only the first line of that.</summary>
	public string? Details { get; init; }

	/// <summary>Why nothing of the profile is read. Null if there are values, or if there could be some in a moment.</summary>
	public static LiveTrouble? Of(LiveValues? values, Workspace work) => values switch
	{
		null => null,
		{ Obstacle: { } obstacle } => obstacle.Kind switch
		{
			WatchObstacleKind.Missing => new("No live inputs: the file of this profile is gone or can’t be read."),
			WatchObstacleKind.Code => OfCode(work.Custom),
			WatchObstacleKind.Problems => new("No live inputs until the problems of this profile are fixed.", work.Problems.IsDefaultOrEmpty ? LiveTroubleHelp.None : LiveTroubleHelp.ShowProblems),
			WatchObstacleKind.Stopped => Said("Reading the devices stopped", obstacle.Text),
			WatchObstacleKind.Limit => new("No live inputs here while more than 8 other profiles are open. Click in this window to get them back."),
			_ => Said("The devices can’t be read", obstacle.Text),
		},
		{ IsUnavailable: true } => new("No live inputs: the SharpSticks tray app reads the devices, and this editor runs without it."),
		_ => null,
	};

	/// <summary>The same for one device, which can also be the only one that isn't read.</summary>
	/// <param name="device">Its id in the profile. Null for something else, such as the keyboard.</param>
	public static LiveTrouble? Of(LiveValues? values, Workspace work, string? device) => Of(values, work)
		?? (device is not null && values?.IsUnreadable(device) == true
			? new($"{DeviceWaits.NameOf(work, device)} is connected, but it can’t be read. Another program may be holding it.", LiveTroubleHelp.ShowDevice)
			: null);

	private static LiveTrouble OfCode(CustomBuildState? custom) =>
		custom is null || (custom.Newer ?? custom.Status) != CustomBuildStatus.Failed ? new("No live inputs yet: your code is being built.")
		: custom.PackagesToAgree.IsDefaultOrEmpty ? new("No live inputs: your code doesn’t build.", LiveTroubleHelp.ShowError)
		: new("No live inputs: a package needs your permission first.", LiveTroubleHelp.ShowPackage);

	private static LiveTrouble Said(string what, string? why)
	{
		var all = why?.Trim() ?? string.Empty;
		var first = all.Split('\n')[0].TrimEnd();
		return first.Length == 0
			? new($"{what}, and no reason was given.", LiveTroubleHelp.TryAgain)
			: new($"{what}: {first}{(first[^1] is '.' or '!' or '?' ? null : ".")}", LiveTroubleHelp.TryAgain) { Details = all == first ? null : all };
	}
}