using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SharpSticks.Profiles;

public enum PictureZoneShape
{
	Rectangle,
	Ellipse,
}

/// <summary>
/// A light of a device, or something else on it that shows a value. The output of a profile that sets it has the same type and settings.
/// The device isn't among them, because the picture is the device's own.
/// </summary>
/// <param name="Type">See <see cref="ValueOutputDto.Type"/>.</param>
/// <param name="Package">See <see cref="ValueOutputDto.Package"/>.</param>
/// <param name="Settings">The settings that say which one it is, as JSON from <see cref="TextOf"/>, so that two of them can be compared.</param>
public sealed record PictureLight(string Type, string? Package, string Settings)
{
	/// <summary>The settings as a text that is the same in any order.</summary>
	public static string TextOf(IEnumerable<KeyValuePair<string, JsonNode?>> settings) =>
		new JsonObject(settings.OrderBy(static entry => entry.Key, StringComparer.Ordinal).Select(static entry => KeyValuePair.Create(entry.Key, entry.Value?.DeepClone()))).ToJsonString();

	/// <summary>A copy, for whoever changes it.</summary>
	public JsonObject Values => JsonNode.Parse(Settings) as JsonObject ?? [];
}

/// <summary>How a zone lies in the picture, as a pin that stands upright on it. All in degrees, from the right by the bottom.</summary>
public sealed record ZoneTilt
{
	/// <summary>The farthest that a zone can lean. Any further, nothing of it could be seen.</summary>
	public const double MostLean = 85.0;

	/// <summary>How far the pin leans. 0: it points at the viewer, and the zone is flat in the picture.</summary>
	public double Lean { get; init; }

	/// <summary>Where the pin points to in the picture. That side of the zone is the far one.</summary>
	public double Towards { get; init; }

	/// <summary>The zone turned on its own surface, before it leans.</summary>
	public double Turn { get; init; }
}

/// <summary>Which way of a stick an arrow shows.</summary>
public enum AxisWay
{
	/// <summary>Around its upright. The middle of the arrow is towards the player.</summary>
	Twist,

	/// <summary>Tilted from side to side. The middle of the arrow is at the top.</summary>
	Sides,

	/// <summary>Tilted away from the player and back.</summary>
	Forward,
}

/// <summary>What is taken out of an arrow, so that it leaves room for the grip.</summary>
public sealed record ArcGap
{
	/// <summary>Where the piece for the low half of the axis ends. An angle like <see cref="AxisArc.From"/>.</summary>
	public double From { get; init; }

	/// <summary>Where the piece for its high half begins.</summary>
	public double To { get; init; }
}

/// <summary>
/// How the device stands in a picture: a ring that lies on its round base, and its upright. Places and lengths are shares of the picture's width, also those
/// from its top. Angles are in degrees as in <see cref="ZoneTilt"/>, whose pin is the upright here.
/// </summary>
public sealed record PictureView
{
	/// <summary>The middle of the ring.</summary>
	public double X { get; init; }

	/// <inheritdoc cref="X"/>
	public double Y { get; init; }

	public double Radius { get; init; }

	/// <summary>From 0, seen from above, to 180. More than 90: seen from below.</summary>
	public double Lean { get; init; }

	/// <summary>Which way is up in the picture.</summary>
	public double Towards { get; init; }

	/// <summary>Where on the ring the side is that points away from the player.</summary>
	public double Turn { get; init; }
}

/// <summary>
/// An arrow for the way of an axis: a piece of a circle that lies as the <see cref="PictureZone.Tilt"/> of its zone says. Lengths and places are shares of the
/// picture's width, also those from its top. Angles are in degrees, from the right by the bottom.
/// </summary>
public sealed record AxisArc
{
	/// <summary>The middle of the circle: what a stick is tilted around, or the middle of its grip.</summary>
	public double X { get; init; }

	/// <inheritdoc cref="X"/>
	public double Y { get; init; }

	/// <summary>That of the circle, as it is before it leans.</summary>
	public double Radius { get; init; }

	/// <summary>Where the axis is at its low end.</summary>
	public double From { get; init; }

	/// <summary>Where the axis is at its high end. Can be less than <see cref="From"/>.</summary>
	public double To { get; init; }

	/// <summary>The far half is behind the device.</summary>
	public bool Behind { get; init; }

	/// <summary>Null for an arrow in one piece.</summary>
	public ArcGap? Gap { get; init; }

