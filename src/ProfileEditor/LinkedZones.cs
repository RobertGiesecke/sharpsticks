using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The zones of a picture that share a label.</summary>
/// <param name="Group">The group of inputs that they are. Null for a zone with a label of its own.</param>
/// <param name="Zones">Their places in <see cref="DevicePicture.Zones"/>, in the order of the parts.</param>
public sealed record ZoneBlock(string? Group, ImmutableArray<int> Zones);

/// <summary>
/// Zones of inputs that are parts of one control (<see cref="DeviceGroupDto"/>). A zone stands for one part, or for the
/// control as a whole. The changes take the profile and give the changed one, or the same one if nothing changes.
/// </summary>
public static class LinkedZones
{
	// As in the prototype, whose pictures are 400 wide.
	private const double Gap = 3.0 / 400.0;
	private const double LeastWhole = 26.0 / 400.0;

	/// <summary>The width of a zone that a stick is split into, in shares of the one for all of it.</summary>
	private const double StickPart = 0.25;

	private static readonly HatDirection[] Main = [HatDirection.Up, HatDirection.Right, HatDirection.Down, HatDirection.Left];

	/// <summary>The one input that a zone was drawn for. Null for a whole hat or group, and for a zone that stands for nothing.</summary>
	public static DeviceInput? InputOf(PictureZone zone) => zone switch
	{
		{ Axis: { } axis } => DeviceInput.Of(axis),
		{ Button: { } button } => DeviceInput.OfButton(button),
		{ Hat: { } hat, Direction: { } direction } => DeviceInput.OfHat(hat, direction),
		_ => null,
	};

	/// <summary>The part that a zone stands for. Null if it is none, or the whole control.</summary>
	public static GroupedInput? PartOf(DeviceDto? device, PictureZone zone) => InputOf(zone) is { } input ? InputNames.GroupOf(device, input) : null;

	/// <summary>The group that a zone stands for as a whole. The zone of a hat does that too, once all directions of the hat are in one group.</summary>
	public static string? WholeOf(DeviceDto? device, PictureZone zone)
	{
		if (zone.Group is { } id)
		{
			return device?.Groups?.ContainsKey(id) == true ? id : null;
		}

		return zone is { Hat: { } hat, Direction: null } && InputNames.GroupOf(device, DeviceInput.OfHat(hat, HatDirection.Up)) is { Group.Kind: DeviceGroupKind.Hat, Id: var own }
		       && Array.TrueForAll(Main, direction => InputNames.GroupOf(device, DeviceInput.OfHat(hat, direction))?.Id == own)
			? own
			: null;
	}

	/// <summary>The group that a zone stands for, as a whole or with one part.</summary>
	public static string? GroupOf(DeviceDto? device, PictureZone zone) => WholeOf(device, zone) ?? PartOf(device, zone)?.Id;

	/// <summary>Everything that a zone stands for. What the device reports as two inputs is both of them.</summary>
	public static IEnumerable<DeviceInput> InputsOf(DeviceDto? device, PictureZone zone)
	{
		if (InputOf(zone) is { } input)
		{
			return InputNames.GroupOf(device, input)?.Part.Inputs ?? [input];
		}

		var hats = zone.Hat is { } hat ? Enum.GetValues<HatDirection>().Select(direction => DeviceInput.OfHat(hat, direction)) : [];
		var parts = WholeOf(device, zone) is { } id
			? device!.Groups![id].Parts?.Values ?? []
			: zone.Hat is null ? [] : (device?.Groups?.Values ?? []).SelectMany(static group => group.Parts?.Values ?? []).Where(part => part.Hat == zone.Hat);
		return hats.Concat(parts.SelectMany(static part => part.Inputs)).Distinct();
	}

	/// <summary>All inputs of a device that a zone of any of its pictures stands for.</summary>
	public static HashSet<DeviceInput> OnPictures(DeviceDto? device) =>
		[..DevicePictures.Of(device).SelectMany(static picture => picture.Zones).SelectMany(zone => InputsOf(device, zone))];

