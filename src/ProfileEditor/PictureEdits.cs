using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The changes of the picture pane. Each takes the profile and gives the changed one, or the same one if nothing
/// changes. Places and sizes are shares of the picture, see <see cref="PictureZone"/>.
/// </summary>
public static class PictureEdits
{
	/// <summary>The smallest side of a zone: still something to aim at in a picture of 400 pixels.</summary>
	public const double LeastSide = 0.015;

	public static ImmutableArray<DevicePicture> Of(ProfileDocument document, string alias) => DevicePictures.Of(document.Devices?.GetValueOrDefault(alias));

	/// <summary>Adds a picture behind the others. Its id and its name are made so that no other picture of the device has them.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="alias">The device.</param>
	/// <param name="file">See <see cref="DevicePicture.File"/>.</param>
	/// <param name="name">What the file was called, or null.</param>
	/// <param name="width">In pixels.</param>
	/// <param name="height">In pixels.</param>
	public static ProfileDocument Add(ProfileDocument document, string alias, string file, string? name, int width, int height) =>
		Change(document, alias, pictures => DevicePictures.IsFileName(file)
			? pictures.Add(new() { Id = NewId("p", pictures.Select(static picture => picture.Id)), File = file, Name = FreeName(pictures, name), Width = width, Height = height })
			: pictures);

	/// <summary>Gives a picture another file, such as one that this PC has. Its zones stay where they are on it.</summary>
	/// <param name="file">See <see cref="DevicePicture.File"/>.</param>
	public static ProfileDocument Replace(ProfileDocument document, string alias, string pictureId, string file, int width, int height) =>
		ChangePicture(document, alias, pictureId, picture => DevicePictures.IsFileName(file) ? picture with { File = file, Width = width, Height = height } : picture);

	public static ProfileDocument Remove(ProfileDocument document, string alias, string pictureId) =>
		Change(document, alias, pictures => pictures.RemoveAll(picture => picture.Id == pictureId));

	public static ProfileDocument Rename(ProfileDocument document, string alias, string pictureId, string name) =>
		ChangePicture(document, alias, pictureId, picture => name.Trim() is var trimmed && trimmed == (picture.Name ?? string.Empty)
			? picture
			: picture with { Name = trimmed.Length == 0 ? null : trimmed });

	/// <summary>Puts a picture before another one, or at the end.</summary>
	/// <param name="before">The id of the picture that follows it then. Null for the end.</param>
	public static ProfileDocument Move(ProfileDocument document, string alias, string pictureId, string? before) => Change(document, alias, pictures =>
	{
		if (pictures.FirstOrDefault(picture => picture.Id == pictureId) is not { } moved || before == pictureId)
		{
			return pictures;
		}

		var others = pictures.Remove(moved);
		var at = before is null ? -1 : others.FindIndex(picture => picture.Id == before);
		var next = at < 0 ? others.Add(moved) : others.Insert(at, moved);
		return next.SequenceEqual(pictures) ? pictures : next;
	});

	/// <summary>Adds a zone that stands for nothing yet.</summary>
	/// <param name="zoneId">From <see cref="NewZoneId"/>, so that the one who draws it can go on changing it.</param>
	public static ProfileDocument AddZone(ProfileDocument document, string alias, string pictureId, string zoneId, PictureZone zone) =>
		ChangePicture(document, alias, pictureId, picture => picture.Zones.Any(other => other.Id == zoneId)
			? picture
			: picture with { Zones = picture.Zones.Add(Fit(zone with { Id = zoneId })) });

	public static string NewZoneId(ProfileDocument document, string alias, string pictureId) =>
		NewId("z", Of(document, alias).FirstOrDefault(picture => picture.Id == pictureId)?.Zones.Select(static zone => zone.Id) ?? []);

	public static ProfileDocument ChangeZone(ProfileDocument document, string alias, string pictureId, string zoneId, Func<PictureZone, PictureZone> change) =>
		ChangePicture(document, alias, pictureId, picture =>
		{
			var at = picture.Zones.FindIndex(zone => zone.Id == zoneId);
			return at < 0 || Fit(change(picture.Zones[at])) is var changed && changed == picture.Zones[at] ? picture : picture with { Zones = picture.Zones.SetItem(at, changed) };
		});