	/// <summary>For an axis that rests at an end: only the other end has a head. It has both while the axis rests in the middle, or while there is a <see cref="Gap"/>.</summary>
	public bool OneHead { get; init; }

	/// <summary>
	/// Set for an arrow that lies by the <see cref="DevicePicture.View"/> of its picture. The tilt and the angles are worked out from that then, and stored all
	/// the same, so whoever only draws it needs nothing of this.
	/// </summary>
	public AxisWay? By { get; init; }

	/// <summary>
	/// How much wider the band may be than usual, and how much larger its signs are. Both are shares of the picture's width, so an arrow on a picture that was cut
	/// out of a wider one has more than 1 here, and looks as it did before.
	/// </summary>
	public double Scale { get; init; } = 1.0;
}

/// <summary>
/// A part of a picture that stands for one control of the device. Its place is in shares of the picture,
/// 0 to 1 from the left and from the top, so it stays right at every size.
/// </summary>
public sealed record PictureZone
{
	/// <summary>Stays the same when the zone is moved, so that two states of a profile can be compared.</summary>
	public required string Id { get; init; }

	public PictureZoneShape Shape { get; init; }
	public double X { get; init; }
	public double Y { get; init; }
	public double Width { get; init; }
	public double Height { get; init; }

	/// <summary>Null for a zone that is flat in the picture. Its place and size are those from before it leans, around its middle.</summary>
	public ZoneTilt? Tilt { get; init; }

	/// <summary>
	/// The zone of an axis can be an arrow. Its place and size are those of the arrow then, as far as that is on the picture, so an editor
	/// that doesn't know it still shows a zone there.
	/// </summary>
	public AxisArc? Arc { get; init; }

	/// <summary>At most one of the four is set. None: the zone stands for nothing yet.</summary>
	public Axis? Axis { get; init; }

	public int? Button { get; init; }

	/// <summary>The hat as a whole, in every direction, or one of them with <see cref="Direction"/>.</summary>
	public int? Hat { get; init; }

	/// <summary>
	/// Only this direction of <see cref="Hat"/>, for one that is a part of a group. An editor that doesn't know it still
	/// shows the hat as a whole.
	/// </summary>
	public HatDirection? Direction { get; init; }

	/// <summary>A key of <see cref="DeviceDto.Groups"/>: the control as a whole, with all its parts.</summary>
	public string? Group { get; init; }

	/// <summary>For a zone of a whole control with a press and a second one: the second one is on the left, as on the other side of a device. False: on the right.</summary>
	public bool IsSecondPressLeft { get; init; }

	/// <summary>The light that is there. A zone can have one besides its control: a button that shines.</summary>
	public PictureLight? Light { get; init; }

	/// <summary>
	/// The upper left corner of its label, if the user put it somewhere. In shares of the picture like the zone, but below 0 or above 1 beside
	/// the picture. Set together with <see cref="LabelY"/>; without both of them the label places itself.
	/// </summary>
	public double? LabelX { get; init; }

	/// <inheritdoc cref="LabelX"/>
	public double? LabelY { get; init; }

	/// <summary>
	/// Zones of the same input with the same text here share a label, and one that nobody else has it with has a label of its own. Null: the editor
	/// decides, which gives the parts of a group one label on each side of the device, and all other zones their own.
	/// </summary>
	public string? Label { get; init; }

	/// <summary>It stands for a control. A zone for only a light doesn't.</summary>
	public bool IsAssigned => Axis is not null || Button is not null || Hat is not null || Group is not null;

	/// <summary>Without its control. A light stays.</summary>
	public PictureZone Without() => this with { Axis = null, Button = null, Hat = null, Direction = null, Group = null, IsSecondPressLeft = false };
}

/// <summary>A photo of a device. The bytes are a file in <see cref="DevicePictures.Folder"/>, which the profile only names.</summary>
public sealed record DevicePicture
{
	/// <inheritdoc cref="PictureZone.Id"/>
	public required string Id { get; init; }

	/// <summary>Named by its content, see <see cref="DevicePictures.IsFileName"/>.</summary>
	public required string File { get; init; }

	/// <summary>The user's word for the angle, such as "Back".</summary>
	public string? Name { get; init; }

	/// <summary>In pixels, so that the page knows the shape before the file is there.</summary>
	public int Width { get; init; }

	public int Height { get; init; }

