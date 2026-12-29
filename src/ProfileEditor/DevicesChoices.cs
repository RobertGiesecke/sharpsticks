using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A line of the picker: another device to choose.</summary>
/// <param name="Key">The same for the same device for as long as the picker is open.</param>
public sealed record DevicesChoice(string Key, string Text, string Note)
{
	/// <summary>It was there when the picker opened and is not now. It can't be chosen until it is back.</summary>
	public bool IsGone { get; init; }
}

/// <summary>The lines of a picker while devices are plugged in and pulled out.</summary>
public static class DevicesChoices
{
	/// <summary>The same for the same connected device. Its number is not: that can change with every plug of any device.</summary>
	public static string HardwareKey(ConnectedDevice device) =>
		device.InstanceGuid is { } instance ? $"hw/{instance}" : $"hw/-/{device.Number}";

	/// <summary>
	/// The lines after something has changed. No line that is shown moves: what is gone keeps its place and says so, and
	/// what is new stands at the end. So neither the highlight nor a click gets another device than the one that was meant.
	/// </summary>
	/// <param name="shown">The lines so far.</param>
	/// <param name="now">What there is to choose now.</param>
	/// <param name="gone">The note of a line that is not there anymore.</param>
	public static ImmutableArray<DevicesChoice> Follow(ImmutableArray<DevicesChoice> shown, ImmutableArray<DevicesChoice> now, string gone) =>
	[
		..shown.Select(old => now.FirstOrDefault(choice => choice.Key == old.Key) ?? old with { Note = gone, IsGone = true }),
		..now.Where(choice => shown.All(old => old.Key != choice.Key)),
	];
}
