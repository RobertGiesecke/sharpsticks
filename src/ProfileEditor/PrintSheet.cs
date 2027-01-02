using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A line of a label on a printed picture.</summary>
/// <param name="Part">Which part of the control does it, such as "up". Empty if the control has no parts.</param>
/// <param name="Text">What it does. Empty for nothing.</param>
/// <param name="Device">How much of the text is the device of the output, which goes first where there is no room.</param>
public readonly record struct PrintLine(string Part, string Text, int Device);

/// <summary>A label on a printed picture, with the zones that it is about.</summary>
public sealed record PrintLabel(string Name, ImmutableArray<PrintLine> Lines, ImmutableArray<PictureZone> Zones)
{
	/// <summary>For each zone, which head its arrow has. Empty if all have both.</summary>
	public ImmutableArray<bool?> Heads { get; init; } = [];

	public bool IsRouted => !Lines.IsEmpty;

	/// <summary>The line as it is printed: with its part, and as much as there is room for.</summary>
	public static string TextOf(PrintLine line, double width)
	{
		var part = line.Part.Length == 0 ? string.Empty : $"{line.Part}: ";
		var (use, more) = PictureLabels.Fitting(line.Text, line.Device, string.Empty, width - PictureLabels.WidthFor(part));
		return part + use + more;
	}
}

/// <summary>A picture of a device with its labels, as it goes on paper.</summary>
/// <param name="Height">Of the whole drawing, in pixels. It is always <see cref="PrintSheet.Width"/> wide.</param>
public sealed record PrintPicture(string Device, DevicePicture Picture, ImmutableArray<PrintLabel> Labels, PictureLabels Placed, double Height)
{
	public string Title => Picture.Name is { Length: > 0 } name ? $"{Device}, {name}" : Device;
}

/// <summary>A line of the list of a mode.</summary>
/// <param name="Device">Where the input is. Empty if it is in no single place.</param>
/// <param name="Input">What is pressed or moved.</param>
/// <param name="Does">What that does.</param>
public readonly record struct PrintRow(string Device, string Input, string Does);

/// <summary>A mode on paper.</summary>
/// <param name="How">How one gets into it. Null for the first one.</param>
/// <param name="Else">What all the other controls do. Null if the list has everything.</param>
public sealed record PrintMode(LayerDto Layer, string Name, string? How, string? Else, ImmutableArray<PrintRow> Rows);

/// <summary>What the page for printing shows of a profile: each picture of its devices with its labels, and a list for each mode.</summary>
public static class PrintSheet
{
	/// <summary>What fits on A4 and on Letter with the margins of the page, in pixels.</summary>
	public const double Width = 700.0;

	/// <summary>A picture is printed in the first of these heights in which all labels have room. The last one fills a page.</summary>
	private static ReadOnlySpan<double> Heights => [420.0, 540.0, 680.0, 860.0];

	/// <summary>The pictures with what the controls do in one mode. Lights have no label: they are nothing to press.</summary>
	/// <param name="work">The profile as it is edited.</param>
	/// <param name="layerId">The mode.</param>
	/// <param name="isAll">Also the controls that do nothing there.</param>
	public static ImmutableArray<PrintPicture> Pictures(Workspace work, string layerId, bool isAll)
	{
		// A workspace of its own: the mode that is edited stays as it is.
		var own = new Workspace(work.ProfileId, work.Revision, work.Document);
		if (work.Custom is { } custom)
		{
			own.SetCustom(custom);
		}

		own.SelectLayer(layerId);
		var pictures = ImmutableArray.CreateBuilder<PrintPicture>();
		foreach (var group in ControlsModel.Inputs(own))
		{
			if (PictureZones.AliasOf(own.Document, group.Id) is not { } alias)
			{
				continue;
			}

			var device = own.Document.Devices![alias];
			foreach (var picture in DevicePictures.Of(device))
			{
				ImmutableArray<PrintLabel> labels = [..LinkedZones.Blocks(device, picture).Select(block => LabelOf(own, alias, device, group.Lines, picture, block)).OfType<PrintLabel>().Where(label => isAll || label.IsRouted)];
				var (placed, height) = Place(picture, labels);
				pictures.Add(new(group.Name, picture, labels, placed, height));
			}
		}

		return pictures.ToImmutable();
	}