	/// <summary>Null until somebody has said how the device stands in it.</summary>
	public PictureView? View { get; init; }

	public ImmutableArray<PictureZone> Zones { get; init; } = [];
}

/// <summary>
/// The pictures of a device and their zones. They are data of the editor in <see cref="DeviceDto.Ui"/>, which the
/// library keeps and never reads. So a version, a branch or a shared device file carries them along as names.
/// </summary>
public static partial class DevicePictures
{
	/// <summary>Beside the profiles.</summary>
	public const string Folder = "pictures";

	/// <summary>In <see cref="DeviceDto.Ui"/>.</summary>
	public const string Key = "pictures";

	/// <summary>A larger file is refused. The page scales a picture down first, so only a strange one gets near this.</summary>
	public const int MaxBytes = 2 * 1024 * 1024;

	/// <summary>The longer side that the page scales a picture down to, in pixels.</summary>
	public const int MaxSide = 1600;

	// The SHA-256 of the content and what it is. Nothing else is ever read from or written to the folder.
	[GeneratedRegex("(?<![0-9a-f])[0-9a-f]{64}\\.(?:webp|jpg)(?![0-9a-z])")]
	private static partial Regex FileName();

	public static bool IsFileName(string? name) => name is { Length: 69 or 68 } && FileName().Match(name) is { Success: true, Length: var length } && length == name.Length;

	/// <summary>Every picture that a text names: a profile, a version, a draft or a device file, whatever its format is.</summary>
	public static IEnumerable<string> FileNamesIn(string text) => FileName().Matches(text).Select(static match => match.Value);

	/// <summary>The text with other names for some of the pictures. All at once, so two can swap theirs.</summary>
	public static string Rename(string text, IReadOnlyDictionary<string, string> names) =>
		names.Count == 0 ? text : FileName().Replace(text, match => names.GetValueOrDefault(match.Value, match.Value));

	public static ImmutableArray<DevicePicture> Of(DeviceDto? device) => Read(device?.Ui);

	/// <summary>What isn't a picture is left out, so a file from a newer or a broken editor does no harm.</summary>
	public static ImmutableArray<DevicePicture> Read(JsonObject? ui)
	{
		if (ui?[Key] is not JsonArray list)
		{
			return [];
		}

		var pictures = ImmutableArray.CreateBuilder<DevicePicture>();
		foreach (var node in list)
		{
			if (node is not JsonObject item || Text(item, "file") is not { } file || !IsFileName(file))
			{
				continue;
			}

			var view = item["view"] is JsonObject stands ? ReadView(stands) : null;
			var zones = ImmutableArray.CreateBuilder<PictureZone>();
			foreach (var zone in item["zones"] as JsonArray ?? [])
			{
				if (zone is JsonObject part && ReadZone(part, $"z{zones.Count + 1}") is { } read)
				{
					// Without a view there is nothing to lie by.
					zones.Add(view is null && read.Arc is { By: not null } arc ? read with { Arc = arc with { By = null } } : read);
				}
			}

			pictures.Add(new()
			{
				Id = Text(item, "id") ?? $"p{pictures.Count + 1}",
				File = file,
				Name = Text(item, "name"),
				Width = (int)(Number(item, "width") ?? 0),
				Height = (int)(Number(item, "height") ?? 0),
				View = view,
				Zones = zones.ToImmutable(),
			});
		}

		return pictures.ToImmutable();
	}

	private static PictureZone? ReadZone(JsonObject zone, string fallbackId)
	{
		if (Number(zone, "x") is not { } x || Number(zone, "y") is not { } y || Number(zone, "width") is not { } width || Number(zone, "height") is not { } height)
		{
			return null;
		}

		Axis? axis = Text(zone, "axis") is { } name && ControlNames.TryParseAxis(name, out var parsed) ? parsed : null;
		var button = axis is null ? (int?)Number(zone, "button") : null;
		var hat = axis is null && button is null ? (int?)Number(zone, "hat") : null;
		// Half a place is none.
		var (labelX, labelY) = Number(zone, "labelX") is { } left && Number(zone, "labelY") is { } top ? (left, top) : ((double?)null, (double?)null);
		return new()
		{
			Id = Text(zone, "id") ?? fallbackId,
			Shape = Text(zone, "shape") == "ellipse" ? PictureZoneShape.Ellipse : PictureZoneShape.Rectangle,
			X = x,
			Y = y,
			Width = width,
			Height = height,
			Tilt = zone["tilt"] is JsonObject tilt ? ReadTilt(tilt) : null,
			Arc = axis is not null && zone["arc"] is JsonObject arc ? ReadArc(arc) : null,
			Axis = axis,
			Button = button,
			Hat = hat,
			Direction = hat is not null && Text(zone, "direction") is { } way && HatDto.TryParseDirection(way, out var direction) ? direction : null,
			Group = axis is null && button is null && hat is null ? Text(zone, "group") : null,
			IsSecondPressLeft = Text(zone, "secondPress") == "left",
			Light = zone["light"] is JsonObject light && Text(light, "type") is { } type ? new(type, Text(light, "package"), PictureLight.TextOf(light["values"] as JsonObject ?? [])) : null,
			LabelX = labelX,
			LabelY = labelY,
			Label = Text(zone, "label"),
		};
	}