	/// <summary>Which zones of a picture have one label together: those of several parts of a group. A zone for a whole group has one of the same kind.</summary>
	public static ImmutableArray<ZoneBlock> Blocks(DeviceDto? device, ImmutableArray<PictureZone> zones)
	{
		var blocks = new List<(string? Group, List<(int Order, int Zone)> Zones)>();
		var shared = new Dictionary<string, List<(int, int)>>();
		for (var index = 0; index < zones.Length; index++)
		{
			if (WholeOf(device, zones[index]) is { } whole)
			{
				blocks.Add((whole, [(0, index)]));
			}
			else if (PartOf(device, zones[index]) is not { } part)
			{
				blocks.Add((null, [(0, index)]));
			}
			else if (shared.TryGetValue(part.Id, out var others))
			{
				others.Add((OrderOf(part), index));
			}
			else
			{
				shared.Add(part.Id, others = [(OrderOf(part), index)]);
				blocks.Add((part.Id, others));
			}
		}

		return
		[
			..blocks.Select(block => new ZoneBlock(block.Zones.Count > 1 || WholeOf(device, zones[block.Zones[0].Zone]) is not null ? block.Group : null,
				[..block.Zones.Order().Select(static zone => zone.Zone)])),
		];

		static int OrderOf(GroupedInput part)
		{
			var order = 0;
			foreach (var (kind, _) in GroupParts.InOrder(part.Group))
			{
				if (kind.Key == part.Kind.Key)
				{
					break;
				}

				order++;
			}

			return order;
		}
	}

	/// <summary>The parts of a group that a picture has no zone for yet, also those that have no input: that is asked for first.</summary>
	public static ImmutableArray<GroupPart> Missing(DeviceDto? device, DevicePicture picture, string group)
	{
		if (device?.Groups?.GetValueOrDefault(group) is not { } of)
		{
			return [];
		}

		var has = picture.Zones.Select(zone => PartOf(device, zone)).Where(part => part?.Id == group).Select(static part => part!.Kind.Key).ToHashSet();
		return [..GroupEdits.Listed(of).Where(part => !has.Contains(part.Key))];
	}

	/// <summary>
	/// Adds zones for other parts of the control that a zone is a part of: of the same size and shape, and beside it where the
	/// part is in the user's hand. A part that has no input, or a zone already, is left out.
	/// </summary>
	/// <param name="parts">Keys of <see cref="GroupParts.Of"/>.</param>
	public static ProfileDocument Add(ProfileDocument document, string alias, string pictureId, string zoneId, params ImmutableArray<string> parts) =>
		Change(document, alias, pictureId, zoneId, (device, picture, from) =>
		{
			if (PartOf(device, from) is not { } part)
			{
				return picture;
			}

			var ratio = RatioOf(picture);
			var (stepX, stepY) = (from.Width + Gap, from.Height + Gap * ratio);
			var (fromX, fromY) = PlaceOf(part.Kind.Key);
			foreach (var key in parts)
			{
				if (part.Group.Parts?.GetValueOrDefault(key) is not { Inputs.IsEmpty: false } added || Missing(device, picture, part.Id).All(missing => missing.Key != key))
				{
					continue;
				}

				var (toX, toY) = PlaceOf(key);
				var zone = Of(from, added) with { Id = PictureEdits.NewId("z", picture.Zones.Select(static zone => zone.Id)), LabelX = null, LabelY = null };
				picture = picture with { Zones = picture.Zones.Add(Free(picture, zone, from.X + (toX - fromX) * stepX, from.Y + (toY - fromY) * stepY, stepX, stepY)) };
			}

			return picture;
		});

