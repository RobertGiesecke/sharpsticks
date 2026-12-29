using System.Runtime.CompilerServices;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Which group of inputs is open in the details of its device. Kept with the workspace, because the details of an input
/// lead to it from another tab.
/// </summary>
public sealed class GroupsView
{
	private static readonly ConditionalWeakTable<Workspace, GroupsView> Views = [];

	public static GroupsView Of(Workspace work) => Views.GetValue(work, static _ => new());

	/// <summary>The device in the profile, and a key of its groups. Null if none is open.</summary>
	public (string Device, string Id)? Open { get; private set; }

	/// <summary>The group was asked for from elsewhere, and the page hasn't scrolled to it yet.</summary>
	public bool IsWanted { get; set; }

	/// <param name="group">Null closes the one that is open.</param>
	public void Show((string Device, string Id)? group) => Open = group;
}
