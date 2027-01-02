using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A zone that is selected for editing.</summary>
public readonly record struct ZonePlace(string Picture, string Zone);

/// <summary>
/// What the picture pane shows. Kept with the workspace, so that other parts of the page can bring a zone up, and
/// so that it is the same again after another profile was shown.
/// </summary>
public sealed class PicturesView
{
	private static readonly ConditionalWeakTable<Workspace, PicturesView> Views = [];

	public static PicturesView Of(Workspace work) => Views.GetValue(work, static _ => new());

	/// <summary>The id of the device whose pictures are shown. Null until one was chosen: then it is the first one.</summary>
	public string? Device { get; private set; }

	/// <summary>Zones are drawn, moved and resized. Otherwise a click on one selects its control.</summary>
	public bool IsEditing { get; private set; }

	public ZonePlace? Zone { get; private set; }

	/// <summary>The light that was put on a picture last, for each device. The next one is often the one after it.</summary>
	internal Dictionary<string, PictureLight> LastLights { get; } = new(ProfileIds.Comparer);

	/// <summary>Somebody wants to see the pane, which the user may have folded away.</summary>
	public bool IsWanted { get; private set; }

	/// <summary>
	/// The pane is on the page and shows a device that can have pictures, so a picture that is dragged over the page is
	/// for it and not a profile to import.
	/// </summary>
	public static bool TakesPictures { get; set; }

	public event Action? Changed;

	public void ShowDevice(string? alias)
	{
		if (!ProfileIds.Comparer.Equals(Device, alias))
		{
			(Device, Zone) = (alias, null);
			Changed?.Invoke();
		}
	}

	public void Edit(bool isEditing, ZonePlace? zone = null)
	{
		if (IsEditing != isEditing || Zone != zone)
		{
			(IsEditing, Zone) = (isEditing, isEditing ? zone : null);
			Changed?.Invoke();
		}
	}

	public void Select(ZonePlace? zone)
	{
		if (Zone != zone)
		{
			Zone = zone;
			Changed?.Invoke();
		}
	}

	/// <summary>Brings up the pictures of a device, also if the pane is folded away.</summary>
	public void Reveal(string alias, bool edits = false)
	{
		(Device, Zone, IsWanted) = (alias, ProfileIds.Comparer.Equals(Device, alias) ? Zone : null, true);
		IsEditing |= edits;
		Changed?.Invoke();
	}

	/// <summary>The pane has done what <see cref="Reveal"/> asked for.</summary>
	public void Shown() => IsWanted = false;
}

/// <summary>Which controls of a device have a zone, for the lists.</summary>
public static class PictureZones
{
	/// <summary>Whether a line of the list, which can be two inputs of the device, is one of these: see <see cref="LinkedZones.OnPictures"/>.</summary>
	public static bool IsFor(IReadOnlySet<DeviceInput> inputs, ControlLine line) =>
		DeviceInput.Of(line.Control) is { } input && inputs.Contains(input) || DeviceInput.Of(line.Twin) is { } twin && inputs.Contains(twin);

	/// <summary>Whether a zone of the device stands for what the lists call by this name, such as "Button 5".</summary>
	public static bool IsOnPicture(DeviceDto? device, string origin) => InputNames.OfWord(origin) is { } input && LinkedZones.OnPictures(device).Contains(input);

	/// <summary>The device that a group of the Inputs list stands for. Null for the mouse, the keyboard and computed inputs.</summary>
	public static string? AliasOf(ProfileDocument document, string? group) =>
		group is null ? null : document.Devices?.Keys.FirstOrDefault(alias => ControlsModel.DeviceGroup(alias) == group);
}