	private static (PictureLabels Placed, double Height) Place(DevicePicture picture, ImmutableArray<PrintLabel> labels)
	{
		PictureLabel[] sizes = [..labels.Select(SizeOf)];
		foreach (var height in Heights)
		{
			var placed = PictureLabels.Place((Width, height), LinkedZones.RatioOf(picture), sizes, LabelsShown.All);
			if (placed.Hidden == 0 || height == Heights[^1])
			{
				return (placed, height);
			}
		}

		throw new InvalidOperationException("There is always a last height.");
	}

	private static PictureLabel SizeOf(PrintLabel label) => new()
	{
		Zone = label.Zones[0], Others = [..label.Zones.Skip(1)], Heads = label.Heads, IsRouted = label.IsRouted, Lines = label.Zones.Length == 1 ? [] : [..label.Zones.Select(static _ => PictureLabel.Name)],
		Width = label.Lines.Select(static line => PictureLabels.WidthFor((line.Part.Length == 0 ? string.Empty : $"{line.Part}: ") + line.Text)).Append(NameWidth(label.Name)).Max(),
		Height = PictureLabels.NameHeight + PictureLabels.LineHeight * label.Lines.Length + 2.0,
	};

	// It is bold.
	private static double NameWidth(string name) => Math.Ceiling(PictureLabels.WidthFor(name) * 1.05);

	private static PrintLabel? LabelOf(Workspace work, string alias, DeviceDto device, ImmutableArray<ControlLine> lines, DevicePicture picture, ZoneBlock block)
	{
		ImmutableArray<PictureZone> zones = [..block.Zones.Select(index => picture.Zones[index]).Where(static zone => zone.IsAssigned)];
		if (zones.IsEmpty)
		{
			return null;
		}

		ImmutableArray<bool?> heads = !zones.Any(static zone => zone.Arc is { OneHead: true }) ? []
			: [..zones.Select(zone => zone is { Axis: { } axis, Arc: { OneHead: true } arc } ? AxisArcs.OnlyHead(arc, DetailsInput.Rest(work.Document, new DeviceAxisSourceDto { Device = alias, Axis = axis }, work.Kinds)) : null)];
		if (block.Group is { } group)
		{
			var keys = zones.Any(zone => LinkedZones.WholeOf(device, zone) is not null) ? null : zones.Select(zone => LinkedZones.PartOf(device, zone)?.Part).OfType<GroupPartDto>().ToHashSet();
			return new(InputNames.OfGroup(device, group),
			[
				..GroupParts.InOrder(device.Groups![group]).Where(part => keys?.Contains(part.Part) != false)
					.SelectMany(part => lines.Where(line => PictureZones.IsFor(part.Part.Inputs.ToHashSet(), line)).Take(1).SelectMany(line => LinesOf(line, part.Kind.Word))),
			], zones) { Heads = heads };
		}

		var inputs = LinkedZones.InputsOf(device, zones[0]).ToHashSet();
		var own = lines.Where(line => PictureZones.IsFor(inputs, line)).ToList();
		if (zones[0] is { Hat: { } hat, Direction: null })
		{
			// A whole hat that is in no group: each direction that does something has a line.
			return new(device.Hats?.GetValueOrDefault(hat.ToString(CultureInfo.InvariantCulture))?.Name ?? $"Hat {hat}",
				[..own.SelectMany(static line => LinesOf(line, line.End.Points is { } way ? InputNames.OfDirection(way) : line.Label))], zones);
		}

		return own is [var only, ..] ? new(only.End.IsNamed ? only.End.Name : only.Label, [..LinesOf(only, string.Empty)], zones) { Heads = heads }
			: new PrintLabel(LinkedZones.InputOf(zones[0]) is { } input ? InputNames.Word(input) : string.Empty, [], zones) { Heads = heads };

		static IEnumerable<PrintLine> LinesOf(ControlLine line, string part) => line.Uses.Select(use => new PrintLine(part, use, line.DeviceIn(use)));
	}

