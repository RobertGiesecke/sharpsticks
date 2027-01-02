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

	/// <summary>The height of a zone for a whole stick from which on it gets arrows, in shares of the width of the picture. A smaller one is a stick for a thumb, unless it can be twisted.</summary>
	private const double LeastArrows = 0.15;

	/// <summary>How much wider the arrow around a stick is than the zone for all of it, so that its ends are seen beside the grip.</summary>
	private const double TwistReach = 1.35;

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

	/// <summary>
	/// Which zones of a picture have one label together: those of several parts of a group. A zone for a whole group has one of the same kind.
	/// Where the picture has a part more than once, because it shows the device from two sides, each side has its own label.
	/// Zones for which the user has said it (<see cref="PictureZone.Label"/>) are as they said.
	/// </summary>
	public static ImmutableArray<ZoneBlock> Blocks(DeviceDto? device, DevicePicture picture) => Blocks(device, picture, false);

	/// <param name="isBySide">As if nobody had said anything about their labels: what is beside each other on the device.</param>
	private static ImmutableArray<ZoneBlock> Blocks(DeviceDto? device, DevicePicture picture, bool isBySide)
	{
		var zones = picture.Zones;
		var blocks = new List<(string? Group, List<(int Order, int Zone)> Zones)>();
		var shared = new Dictionary<string, List<(int Order, int Zone)>>();
		var said = new Dictionary<(string Input, string Label), List<(int Order, int Zone)>>();
		for (var index = 0; index < zones.Length; index++)
		{
			if (!isBySide && zones[index].Label is { } label && InputKey(device, zones[index]) is { } input)
			{
				var order = PartOf(device, zones[index]) is { } own ? OrderOf(own) : 0;
				if (said.TryGetValue((input, label), out var with))
				{
					with.Add((order, index));
					continue;
				}

				said.Add((input, label), [(order, index)]);
				blocks.Add((GroupOf(device, zones[index]), said[(input, label)]));
			}
			else if (WholeOf(device, zones[index]) is { } whole)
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
				shared.Add(part.Id, [(OrderOf(part), index)]);
			}
		}

		foreach (var (group, parts) in shared)
		{
			blocks.AddRange(Sets(picture, parts).Select(set => ((string?)group, set)));
		}

		return
		[
			..blocks.OrderBy(static block => block.Zones.Min(static zone => zone.Zone)).Select(block => new ZoneBlock(block.Zones.Count > 1 || WholeOf(device, zones[block.Zones[0].Zone]) is not null ? block.Group : null,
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

	/// <summary>Puts the zones of one group together, the nearest ones first, as long as no part is in a set twice.</summary>
	private static List<List<(int Order, int Zone)>> Sets(DevicePicture picture, List<(int Order, int Zone)> zones)
	{
		if (zones.DistinctBy(static zone => zone.Order).Count() == zones.Count)
		{
			return [zones];
		}

		var sets = zones.ConvertAll(static zone => new List<(int Order, int Zone)> { zone });
		while (true)
		{
			var (one, other, least) = (-1, -1, double.MaxValue);
			for (var first = 0; first < sets.Count; first++)
			{
				for (var second = first + 1; second < sets.Count; second++)
				{
					if (!sets[first].Exists(zone => sets[second].Exists(with => with.Order == zone.Order))
					    && sets[first].Min(zone => sets[second].Min(with => Apart(zone.Zone, with.Zone))) is var apart && apart < least)
					{
						(one, other, least) = (first, second, apart);
					}
				}
			}

			if (one < 0)
			{
				return sets;
			}

			sets[one].AddRange(sets[other]);
			sets.RemoveAt(other);
		}

		double Apart(int from, int to)
		{
			var (a, b) = (picture.Zones[from], picture.Zones[to]);
			return double.Hypot(a.X + a.Width / 2.0 - b.X - b.Width / 2.0, (a.Y + a.Height / 2.0 - b.Y - b.Height / 2.0) / RatioOf(picture));
		}
	}

	/// <summary>The zones that show the same control on the same side of the device, and this one itself, whatever labels they have.</summary>
	private static List<PictureZone> SetOf(DeviceDto? device, DevicePicture picture, PictureZone zone) => Together(picture, Blocks(device, picture, true), zone);

	/// <summary>The zones that are tilted together with one, as they are parts of the same piece of the device. An arrow is about how all of it moves, and has a tilt of its own.</summary>
	/// <param name="isAlone">Only the one is wanted.</param>
	public static ImmutableArray<PictureZone> TiltedWith(DeviceDto? device, DevicePicture picture, PictureZone zone, bool isAlone) =>
		isAlone || zone.Arc is not null ? [zone] : [..SetOf(device, picture, zone).Where(static part => part.Arc is null)];

	/// <summary>Tilts a zone, and the other parts of its control with it.</summary>
	/// <param name="isAlone"><inheritdoc cref="TiltedWith" path="/param[@name='isAlone']/node()"/></param>
	public static ProfileDocument Tilt(ProfileDocument document, string alias, string pictureId, string zoneId, ZoneTilt? tilt, bool isAlone) => Change(document, alias, pictureId, zoneId, (device, picture, zone) =>
	{
		var tilted = ZoneTilts.Tilted(picture, TiltedWith(device, picture, zone, isAlone), zone, tilt).ToDictionary(static part => part.Id);
		return picture with { Zones = [..picture.Zones.Select(other => tilted.GetValueOrDefault(other.Id) ?? other)] };
	});

	/// <summary>The zones that share a label with this one, and itself.</summary>
	private static List<PictureZone> Sharing(DeviceDto? device, DevicePicture picture, PictureZone zone) => Together(picture, Blocks(device, picture), zone);

	private static List<PictureZone> Together(DevicePicture picture, ImmutableArray<ZoneBlock> blocks, PictureZone zone)
	{
		var at = picture.Zones.IndexOf(zone);
		return [..blocks.First(block => block.Zones.Contains(at)).Zones.Order().Select(index => picture.Zones[index])];
	}

	/// <summary>What a zone stands for, the same text for all that can share a label: one input, or any parts of the same group. Null for a zone that stands for nothing.</summary>
	public static string? InputKey(DeviceDto? device, PictureZone zone) =>
		GroupOf(device, zone) is { } group ? $"group {group}"
		: InputOf(zone) is { } input ? $"input {InputNames.Word(input)}"
		: zone.Hat is { } hat ? $"hat {hat}"
		: zone is { Group: null, Light: { } light } ? $"light {light.Package} {light.Type} {light.Settings}"
		: null;

	/// <summary>A text for <see cref="PictureZone.Label"/> that no other zone of the picture has.</summary>
	private static string NewLabel(DevicePicture picture) => PictureEdits.NewId("l", picture.Zones.Select(static zone => zone.Label).OfType<string>());

	/// <summary>How many labels the input of a zone has on its picture, and how many zones share that of this one.</summary>
	public static (int Labels, int Sharing) LabelsOf(DeviceDto? device, DevicePicture picture, PictureZone zone)
	{
		if (InputKey(device, zone) is not { } input)
		{
			return (1, 1);
		}

		var at = picture.Zones.IndexOf(zone);
		var own = Blocks(device, picture).Where(block => InputKey(device, picture.Zones[block.Zones[0]]) == input).ToList();
		return (own.Count, own.Find(block => block.Zones.Contains(at))?.Zones.Length ?? 1);
	}

	/// <summary>Makes one label of all that the input of a zone has on its picture. It stays where that of the zone was moved to, or else another one of them.</summary>
	public static ProfileDocument MergeLabels(ProfileDocument document, string alias, string pictureId, string zoneId) =>
		Change(document, alias, pictureId, zoneId, (device, picture, zone) =>
		{
			if (LabelsOf(device, picture, zone).Labels < 2 || InputKey(device, zone) is not { } input)
			{
				return picture;
			}

			var all = picture.Zones.Where(other => InputKey(device, other) == input).ToList();
			return Merged(device, picture, all, Pinned(Sharing(device, picture, zone)) ?? Pinned(all));
		});

	/// <summary>Puts the label of a zone together with another one of the same input, which stays where it is.</summary>
	/// <param name="onto">A zone of the other label.</param>
	/// <param name="place">Where that is, as <see cref="PictureZone.LabelX"/> and <see cref="PictureZone.LabelY"/>.</param>
	public static ProfileDocument MergeLabel(ProfileDocument document, string alias, string pictureId, string zoneId, string onto, (double X, double Y) place) =>
		Change(document, alias, pictureId, zoneId, (device, picture, zone) =>
		{
			if (picture.Zones.FirstOrDefault(other => other.Id == onto) is not { } target || InputKey(device, zone) is not { } input || input != InputKey(device, target))
			{
				return picture;
			}

			var with = Sharing(device, picture, target);
			return with.Contains(zone) ? picture : Merged(device, picture, [..with, ..Sharing(device, picture, zone)], with[0] with { LabelX = place.X, LabelY = place.Y });
		});

	/// <param name="zones">Those that get one label.</param>
	/// <param name="pin">One of them with the place of the label. Null if it places itself.</param>
	private static DevicePicture Merged(DeviceDto device, DevicePicture picture, List<PictureZone> zones, PictureZone? pin)
	{
		var ids = zones.Select(static zone => zone.Id).ToHashSet();
		var plain = With(null);

		// Nothing has to be said if they share one anyway.
		return ids.SetEquals(Sharing(device, plain, plain.Zones.First(zone => ids.Contains(zone.Id))).Select(static zone => zone.Id)) ? plain : With(NewLabel(picture));

		DevicePicture With(string? label) => picture with
		{
			Zones = [..picture.Zones.Select(zone => !ids.Contains(zone.Id) ? zone : zone with { Label = label, LabelX = zone.Id == pin?.Id ? pin.LabelX : null, LabelY = zone.Id == pin?.Id ? pin.LabelY : null })],
		};
	}

	/// <summary>Gives each zone that shares the label of this one a label of its own again, which places itself.</summary>
	public static ProfileDocument SplitLabel(ProfileDocument document, string alias, string pictureId, string zoneId) =>
		Change(document, alias, pictureId, zoneId, (device, picture, zone) =>
		{
			var own = Sharing(device, picture, zone);
			if (own.Count < 2)
			{
				return picture;
			}

			foreach (var one in own)
			{
				// Only the parts of a group share one by themselves.
				picture = picture with { Zones = picture.Zones.Replace(one, one with { LabelX = null, LabelY = null, Label = PartOf(device, one) is null ? null : NewLabel(picture) }) };
			}

			return picture;
		});

	/// <summary>The parts that have no zone yet beside this one, also those that have no input: that is asked for first.</summary>
	/// <param name="zone">A zone of the picture for one part of a group.</param>
	public static ImmutableArray<GroupPart> Missing(DeviceDto? device, DevicePicture picture, PictureZone zone)
	{
		if (PartOf(device, zone) is not { } part)
		{
			return [];
		}

		var has = SetOf(device, picture, zone).Select(other => PartOf(device, other)?.Kind.Key).ToHashSet();
		return [..GroupEdits.Listed(part.Group).Where(kind => !has.Contains(kind.Key))];
	}

	/// <summary>Where the axis of a zone rests, as the device says it.</summary>
	public static double RestOf(ProfileDocument document, string alias, PictureZone zone) =>
		zone.Axis is { } axis ? DetailsInput.Rest(document, new DeviceAxisSourceDto { Device = alias, Axis = axis }, null) : 0.0;

	/// <summary>
	/// Adds zones for other parts of the control that a zone is a part of: of the same size and shape, and beside it where the
	/// part is in the user's hand. A part that has no input, or a zone already, is left out.
	/// </summary>
	/// <param name="parts">Keys of <see cref="GroupParts.Of"/>.</param>
	public static ProfileDocument Add(ProfileDocument document, string alias, string pictureId, string zoneId, params ImmutableArray<string> parts) => Add(document, alias, pictureId, zoneId, null, parts);

	/// <inheritdoc cref="Add(ProfileDocument, string, string, string, ImmutableArray{string})"/>
	/// <param name="top">See <see cref="PictureViews.TopOf"/>.</param>
	public static ProfileDocument Add(ProfileDocument document, string alias, string pictureId, string zoneId, double? top, ImmutableArray<string> parts) =>
		Change(document, alias, pictureId, zoneId, (device, picture, from) =>
		{
			if (PartOf(device, from) is not { } part)
			{
				return picture;
			}

			var ratio = RatioOf(picture);
			var (stepX, stepY) = (from.Width + Gap, from.Height + Gap * ratio);
			var (fromX, fromY) = PlaceOf(part.Kind.Key);
			var missing = Missing(device, picture, from).Select(static kind => kind.Key).ToHashSet();
			foreach (var key in parts)
			{
				if (part.Group.Parts?.GetValueOrDefault(key) is not { Inputs.IsEmpty: false } added || !missing.Remove(key))
				{
					continue;
				}

				var (toX, toY) = PlaceOf(key);
				var zone = Of(from, added) with
				{
					// It joins a label that several have. Beside one of its own it gets its own too.
					Id = PictureEdits.NewId("z", picture.Zones.Select(static zone => zone.Id)), Arc = null, Light = null, LabelX = null, LabelY = null,
					Label = from.Label is null || picture.Zones.Count(other => other.Label == from.Label) > 1 ? from.Label : NewLabel(picture),
				};
				if (from.Arc is not null)
				{
					// Beside an arrow another axis gets one too, and a button a small zone in the middle.
					picture = picture with { Zones = picture.Zones.Add(zone.Axis is not null ? AxisArcs.Shaped(picture, zone, ArrowOf(key), top, rest: RestOf(document, alias, zone)) : Small(zone with { Tilt = null }, ZoneTilts.MiddleOf(from), ratio)) };
					continue;
				}

				// On the surface of the one that is there.
				var (overX, overY) = ZoneSurface.Of(from.Tilt).ToPicture((toX - fromX) * stepX, (toY - fromY) * stepY / ratio);
				picture = picture with { Zones = picture.Zones.Add(Free(picture, zone, from.X + overX, from.Y + overY * ratio, stepX, stepY)) };
			}

			return picture;
		});

	/// <summary>Makes one zone for the whole control of the zones that share a label with the selected one. It keeps the id of the one that was selected, and their label its place.</summary>
	public static ProfileDocument Join(ProfileDocument document, string alias, string pictureId, string zoneId) =>
		Change(document, alias, pictureId, zoneId, (device, picture, selected) =>
		{
			if (PartOf(device, selected) is not { } part)
			{
				return picture;
			}

			var stored = SetOf(device, picture, selected);
			var (tilt, pivot, ratio) = (selected.Arc is null ? selected.Tilt : null, ZoneTilts.MiddleOf(selected), RatioOf(picture));

			// Side by side on the surface of the selected one, as they were before Split.
			var own = stored.ConvertAll(zone => ZoneTilts.OnSurface(zone, tilt, pivot, ratio, isBack: true));
			var (left, top) = (own.Min(static zone => zone.X), own.Min(static zone => zone.Y));
			var (width, height) = (own.Max(static zone => zone.X + zone.Width) - left, own.Max(static zone => zone.Y + zone.Height) - top);

			var swing = own.Find(static zone => AxisArcs.ShapeOf(zone) is AxisZoneShape.Sides or AxisZoneShape.Forward)?.Arc;
			if (swing is not null)
			{
				// The arrows go around the foot of the stick, and those that it is tilted along are at its top. So this leads back to the same zone.
				// Only a twist says how wide that was.
				var half = own.Find(static zone => AxisArcs.ShapeOf(zone) == AxisZoneShape.Twist)?.Arc?.Radius / TwistReach ?? Math.Max(swing.X - left, left + width - swing.X);
				(left, width, height) = (swing.X - half, 2.0 * half, PictureViews.HeightOf(picture, swing) * ratio);
				top = swing.Y * ratio - height;
			}

			var pin = Pinned(own) ?? selected;
			if (swing is null && part.Group.Kind == DeviceGroupKind.Thumbstick && selected.Shape == PictureZoneShape.Ellipse && own.Find(zone => PartOf(device, zone)?.Kind.Key == "press") is { } press)
			{
				// Its press is the middle, and SplitStick leaves a margin around the others. So this leads back to the same zone.
				const double edge = 2.0 * PartPlaces.Reach + StickPart;
				var (middleX, middleY) = (press.X + press.Width / 2.0, press.Y + press.Height / 2.0);
				var (halfWidth, halfHeight) = (Math.Max(middleX - left, left + width - middleX) / edge, Math.Max(middleY - top, top + height - middleY) / edge);
				(left, top, width, height) = (middleX - halfWidth, middleY - halfHeight, 2.0 * halfWidth, 2.0 * halfHeight);
			}

			var whole = Whole(picture, part.Id, ZoneTilts.OnSurface(selected with { X = left, Y = top, Width = width, Height = height }, tilt, pivot, ratio) with
			{
				// The presses stay on the sides where their zones were.
				IsSecondPressLeft = Of("pressHarder") is { } second && Of("press") is { } first && second.X + second.Width / 2.0 < first.X + first.Width / 2.0 - 0.001,
				Arc = null, Tilt = tilt, LabelX = pin.LabelX, LabelY = pin.LabelY, Light = selected.Light ?? own.Find(static zone => zone.Light is not null)?.Light,
				Shape = part.Group.Kind == DeviceGroupKind.Hat ? PictureZoneShape.Ellipse : selected.Shape,
			});
			return picture with { Zones = [..picture.Zones.Where(zone => zone.Id == zoneId || !stored.Contains(zone)).Select(zone => zone.Id == zoneId ? whole : zone)] };

			PictureZone? Of(string key) => own.Find(zone => PartOf(device, zone)?.Kind.Key == key);
		});

	/// <summary>Lets a zone stand for a whole control. It looks as after <see cref="Split"/> and <see cref="Join"/> then: round for a hat and a stick, and large enough for all symbols.</summary>
	public static ProfileDocument Assign(ProfileDocument document, string alias, string pictureId, string zoneId, string group) =>
		Change(document, alias, pictureId, zoneId, (device, picture, zone) => device.Groups?.GetValueOrDefault(group) is not { } of ? picture : picture with
		{
			Zones = picture.Zones.Replace(zone, Whole(picture, group, zone with
			{
				Shape = of.Kind is DeviceGroupKind.Hat or DeviceGroupKind.Thumbstick ? PictureZoneShape.Ellipse : zone.Shape, Label = GroupOf(device, zone) == group ? zone.Label : null,
			})),
		});

	/// <summary>
	/// A zone of a hat stands for the whole control once all directions of the hat are in one group. It gets the look of one then,
	/// as from <see cref="Assign"/>, and stays the hat's own.
	/// </summary>
	/// <param name="before">The device before its groups were changed.</param>
	internal static DeviceDto WithNewWhole(DeviceDto before, DeviceDto device)
	{
		var pictures = DevicePictures.Of(device);
		return pictures.Any(picture => picture.Zones.Any(IsNew))
			? DevicePictures.With(device, [..pictures.Select(picture => picture with { Zones = [..picture.Zones.Select(zone => IsNew(zone) ? Grown(picture, zone with { Shape = PictureZoneShape.Ellipse }) : zone)] })])
			: device;

		bool IsNew(PictureZone zone) => zone.Hat is not null && WholeOf(before, zone) is null && WholeOf(device, zone) is not null;
	}

	/// <summary>The zone for a whole control at the place of this one.</summary>
	private static PictureZone Whole(DevicePicture picture, string group, PictureZone zone) => Grown(picture, zone.Without() with { Group = group, IsSecondPressLeft = zone.IsSecondPressLeft });

	/// <summary>A zone that is too small for all symbols of a control grows to all sides.</summary>
	private static PictureZone Grown(DevicePicture picture, PictureZone zone)
	{
		var (wide, high) = (Math.Max(zone.Width, LeastWhole), Math.Max(zone.Height, LeastWhole * RatioOf(picture)));
		return PictureEdits.Fit(zone with { X = Start(zone.X, zone.Width, wide), Y = Start(zone.Y, zone.Height, high), Width = wide, Height = high });

		// It doesn't reach farther over the edge of the picture than before.
		static double Start(double start, double length, double longer) =>
			Math.Max(Math.Min(start - (longer - length) / 2.0, Math.Max(1.0, start + length) - longer), Math.Min(start, 0.0));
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
			if (isStick && (whole.Height / RatioOf(picture) >= LeastArrows || parts.Exists(static part => part.Kind.Key == "twist" && part.Part.Axis is not null)))
			{
				return picture with { Zones = [..picture.Zones.SelectMany(zone => zone.Id == zoneId ? Arrows(picture, whole, parts) : [zone])] };
			}

			var kind = device.Groups[id].Kind;
			var isHat = kind == DeviceGroupKind.Hat;
			var places = Signs(kind, [..parts.Select(static part => part.Kind)], whole.IsSecondPressLeft);

			// From top to bottom as their symbols are, and what is beside each other there shares a row.
			var rows = kind is DeviceGroupKind.Wheel or DeviceGroupKind.Switch ? places.Select(static place => place.Y).Distinct().Order().ToList() : [..parts.Select(static (_, index) => (double)index)];
			var (width, height) = isHat ? (whole.Width / 3.0, whole.Height / 3.0) : (whole.Width, whole.Height / rows.Count);
			var between = Gap / 3.0;
			var taken = picture.Zones.Select(static zone => zone.Id).ToList();
			var zones = ImmutableArray.CreateBuilder<PictureZone>(parts.Count);
			var others = isStick ? ZoneStack.Above(picture.Zones, picture.Zones.IndexOf(whole)) : [];
			foreach (var (of, part) in parts)
			{
				var place = places[zones.Count];
				var isPair = kind == DeviceGroupKind.Wheel && place.X != 0.0;
				var wide = isPair ? width / 2.0 : width;
				var (x, y) = isHat ? place : (isPair && place.X > 0.0 ? 0.0 : -1.0, (rows.Count == parts.Count && kind is not (DeviceGroupKind.Wheel or DeviceGroupKind.Switch) ? zones.Count : rows.IndexOf(place.Y)) - 1.0);
				var zone = PictureEdits.Fit(Of(whole, part) with
				{
					X = whole.X + (x + 1.0) * wide, Y = whole.Y + (y + 1.0) * height, Width = wide - between, Height = height - between * RatioOf(picture),
					Shape = isHat ? PictureZoneShape.Rectangle : whole.Shape,
				});
				if (isStick)
				{
					zone = PartOfStick(whole with { Tilt = null }, zone, of.Key, least, RatioOf(picture), [..others, ..zones]);
				}

				if (zones.Count > 0)
				{
					zone = zone with { Id = PictureEdits.NewId("z", taken), Light = null, LabelX = null, LabelY = null };
					taken.Add(zone.Id);
				}

				zones.Add(zone);
			}

			var laid = zones.Select(zone => PictureEdits.Fit(ZoneTilts.OnSurface(zone, whole.Tilt, ZoneTilts.MiddleOf(whole), RatioOf(picture))));
			return picture with { Zones = [..picture.Zones.SelectMany(zone => zone.Id == zoneId ? laid : [zone])] };
		});

	private static AxisZoneShape ArrowOf(string part) => part switch { "x" => AxisZoneShape.Sides, "y" => AxisZoneShape.Forward, _ => AxisZoneShape.Twist };

	/// <summary>
	/// An arrow for each axis of a stick that is held as a whole. All go around its foot, which is at the bottom of the zone,
	/// and those that it is tilted along are at its top.
	/// </summary>
	private static List<PictureZone> Arrows(DevicePicture picture, PictureZone whole, List<(GroupPart Kind, GroupPartDto Part)> parts)
	{
		var (taken, zones, ratio) = (picture.Zones.Select(static zone => zone.Id).ToList(), new List<PictureZone>(parts.Count), RatioOf(picture));
		var (x, foot, radius) = (whole.X + whole.Width / 2.0, (whole.Y + whole.Height) / ratio, Math.Max(whole.Height / ratio, LeastArrows));
		foreach (var (kind, part) in parts)
		{
			var zone = Of(whole, part);
			if (zones.Count > 0)
			{
				zone = zone with { Id = PictureEdits.NewId("z", taken), Light = null, LabelX = null, LabelY = null };
				taken.Add(zone.Id);
			}

			zones.Add(zone.Axis is null ? Small(zone with { Tilt = null }, ZoneTilts.MiddleOf(whole), ratio)
				: picture.View is not null ? PictureViews.OfStick(picture, zone, ArrowOf(kind.Key), (x, foot), Math.Clamp(whole.Width / 2.0 * TwistReach, 0.08, 0.27), radius)
				: AxisArcs.Boxed(picture, ArrowOf(kind.Key) is var shape && shape == AxisZoneShape.Twist ? AxisArcs.Twist(zone, x, foot, Math.Clamp(whole.Width / 2.0 * TwistReach, 0.08, 0.27)) : AxisArcs.Tilted(zone, shape, x, foot, radius)));
		}

		return zones;
	}

	private static PictureZone Small(PictureZone zone, (double X, double Y) middle, double ratio) => PictureEdits.Fit(zone with
	{
		X = middle.X - LeastWhole / 2.0, Y = middle.Y - LeastWhole * ratio / 2.0, Width = LeastWhole, Height = LeastWhole * ratio, Shape = PictureZoneShape.Ellipse,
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
			if (removed.LabelX is not null)
			{
				var own = Sharing(device, picture, removed);
				own.Remove(removed);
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
			var block = Blocks(device, picture).First(block => block.Zones.Contains(at));
			return block.Zones.Any(index => picture.Zones[index].LabelX is not null)
				? picture with { Zones = [..picture.Zones.Select((other, index) => block.Zones.Contains(index) ? other with { LabelX = null, LabelY = null } : other)] }
				: picture;
		});

	/// <summary>The zone that has the place of a label that several share. Null if it places itself.</summary>
	public static PictureZone? Pinned(IEnumerable<PictureZone> zones) => zones.FirstOrDefault(static zone => zone is { LabelX: not null, LabelY: not null });

	/// <summary>How far a press and a second one are from the middle of a wheel. Used, they are larger, and still don't touch each other or hang far over its edge.</summary>
	private const double BesidePress = 0.75;

	/// <summary>Where the symbols of the parts are in a zone for the whole control, from -1 to 1 in both directions and in the order of the parts. Those of a stick can move away, see <see cref="PartPlaces"/>.</summary>
	/// <param name="isSecondLeft">See <see cref="PictureZone.IsSecondPressLeft"/>.</param>
	public static ImmutableArray<(double X, double Y)> Signs(DeviceGroupKind kind, ImmutableArray<GroupPart> parts, bool isSecondLeft = false)
	{
		var side = isSecondLeft ? -1.0 : 1.0;
		return kind == DeviceGroupKind.Stages
			? [..parts.Select((_, index) => (parts.Length > 1 ? index * 2.0 / (parts.Length - 1) - 1.0 : 0.0, 0.0))]
			: [..parts.Select(part => part.Key switch
			{
				// In a hat, left and right are taken, and the corners can be too.
				"pressHarder" when kind == DeviceGroupKind.Hat => new[] { (side, -1.0), (side, 1.0), (-side, -1.0), (-side, 1.0) }.Cast<(double X, double Y)?>().FirstOrDefault(IsFree) ?? (side / 2.0, -0.5),
				"pressHarder" => (side * BesidePress, 0.0),
				"press" when kind != DeviceGroupKind.Hat && parts.Any(static other => other.Key == "pressHarder") => (-side * BesidePress, 0.0),
				var key => PlaceOf(key) is var (x, y) ? ((double)x, (double)y) : default,
			})];

		bool IsFree((double X, double Y)? place) => !parts.Any(other => other.Key != "pressHarder" && PlaceOf(other.Key) is var (x, y) && (x, y) == place);
	}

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
	internal static double RatioOf(DevicePicture picture) => picture is { Width: > 0, Height: > 0 } ? (double)picture.Width / picture.Height : 1.0;

	/// <summary>A place for a new zone that nothing covers, as large as the least one for a whole control, with its middle as near as there is room.</summary>
	internal static PictureZone FreeForWhole(DevicePicture picture, double middleX, double middleY)
	{
		var (width, height) = (LeastWhole, LeastWhole * RatioOf(picture));
		return Free(picture, new() { Id = string.Empty, Width = width, Height = height }, middleX - width / 2.0, middleY - height / 2.0, width, height);
	}

	/// <summary>The zone at the wanted place, or at the nearest one beside it if there it would be outside of the picture or on another zone.</summary>
	private static PictureZone Free(DevicePicture picture, PictureZone zone, double x, double y, double stepX, double stepY)
	{
		foreach (var (dx, dy) in Around)
		{
			var tried = zone with { X = x + dx * stepX, Y = y + dy * stepY };
			if (tried is { X: >= 0.0, Y: >= 0.0 } && tried.X + tried.Width <= 1.0 && tried.Y + tried.Height <= 1.0 && !picture.Zones.Any(other => other.Arc is null && ZoneCover.Overlap(other, tried, RatioOf(picture))))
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