	/// <summary>Makes one zone for the whole control of all zones that its parts have in the picture. It keeps the id of the one that was selected, and their label its place.</summary>
	public static ProfileDocument Join(ProfileDocument document, string alias, string pictureId, string zoneId) =>
		Change(document, alias, pictureId, zoneId, (device, picture, selected) =>
		{
			if (PartOf(device, selected) is not { } part)
			{
				return picture;
			}

			var own = picture.Zones.Where(zone => PartOf(device, zone)?.Id == part.Id).ToList();
			var (left, top) = (own.Min(static zone => zone.X), own.Min(static zone => zone.Y));
			var (width, height) = (own.Max(static zone => zone.X + zone.Width) - left, own.Max(static zone => zone.Y + zone.Height) - top);

			var pin = Pinned(own) ?? selected;
			if (part.Group.Kind == DeviceGroupKind.Thumbstick && selected.Shape == PictureZoneShape.Ellipse && own.Find(zone => PartOf(device, zone)?.Kind.Key == "press") is { } press)
			{
				// Its press is the middle, and SplitStick leaves a margin around the others. So this leads back to the same zone.
				const double edge = 2.0 * PartPlaces.Reach + StickPart;
				var (middleX, middleY) = (press.X + press.Width / 2.0, press.Y + press.Height / 2.0);
				var (halfWidth, halfHeight) = (Math.Max(middleX - left, left + width - middleX) / edge, Math.Max(middleY - top, top + height - middleY) / edge);
				(left, top, width, height) = (middleX - halfWidth, middleY - halfHeight, 2.0 * halfWidth, 2.0 * halfHeight);
			}

			var whole = Whole(picture, part.Id, selected with
			{
				X = left, Y = top, Width = width, Height = height, LabelX = pin.LabelX, LabelY = pin.LabelY,
				Shape = part.Group.Kind == DeviceGroupKind.Hat ? PictureZoneShape.Ellipse : selected.Shape,
			});
			return picture with { Zones = [..picture.Zones.Where(zone => zone.Id == zoneId || !own.Contains(zone)).Select(zone => zone.Id == zoneId ? whole : zone)] };
		});

	/// <summary>Lets a zone stand for a whole control. It looks as after <see cref="Split"/> and <see cref="Join"/> then: round for a hat and a stick, and large enough for all symbols.</summary>
	public static ProfileDocument Assign(ProfileDocument document, string alias, string pictureId, string zoneId, string group) =>
		Change(document, alias, pictureId, zoneId, (device, picture, zone) => device.Groups?.GetValueOrDefault(group) is not { } of ? picture : picture with
		{
			Zones = picture.Zones.Replace(zone, Whole(picture, group, of.Kind is DeviceGroupKind.Hat or DeviceGroupKind.Thumbstick ? zone with { Shape = PictureZoneShape.Ellipse } : zone)),
		});

	/// <summary>The zone for a whole control at the place of this one. If it is too small for all symbols, it grows to all sides.</summary>
	private static PictureZone Whole(DevicePicture picture, string group, PictureZone zone)
	{
		var (wide, high) = (Math.Max(zone.Width, LeastWhole), Math.Max(zone.Height, LeastWhole * RatioOf(picture)));
		return PictureEdits.Fit(zone.Without() with { Group = group, X = zone.X - (wide - zone.Width) / 2.0, Y = zone.Y - (high - zone.Height) / 2.0, Width = wide, Height = high });
	}

	/// <summary>Makes a zone for each part of the one that stands for the whole control: a cross for a hat, round ones where the symbols of a stick are, a stack for all others. The first one keeps its id and the place of its label.</summary>
	/// <param name="least">The least width of a zone of a stick, in shares of the picture.</param>
	public static ProfileDocument Split(ProfileDocument document, string alias, string pictureId, string zoneId, double least = 0.0) =>
		Change(document, alias, pictureId, zoneId, (device, picture, whole) =>
		{
			if (WholeOf(device, whole) is not { } id || GroupParts.InOrder(device.Groups![id]).Where(static part => !part.Part.Inputs.IsEmpty).ToList() is not { Count: > 0 } parts)
			{
				return picture;
			}

			var isStick = device.Groups[id].Kind == DeviceGroupKind.Thumbstick;
			var isHat = device.Groups[id].Kind == DeviceGroupKind.Hat;
			var (width, height) = isHat ? (whole.Width / 3.0, whole.Height / 3.0) : (whole.Width, whole.Height / parts.Count);
			var between = Gap / 3.0;
			var taken = picture.Zones.Select(static zone => zone.Id).ToList();
			var zones = ImmutableArray.CreateBuilder<PictureZone>(parts.Count);
			var others = isStick ? ZoneStack.Above(picture.Zones, picture.Zones.IndexOf(whole)) : [];
			foreach (var (kind, part) in parts)
			{
				var (x, y) = isHat ? PlaceOf(kind.Key) : (-1, zones.Count - 1);
				var zone = PictureEdits.Fit(Of(whole, part) with
				{
					X = whole.X + (x + 1) * width, Y = whole.Y + (y + 1) * height, Width = width - between, Height = height - between * RatioOf(picture),
					Shape = isHat ? PictureZoneShape.Rectangle : whole.Shape,
				});
				if (isStick)
				{
					zone = PartOfStick(whole, zone, kind.Key, least, RatioOf(picture), [..others, ..zones]);
				}

				if (zones.Count > 0)
				{
					zone = zone with { Id = PictureEdits.NewId("z", taken), LabelX = null, LabelY = null };
					taken.Add(zone.Id);
				}

				zones.Add(zone);
			}

			return picture with { Zones = [..picture.Zones.SelectMany(zone => zone.Id == zoneId ? zones : (IEnumerable<PictureZone>)[zone])] };
		});

