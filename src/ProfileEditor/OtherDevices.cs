using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Connected input devices that the profile neither has nor ignores. Where its devices are chosen, they are offered too.</summary>
internal static class OtherDevices
{
	/// <summary>Before <see cref="DevicesChoices.HardwareKey"/>: the id of such a device where others have that of the profile.</summary>
	public const string Start = "other/";

	// Longer names are cut in the tab.
	private const int LongestName = 24;

	/// <param name="work">The profile.</param>
	/// <param name="vendor">Only devices of this maker. Null: all.</param>
	public static ImmutableArray<DeviceMatch> Of(Workspace work, int? vendor = null) =>
		DevicesView.Of(work).Report.List is not { } list || !CanAdd(work.Document) ? []
		: [..DevicesModel.Match(work.Document, list).Where(match => IsOther(match) && (vendor is null || match.Current!.ProductGuid is { } product && ProductGuidEncoder.TryDecode(product, out var maker, out _) && maker == vendor))];

	/// <summary>What SharpSticks sends to is no input.</summary>
	public static bool IsOther(DeviceMatch match) => match is { Alias: null, Ignored: null, Current.VirtualOutput: false };

	/// <summary>A library that can't be read has devices that are not here. Nothing is added to it blindly.</summary>
	public static bool CanAdd(ProfileDocument document) => document.DeviceFile is not { } file || SharedDevices.Current.Find(file) is { Document: not null };

	public static string Key(ConnectedDevice device) => Start + DevicesChoices.HardwareKey(device);

	/// <summary>As the library calls it, or the system.</summary>
	public static string NameOf(DeviceMatch match) => match.Library is not null && match.Name is { Length: > 0 } name ? name : match.Current!.ProductName;

	public static string Short(string name) => name.Length > LongestName ? $"{name[..(LongestName - 1)].TrimEnd()}…" : name;

	/// <summary>Brings it into the profile without a question. What the library has comes with all that it knows, and anything else under the system's name.</summary>
	/// <returns>The id that it then has, and the change.</returns>
	public static (string Alias, Func<ProfileDocument, ProfileDocument> Add) Adding(ProfileDocument document, string system, ConnectedDevice device, string? library)
	{
		var id = library ?? DevicesEdits.NewInputId(document, device.ProductName);
		var name = FreeName((document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty).Values, device.ProductName);
		return (id, now => now.Devices?.ContainsKey(id) == true ? now
			: library is not null ? LibraryEdits.AddKnown(now, library)
			: DevicesEdits.AddInput(now, system, id, name, device));
	}

	private static string FreeName(IEnumerable<DeviceDto> devices, string name)
	{
		var taken = devices.Select(static device => device.Name).OfType<string>().ToHashSet(StringComparer.CurrentCultureIgnoreCase);
		var free = name;
		for (var number = 2; taken.Contains(free); number++)
		{
			free = $"{name} {number}";
		}

		return free;
	}
}