	/// <summary>All modes in the order of the tree. Those after the first have only what is different in them.</summary>
	public static ImmutableArray<PrintMode> Modes(Workspace work)
	{
		var own = new Workspace(work.ProfileId, work.Revision, work.Document);
		if (work.Custom is { } custom)
		{
			own.SetCustom(custom);
		}

		var modes = ImmutableArray.CreateBuilder<PrintMode>();
		foreach (var row in ModeTree.Rows(own.Layers, string.Empty))
		{
			own.SelectLayer(row.Layer.Id);
			ImmutableArray<PrintRow> rows = [..ModeRoutes.For(own).Where(static route => route.From is null).SelectMany(route => RowsOf(own.Document, route))];
			var order = rows.Select(static route => route.Device).Distinct().ToList();
			modes.Add(new(row.Layer, row.Name, HowTo(own.Document, row.Layer), ElseOf(own.Layers, row.Layer), [..rows.OrderBy(route => order.IndexOf(route.Device))]));
		}

		return modes.ToImmutable();
	}

	private static IEnumerable<PrintRow> RowsOf(ProfileDocument document, ModeRoute row)
	{
		var text = new RouteText(document);
		var (route, input) = (row.Line.Route, row.Line.Input);
		var name = input.Name;
		if (row.Block is not null)
		{
			yield return new(input.Group, name, "nothing here");
			yield break;
		}

		if (route is MacroRouteDto macro)
		{
			var steps = Steps(document, macro);
			yield return new(input.Group, name, macro.Name is { Length: > 0 } called ? steps.Length == 0 ? called : $"{called}: {steps}" : steps);
			yield break;
		}

		var outputs = text.Outputs(route);
		yield return new(input.Group, name, outputs.IsEmpty ? row.Line.Output.Full : string.Join(", ", outputs.Select(static end => end.Full)));
	}

	private static string Steps(ProfileDocument document, MacroRouteDto macro)
	{
		var (press, release) = (ModeSteps.Read(document, macro.OnPress), ModeSteps.Read(document, macro.OnRelease));
		var first = press.IsEmpty ? string.Empty : ChangeText.Join(document, press);
		return release.IsEmpty ? first : $"{first}{(press.IsEmpty ? string.Empty : "; ")}when released: {ChangeText.Join(document, release)}";
	}

	/// <summary>In the words of a sentence that begins with the name of the mode.</summary>
	private static string? HowTo(ProfileDocument document, LayerDto layer)
	{
		if (ProfileIds.IsMain(layer.Id))
		{
			return null;
		}

		var text = new RouteText(document);
		string[] ways =
		[
			..ModeTree.Controls(document, layer.Id).Select(control => control switch
			{
				HoldLayerDto { Source: ExpressionSourceDto } hold => $"{(hold.Inverted == true ? "unless" : "while")} {text.Source(hold.Source).Full}",
				HoldLayerDto { Inverted: true } hold => $"until {text.Source(hold.Source).Full} is pressed",
				HoldLayerDto hold => $"while {text.Source(hold.Source).Full} is held",
				CycleLayersDto cycle => $"each press of {text.Source(cycle.Source).Full} goes on to the next mode",
				_ => string.Empty,
			}).Where(static way => way.Length > 0),
		];
		return ways.Length == 0 ? null : string.Join(", or ", ways);
	}

	private static string? ElseOf(ImmutableArray<LayerDto> layers, LayerDto layer) =>
		layer.TakesOverNothing == true ? "No other routes here."
		: ModeTree.ParentId(layer) is { } parent ? $"Everything else as in {ModeTree.Name(layers, parent)}." : null;

	/// <summary>What belongs to no mode: where the profile starts, what goes back to the mode before, and what pauses it.</summary>
	public static ImmutableArray<string> Always(ProfileDocument document)
	{
		var text = new RouteText(document);
		return
		[
			..document.StartsIn is null ? [] : (string[])[$"Starts in {StartMode.Text(document)}."],
			..ModeBacks.Of(document).Select(back => text.Source(back.Source) is { Pressed: not null } press ? $"{press.Full}, goes back to the mode before." : $"Each press of {text.Source(back.Source).Full} goes back to the mode before."),
			..document.PausedWhile is null ? [] : (string[])[$"{StartMode.PausedNow(document, isFull: true)}."],
		];
	}

	/// <summary>The border of a zone as it is seen, as the points of a polygon on the drawing.</summary>
	public static string Outline(PictureZone zone, LabelRect picture)
	{
		var (x, y) = ZoneTilts.MiddleOf(zone);
		return string.Join(' ', ZoneTilts.Outline(zone, zone.Width * picture.Width, zone.Height * picture.Height)
			.Select(point => string.Create(CultureInfo.InvariantCulture, $"{picture.X + x * picture.Width + point.X:0.#},{picture.Y + y * picture.Height + point.Y:0.#}")));
	}
}