	private static ZoneTilt? ReadTilt(JsonObject tilt)
	{
		var read = new ZoneTilt { Lean = Math.Clamp(Number(tilt, "lean") ?? 0.0, 0.0, ZoneTilt.MostLean), Towards = Number(tilt, "towards") ?? 0.0, Turn = Number(tilt, "turn") ?? 0.0 };
		return read is { Lean: 0.0, Turn: 0.0 } ? null : read;
	}

	private static JsonObject WriteTilt(ZoneTilt tilt)
	{
		var item = new JsonObject { ["lean"] = Math.Round(tilt.Lean, 1), ["towards"] = Math.Round(tilt.Towards, 1) };
		if (tilt.Turn != 0.0)
		{
			item["turn"] = Math.Round(tilt.Turn, 1);
		}

		return item;
	}

	private static AxisArc? ReadArc(JsonObject arc) =>
		Number(arc, "x") is { } x && Number(arc, "y") is { } y && Number(arc, "radius") is > 0.0 and var radius && Number(arc, "from") is { } from && Number(arc, "to") is { } to && from != to
			? new()
			{
				X = x, Y = y, Radius = radius, From = from, To = to,
				Behind = arc["behind"] is JsonValue value && value.TryGetValue<bool>(out var isBehind) && isBehind,
				Gap = arc["gap"] is JsonObject gap && Number(gap, "from") is { } low && Number(gap, "to") is { } high && IsInOrder(from, low, high, to) ? new() { From = low, To = high } : null,
				OneHead = arc["oneHead"] is JsonValue one && one.TryGetValue<bool>(out var hasOne) && hasOne,
				By = Text(arc, "by") switch { "twist" => AxisWay.Twist, "sides" => AxisWay.Sides, "forward" => AxisWay.Forward, _ => null },
				Scale = Math.Clamp(Number(arc, "scale") ?? 1.0, 1.0, 30.0),
			}
			: null;

	private static bool IsInOrder(double from, double low, double high, double to) => from < to ? from < low && low < high && high < to : from > low && low > high && high > to;

	private static PictureView? ReadView(JsonObject view) =>
		Number(view, "x") is { } x && Number(view, "y") is { } y && Number(view, "radius") is > 0.0 and var radius
			? new() { X = x, Y = y, Radius = radius, Lean = Math.Clamp(Number(view, "lean") ?? 0.0, 0.0, 180.0), Towards = Number(view, "towards") ?? -90.0, Turn = Number(view, "turn") ?? -90.0 }
			: null;

	private static JsonObject WriteView(PictureView view) => new()
	{
		["x"] = Math.Round(view.X, 4), ["y"] = Math.Round(view.Y, 4), ["radius"] = Math.Round(view.Radius, 4),
		["lean"] = Math.Round(view.Lean, 1), ["towards"] = Math.Round(view.Towards, 1), ["turn"] = Math.Round(view.Turn, 1),
	};

	private static JsonObject WriteArc(AxisArc arc)
	{
		var item = new JsonObject
		{
			["x"] = Math.Round(arc.X, 4), ["y"] = Math.Round(arc.Y, 4), ["radius"] = Math.Round(arc.Radius, 4),
			["from"] = Math.Round(arc.From, 1), ["to"] = Math.Round(arc.To, 1),
		};
		if (arc.Behind)
		{
			item["behind"] = true;
		}

		if (arc.Gap is { } gap)
		{
			item["gap"] = new JsonObject { ["from"] = Math.Round(gap.From, 1), ["to"] = Math.Round(gap.To, 1) };
		}

		if (arc.OneHead)
		{
			item["oneHead"] = true;
		}

		if (arc.By is { } by)
		{
			item["by"] = by switch { AxisWay.Twist => "twist", AxisWay.Sides => "sides", _ => "forward" };
		}

		if (arc.Scale > 1.0)
		{
			item["scale"] = Math.Round(arc.Scale, 3);
		}

		return item;
	}