	public static ProfileDocument RemoveZone(ProfileDocument document, string alias, string pictureId, string zoneId) =>
		ChangePicture(document, alias, pictureId, picture => picture.Zones.RemoveAll(zone => zone.Id == zoneId) is var left && left.Length == picture.Zones.Length
			? picture
			: picture with { Zones = left });

	/// <summary>Lets the labels of all zones of the device place themselves again.</summary>
	public static ProfileDocument ArrangeLabels(ProfileDocument document, string alias) => Change(document, alias, static pictures => HasMovedLabel(pictures)
		? [..pictures.Select(static picture => picture with { Zones = [..picture.Zones.Select(static zone => zone with { LabelX = null, LabelY = null })] })]
		: pictures);

	/// <summary>Whether the user has put the label of any zone somewhere.</summary>
	public static bool HasMovedLabel(ImmutableArray<DevicePicture> pictures) => pictures.Any(static picture => picture.Zones.Any(static zone => zone.LabelX is not null));

	/// <summary>The zone between two corners, wherever the second one is from the first.</summary>
	/// <param name="from">A place on the picture. The other one can be beyond its edge.</param>
	public static PictureZone Between(PictureZone zone, (double X, double Y) from, (double X, double Y) to)
	{
		to = (End(from.X, to.X), End(from.Y, to.Y));
		return Fit(zone with { X = Math.Min(from.X, to.X), Y = Math.Min(from.Y, to.Y), Width = Math.Abs(to.X - from.X), Height = Math.Abs(to.Y - from.Y) });

		// The corner where it began stays, so the zone ends where its middle would leave the picture.
		static double End(double from, double to) => Math.Clamp(to, Math.Max(-from, from - 1.0), Math.Min(2.0 - from, from + 1.0));
	}

	/// <summary>The zone at another place. Its middle stays on the picture, the rest can reach over the edge.</summary>
	public static PictureZone Moved(PictureZone zone, double x, double y) => zone with { X = Start(x, zone.Width), Y = Start(y, zone.Height) };

	// Where a side can begin so that its middle is on the picture.
	private static double Start(double start, double length) => Math.Clamp(start, -length / 2.0, 1.0 - length / 2.0);

	/// <summary>The zone with another size. Its upper left corner stays, and its middle on the picture.</summary>
	public static PictureZone Sized(PictureZone zone, double width, double height)
	{
		return zone with { Width = Length(zone.X, width), Height = Length(zone.Y, height) };

		static double Length(double start, double length) => Math.Max(Math.Min(Math.Max(length, -2.0 * start), Math.Min(2.0 * (1.0 - start), 1.0)), LeastSide);
	}

	/// <summary>With its middle on the picture, and not too small to hit. Only an axis can have an arrow.</summary>
	public static PictureZone Fit(PictureZone zone)
	{
		var width = Math.Clamp(Finite(zone.Width), LeastSide, 1.0);
		var height = Math.Clamp(Finite(zone.Height), LeastSide, 1.0);
		return zone with
		{
			Arc = zone.Axis is null ? null : zone.Arc, Width = width, Height = height, X = Start(Finite(zone.X), width), Y = Start(Finite(zone.Y), height),
		};

		static double Finite(double value) => double.IsFinite(value) ? value : 0.0;
	}

	/// <summary>The zone for another control of its device. Anything else leaves it as it is.</summary>
	/// <param name="alias">The device of the picture: a zone can't stand for a control of another one.</param>
	/// <param name="control">A source as a route has it.</param>
	/// <param name="device">For its groups: a direction of a hat that is in one can have a zone of its own.</param>
	public static PictureZone Assigned(PictureZone zone, string alias, object? control, DeviceDto? device = null)
	{
		// Which zones it shares a label with was said about the input that it had.
		var next = Standing(zone, alias, control, device);
		return next == zone ? zone : next with { Label = null };
	}

	private static PictureZone Standing(PictureZone zone, string alias, object? control, DeviceDto? device) => control switch
	{
		DeviceAxisSourceDto axis when IsOf(alias, axis.Device) => zone.Without() with { Axis = axis.Axis },
		DeviceButtonSourceDto button when IsOf(alias, button.Device) => zone.Without() with { Button = button.Button },
		// Without a group one zone stands for the whole hat, not for one of its directions.
		HatSourceDto hat when IsOf(alias, hat.Device) => zone.Without() with
		{
			Hat = hat.Hat, Direction = InputNames.GroupOf(device, DeviceInput.OfHat(hat.Hat, hat.Direction)) is null ? null : hat.Direction,
		},
		_ => zone,
	};