	/// <summary>A round zone where the symbol of a part would be, that covers no other one if there is such a place, and is inside of the zone for the whole stick.</summary>
	private static PictureZone PartOfStick(PictureZone whole, PictureZone zone, string part, double least, double ratio, ImmutableArray<PictureZone> others)
	{
		// All in shares of the width of the picture. A stick that is drawn flat has smaller parts, or they would not fit in.
		var side = Math.Min(whole.Width, whole.Height / ratio);
		var size = Math.Min(Math.Max(side * StickPart, least), side);
		var places = PartPlaces.OfStick(part, whole.Shape == PictureZoneShape.Ellipse);
		return PictureEdits.Fit(Inside(ZoneCover.FirstFree(places, Inside, others) ?? places[0]));

		PictureZone Inside((double X, double Y) place)
		{
			// Only in a small one they have to be nearer to the middle.
			const int steps = 20;
			for (var step = steps; ; step--)
			{
				var share = (double)step / steps;
				var at = PartPlaces.At(whole, (place.X * share, place.Y * share), size, size * ratio);
				if (step == 0 || IsInside(at))
				{
					return zone with { X = at.X, Y = at.Y, Width = at.Width, Height = at.Height, Shape = PictureZoneShape.Ellipse };
				}
			}
		}

		bool IsInside(PictureZone at)
		{
			const int points = 24;
			const double rounding = 1e-9;
			for (var point = 0; point < points; point++)
			{
				var (sin, cos) = Math.SinCos(point * 2.0 * Math.PI / points);
				var (x, y) = ((at.X + at.Width * (0.5 + cos / 2.0) - whole.X) / whole.Width * 2.0 - 1.0, (at.Y + at.Height * (0.5 + sin / 2.0) - whole.Y) / whole.Height * 2.0 - 1.0);
				if ((whole.Shape == PictureZoneShape.Ellipse ? x * x + y * y : Math.Max(Math.Abs(x), Math.Abs(y))) > 1.0 + rounding)
				{
					return false;
				}
			}

			return true;
		}
	}

	/// <summary>Removes a zone. If the place of the label that it shares is its own, another zone of the same control gets it.</summary>
	public static ProfileDocument Remove(ProfileDocument document, string alias, string pictureId, string zoneId) =>
		Change(document, alias, pictureId, zoneId, (device, picture, removed) =>
		{
			var zones = picture.Zones.Remove(removed);
			if (removed.LabelX is not null && PartOf(device, removed) is { } part)
			{
				var own = zones.Where(zone => PartOf(device, zone)?.Id == part.Id).ToList();
				if (own.Count > 0 && Pinned(own) is null)
				{
					zones = zones.Replace(own[0], own[0] with { LabelX = removed.LabelX, LabelY = removed.LabelY });
				}
			}

			return picture with { Zones = zones };
		});

	/// <summary>Lets the label of a zone, and of those that share it, place itself again.</summary>
	public static ProfileDocument FreeLabel(ProfileDocument document, string alias, string pictureId, string zoneId) =>
		Change(document, alias, pictureId, zoneId, (device, picture, zone) =>
		{
			var at = picture.Zones.IndexOf(zone);
			var block = Blocks(device, picture.Zones).First(block => block.Zones.Contains(at));
			return block.Zones.Any(index => picture.Zones[index].LabelX is not null)
				? picture with { Zones = [..picture.Zones.Select((other, index) => block.Zones.Contains(index) ? other with { LabelX = null, LabelY = null } : other)] }
				: picture;
		});

	/// <summary>The zone that has the place of a label that several share. Null if it places itself.</summary>
	public static PictureZone? Pinned(IEnumerable<PictureZone> zones) => zones.FirstOrDefault(static zone => zone is { LabelX: not null, LabelY: not null });