	/// <summary>The device with these pictures. Whatever else its <see cref="DeviceDto.Ui"/> has stays.</summary>
	public static DeviceDto With(DeviceDto device, ImmutableArray<DevicePicture> pictures) => device with { Ui = Write(device.Ui, pictures) };

	/// <returns>Null if nothing is left in it.</returns>
	public static JsonObject? Write(JsonObject? ui, ImmutableArray<DevicePicture> pictures)
	{
		// A node belongs to one tree, and the old one is still that of an earlier state of the profile.
		var next = (JsonObject?)ui?.DeepClone() ?? [];
		next.Remove(Key);
		if (!pictures.IsDefaultOrEmpty)
		{
			var list = new JsonArray();
			foreach (var picture in pictures)
			{
				var item = new JsonObject { ["id"] = picture.Id, ["file"] = picture.File };
				if (picture.Name is { Length: > 0 } name)
				{
					item["name"] = name;
				}

				if (picture is { Width: > 0, Height: > 0 })
				{
					item["width"] = picture.Width;
					item["height"] = picture.Height;
				}

				if (picture.View is { } view)
				{
					item["view"] = WriteView(view);
				}

				if (!picture.Zones.IsDefaultOrEmpty)
				{
					var zones = new JsonArray();
					// As nodes: the Add for any type would need reflection.
					foreach (var zone in picture.Zones)
					{
						zones.Add((JsonNode)WriteZone(zone));
					}

					item["zones"] = zones;
				}

				list.Add((JsonNode)item);
			}

			next[Key] = list;
		}

		return next.Count == 0 ? null : next;
	}

	private static JsonObject WriteZone(PictureZone zone)
	{
		var item = new JsonObject { ["id"] = zone.Id };
		if (zone.Shape == PictureZoneShape.Ellipse)
		{
			item["shape"] = "ellipse";
		}

		// Finer than a pixel of the largest picture, and short in the file.
		item["x"] = Math.Round(zone.X, 4);
		item["y"] = Math.Round(zone.Y, 4);
		item["width"] = Math.Round(zone.Width, 4);
		item["height"] = Math.Round(zone.Height, 4);
		if (zone.Tilt is { } tilt)
		{
			item["tilt"] = WriteTilt(tilt);
		}

		if (zone.Axis is { } axis)
		{
			var name = axis.ToStringFast();
			item["axis"] = char.ToLowerInvariant(name[0]) + name[1..];
			if (zone.Arc is { } arc)
			{
				item["arc"] = WriteArc(arc);
			}
		}
		else if (zone.Button is { } button)
		{
			item["button"] = button;
		}
		else if (zone.Hat is { } hat)
		{
			item["hat"] = hat;
			if (zone.Direction is { } direction)
			{
				item["direction"] = HatDto.Key(direction);
			}
		}
		else if (zone.Group is { } group)
		{
			item["group"] = group;
		}

		if (zone.IsSecondPressLeft)
		{
			item["secondPress"] = "left";
		}

		if (zone.Light is { } light)
		{
			var stored = new JsonObject { ["type"] = light.Type };
			if (light.Package is { } package)
			{
				stored["package"] = package;
			}

			stored["values"] = light.Values;
			item["light"] = stored;
		}

		if (zone is { LabelX: { } labelX, LabelY: { } labelY })
		{
			item["labelX"] = Math.Round(labelX, 4);
			item["labelY"] = Math.Round(labelY, 4);
		}

		if (zone.Label is { Length: > 0 } label)
		{
			item["label"] = label;
		}

		return item;
	}

	private static string? Text(JsonObject item, string name) =>
		item[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

	// A value that was read from a file gives any kind of number. One that was put there by Write gives only its own kind.
	private static double? Number(JsonObject item, string name) => item[name] is not JsonValue value ? null
		: value.TryGetValue<double>(out var number) ? double.IsFinite(number) ? number : null
		: value.TryGetValue<int>(out var whole) ? whole
		: null;
}
