using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Something of a device that the profile uses, and that no zone of its pictures stands for.</summary>
/// <param name="Key">Is the same as long as it is the same control.</param>
/// <param name="Lines">Its inputs. Several for a hat, and for grouped inputs. None for a light.</param>
public sealed record UnplacedControl(string Key, string Name, ImmutableArray<ControlLine> Lines)
{
	/// <summary>The group that it is all of.</summary>
	public string? Group { get; init; }

	public ZoneLight? Light { get; init; }

	/// <summary>What its zone gets.</summary>
	public PictureLight? Shines { get; init; }

	public CardSubject? Subject { get; init; }
}

/// <summary>What the picture of a device leaves out: the profile uses it, but nobody has drawn a zone for it.</summary>
public static class UnplacedControls
{
	/// <summary>All of them, the lights first: nothing else of the pane names those.</summary>
	/// <param name="group">The device in the list of inputs.</param>
	/// <param name="lights">Those that no zone has.</param>
	public static ImmutableArray<UnplacedControl> Of(DeviceDto? device, ControlGroup group, IEnumerable<(PictureLight Light, ZoneLight Shown)> lights)
	{
		var onPictures = LinkedZones.OnPictures(device);
		return
		[
			..lights.Select(static pair => new UnplacedControl($"light {pair.Shown.Output!.Id}", pair.Shown.Name, []) { Light = pair.Shown, Shines = pair.Light, Subject = pair.Shown.Subject }),
			..group.Lines.Where(static line => line.InProfile).Select(line => (Line: line, Input: InputNames.OfWord(line.Origin))).Where(static pair => pair.Input is not null)
				.GroupBy(pair => KeyOf(device, pair.Line, pair.Input!.Value)).Where(control => !IsPlaced(device, onPictures, control.Key, control.Select(static pair => pair.Input!.Value)))
				.Select(control => ToControl(device, control.Key, [..control.Select(static pair => pair.Line)])),
		];
	}

	private readonly record struct ControlKey(string? Group, int? Hat, string? Origin);

	// A hat is one control, and so is what the user has grouped. Its zone is one, or one for each part.
	private static ControlKey KeyOf(DeviceDto? device, ControlLine line, DeviceInput input) =>
		InputNames.GroupOf(device, input) is { } part ? new(part.Id, null, null)
		: input.Hat is { } hat ? new(null, hat, null)
		: new(null, null, line.Origin);

	private static bool IsPlaced(DeviceDto? device, HashSet<DeviceInput> onPictures, ControlKey control, IEnumerable<DeviceInput> inputs) => control switch
	{
		{ Group: { } id } => device!.Groups![id].Parts?.Values.Any(part => part.Inputs.Any(onPictures.Contains)) == true,
		{ Hat: { } hat } => onPictures.Any(input => input.Hat == hat),
		_ => inputs.Any(onPictures.Contains),
	};

	private static UnplacedControl ToControl(DeviceDto? device, ControlKey control, ImmutableArray<ControlLine> lines) => control switch
	{
		{ Group: { } id } => new($"group {id}", InputNames.OfGroup(device!, id), lines) { Group = id },
		{ Hat: { } hat } => new($"hat {hat}", device?.Hats?.GetValueOrDefault(hat.ToString(CultureInfo.InvariantCulture))?.Name ?? $"Hat {hat}", lines),
		_ => new(lines[0].Origin, lines[0].End.IsNamed ? lines[0].End.Name : lines[0].Label, lines) { Subject = lines[0].End },
	};

	/// <summary>What it does: in this mode, as a label says it, or else in another one.</summary>
	public static string UseOf(Workspace work, string group, UnplacedControl control)
	{
		if (control.Light is { } light)
		{
			return light.Text;
		}

		var uses = control.Lines.SelectMany(static line => line.Uses).Distinct().ToList();
		if (uses.Count == 0)
		{
			uses = [..control.Lines.SelectMany(line => ControlsModel.Uses(work, group, line.Origin)).Select(static use => use.Text).Distinct()];
		}

		return uses.Count switch
		{
			0 => string.Empty,
			1 => uses[0],
			_ => $"{uses[0]} + {uses.Count - 1} more",
		};
	}

	// ---- Room ----------------------------------------------------------------------------------

	/// <summary>As pic-unplaced has them in pictures.css.</summary>
	public const int LineHeight = 20;

	public const double MostWidth = 280.0;
	private const double Around = 14.0;
	private const double Between = 4.0;
	private const double More = 76.0;
	private const int MostLines = 2;

	/// <summary>How many have room in two lines, and how many lines those take. The rest is behind "and 7 more", which needs room too.</summary>
	/// <param name="width">Of a line.</param>
	/// <param name="first">What stands before the first one.</param>
	/// <param name="count">How many there are.</param>
	/// <param name="widthOf">The width of one of them. Asked only for as many as are needed.</param>
	/// <param name="mostLines">Null for the usual two.</param>
	public static (int Count, int Lines) Fit(double width, double first, int count, Func<int, double> widthOf, int? mostLines = null)
	{
		var most = mostLines ?? MostLines;
		var (line, x) = (1, first + Between);
		// The place of the button for the rest, if the next one has no room.
		var (fits, fitsLines) = (0, 1);
		for (var index = 0; index < count; index++)
		{
			var wide = Math.Min(Math.Min(widthOf(index), MostWidth), width);
			if (x + wide > width && x > 0.0)
			{
				if (line == most)
				{
					return (fits, fitsLines);
				}

				(line, x) = (line + 1, 0.0);
			}

			x += wide + Between;
			if (line < most || x + More <= width)
			{
				(fits, fitsLines) = (index + 1, line);
			}
		}

		return (count, line);
	}

	/// <summary>What one of them needs, with its use behind the name.</summary>
	public static double WidthOf(UnplacedControl control, string use) =>
		(control.Light is null ? 0.0 : PictureLabels.SignWidth) + Math.Ceiling(TextWidth.Of(control.Name, PictureLabels.TextSize) + TextWidth.Of(use, PictureLabels.TextSize)) + (use.Length > 0 ? 5.0 : 0.0) + Around;

	/// <summary>A place in the middle of the picture for a zone of this size, or the nearest one to it with room for a whole control, so that several don't hide each other.</summary>
	public static PictureZone InTheMiddle(DevicePicture picture, PictureZone zone)
	{
		var place = LinkedZones.FreeForWhole(picture, 0.5, 0.5);
		return PictureEdits.Moved(zone, place.X + (place.Width - zone.Width) / 2.0, place.Y + (place.Height - zone.Height) / 2.0);
	}
}