	/// <summary>Where the symbols of the parts are in a zone for the whole control, from -1 to 1 in both directions and in the order of the parts. Those of a stick can move away, see <see cref="PartPlaces"/>.</summary>
	public static ImmutableArray<(double X, double Y)> Signs(DeviceGroupKind kind, ImmutableArray<GroupPart> parts) => kind == DeviceGroupKind.Stages
		? [..parts.Select((_, index) => (parts.Length > 1 ? index * 2.0 / (parts.Length - 1) - 1.0 : 0.0, 0.0))]
		: [..parts.Select(static part => PlaceOf(part.Key) is var (x, y) ? ((double)x, (double)y) : default)];

	/// <summary>The part whose symbol is nearest to a point of the zone.</summary>
	/// <param name="signs">Where the symbols are, from <see cref="PartPlaces.OfSigns"/>.</param>
	/// <param name="x">From -1 to 1.</param>
	/// <param name="y">From -1 to 1.</param>
	/// <returns>Its place in the list, or -1 without any.</returns>
	public static int Nearest(ImmutableArray<(double X, double Y)?> signs, double x, double y)
	{
		var (best, least) = (-1, double.MaxValue);
		for (var index = 0; index < signs.Length; index++)
		{
			if (signs[index] is not var (signX, signY))
			{
				continue;
			}

			// The symbols are not at the edge.
			var (dx, dy) = (x - signX * 0.7, y - signY * 0.7);
			if (dx * dx + dy * dy < least)
			{
				(best, least) = (index, dx * dx + dy * dy);
			}
		}

		return best;
	}

	/// <summary>Where a part is in the user's hand, seen from the middle of the control.</summary>
	private static (int X, int Y) PlaceOf(string part) => part switch
	{
		"up" or "twist" => (0, -1),
		"down" or "x" => (0, 1),
		"left" or "y" => (-1, 0),
		"right" or "pressHarder" => (1, 0),
		"upRight" => (1, -1),
		"downRight" => (1, 1),
		"downLeft" => (-1, 1),
		"upLeft" => (-1, -1),
		_ => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var stage) ? (0, stage - 1) : (0, 0),
	};

	/// <summary>The zone for another part. A button comes before the direction of a hat that the device reports with it, as in a new route.</summary>
	private static PictureZone Of(PictureZone zone, GroupPartDto part) => part.Inputs[0] is var input
		? zone.Without() with { Axis = input.Axis, Button = input.Button, Hat = input.Hat, Direction = input.Direction }
		: zone;

	/// <summary>The height of something as wide as high, in shares of the picture, by its width.</summary>
	private static double RatioOf(DevicePicture picture) => picture is { Width: > 0, Height: > 0 } ? (double)picture.Width / picture.Height : 1.0;

	/// <summary>The zone at the wanted place, or at the nearest one beside it if there it would be outside of the picture or on another zone.</summary>
	private static PictureZone Free(DevicePicture picture, PictureZone zone, double x, double y, double stepX, double stepY)
	{
		foreach (var (dx, dy) in Around)
		{
			var tried = zone with { X = x + dx * stepX, Y = y + dy * stepY };
			if (tried is { X: >= 0.0, Y: >= 0.0 } && tried.X + tried.Width <= 1.0 && tried.Y + tried.Height <= 1.0 && !picture.Zones.Any(other => ZoneCover.Overlap(other, tried)))
			{
				return tried;
			}
		}

		return PictureEdits.Moved(zone, x, y);
	}

	// The place itself, then those around it, the nearest ones first.
	private static readonly ImmutableArray<(int X, int Y)> Around =
	[
		..Enumerable.Range(-4, 9).SelectMany(static x => Enumerable.Range(-4, 9).Select(y => (X: x, Y: y))).OrderBy(static place => place.X * place.X + place.Y * place.Y),
	];

	private static ProfileDocument Change(ProfileDocument document, string alias, string pictureId, string zoneId, Func<DeviceDto, DevicePicture, PictureZone, DevicePicture> change) =>
		document.Devices?.GetValueOrDefault(alias) is not { } device
			? document
			: PictureEdits.ChangePicture(document, alias, pictureId, picture => picture.Zones.FirstOrDefault(zone => zone.Id == zoneId) is { } zone ? change(device, picture, zone) : picture);
}