	private static bool IsOf(string alias, string device) => ProfileIds.Comparer.Equals(alias, device);

	/// <summary>What a zone stands for, as a route would read it. Null if it stands for nothing or for a whole group. A hat is one of its directions.</summary>
	public static object? ControlOf(string alias, PictureZone zone) => zone switch
	{
		{ Axis: { } axis } => new DeviceAxisSourceDto { Device = alias, Axis = axis },
		{ Button: { } button } => new DeviceButtonSourceDto { Device = alias, Button = button },
		{ Hat: { } hat } => new HatSourceDto { Device = alias, Hat = hat, Direction = zone.Direction ?? HatDirection.Up },
		_ => null,
	};

	/// <summary>Whether a zone stands for this control. A hat's zone stands for all its directions.</summary>
	public static bool IsFor(string alias, PictureZone zone, object? control) => control switch
	{
		DeviceAxisSourceDto axis => zone.Axis == axis.Axis && IsOf(alias, axis.Device),
		DeviceButtonSourceDto button => zone.Button == button.Button && IsOf(alias, button.Device),
		HatSourceDto hat => zone.Hat == hat.Hat && (zone.Direction is null || zone.Direction == hat.Direction) && IsOf(alias, hat.Device),
		_ => false,
	};

	/// <summary>The first zone of the profile that stands for a control, and where it is.</summary>
	public static (string Alias, DevicePicture Picture, PictureZone Zone)? Find(ProfileDocument document, object? control)
	{
		var alias = control switch
		{
			DeviceAxisSourceDto axis => axis.Device,
			DeviceButtonSourceDto button => button.Device,
			HatSourceDto hat => hat.Device,
			_ => null,
		};
		if (alias is null || document.Devices?.Keys.FirstOrDefault(key => ProfileIds.Comparer.Equals(key, alias)) is not { } key)
		{
			return null;
		}

		foreach (var picture in Of(document, key))
		{
			foreach (var zone in picture.Zones)
			{
				if (IsFor(key, zone, control))
				{
					return (key, picture, zone);
				}
			}
		}

		return null;
	}

	/// <summary>The smallest number that makes an id no other item has.</summary>
	internal static string NewId(string prefix, IEnumerable<string> taken)
	{
		var ids = taken.ToHashSet(StringComparer.Ordinal);
		for (var number = 1;; number++)
		{
			if (!ids.Contains($"{prefix}{number}"))
			{
				return $"{prefix}{number}";
			}
		}
	}

	// Two angles called "Front" couldn't be told apart in a list of changes.
	internal static string FreeName(ImmutableArray<DevicePicture> pictures, string? wanted)
	{
		var name = wanted?.Trim() is { Length: > 0 } given ? given : pictures.IsEmpty ? "Front" : "Picture";
		if (pictures.All(picture => picture.Name != name))
		{
			return name;
		}

		for (var number = 2;; number++)
		{
			if (pictures.All(picture => picture.Name != $"{name} {number}"))
			{
				return $"{name} {number}";
			}
		}
	}

	internal static ProfileDocument ChangePicture(ProfileDocument document, string alias, string pictureId, Func<DevicePicture, DevicePicture> change) =>
		Change(document, alias, pictures =>
		{
			var at = pictures.FindIndex(picture => picture.Id == pictureId);
			return at < 0 || change(pictures[at]) is var changed && ReferenceEquals(changed, pictures[at]) ? pictures : pictures.SetItem(at, changed);
		});

	internal static ProfileDocument Change(ProfileDocument document, string alias, Func<ImmutableArray<DevicePicture>, ImmutableArray<DevicePicture>> change)
	{
		if (document.Devices?.GetValueOrDefault(alias) is not { } device)
		{
			return document;
		}

		var before = DevicePictures.Of(device);
		var after = change(before);
		return after == before ? document : document with { Devices = document.Devices.SetItem(alias, DevicePictures.With(device, after)) };
	}

	private static int FindIndex<T>(this ImmutableArray<T> items, Func<T, bool> matches)
	{
		for (var index = 0; index < items.Length; index++)
		{
			if (matches(items[index]))
			{
				return index;
			}
		}

		return -1;
	}
}
