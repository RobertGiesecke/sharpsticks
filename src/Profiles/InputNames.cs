using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>Where an input is in the groups of its device.</summary>
public sealed record GroupedInput
{
	/// <summary>A key of <see cref="DeviceDto.Groups"/>.</summary>
	public required string Id { get; init; }

	public required DeviceGroupDto Group { get; init; }
	public required GroupPart Kind { get; init; }
	public required GroupPartDto Part { get; init; }
}

/// <summary>
/// What an input of a device is called, for every text that names one. The user's name comes first, then its part of
/// a group, "Hat 2 right", then the device's word, "Button 12".
/// </summary>
public static class InputNames
{
	/// <summary>An axis as the user reads it: "Slider 1", not the code name "Slider1".</summary>
	public static string OfAxis(Axis axis)
	{
		var name = axis.ToString();
		var digit = name.AsSpan().IndexOfAnyInRange('0', '9');
		return digit > 0 ? $"{name[..digit]} {name[digit..]}" : name;
	}

	/// <summary>"up right".</summary>
	public static string OfDirection(HatDirection direction) => direction switch
	{
		HatDirection.UpRight => "up right",
		HatDirection.DownRight => "down right",
		HatDirection.DownLeft => "down left",
		HatDirection.UpLeft => "up left",
		_ => direction.ToString().ToLowerInvariant(),
	};

	/// <summary>The device's word, whatever the user calls it: "Button 12", "Hat 1 up right".</summary>
	public static string Word(DeviceInput input) => input switch
	{
		{ Axis: { } axis } => OfAxis(axis),
		{ Button: { } button } => $"Button {Key(button)}",
		{ Hat: { } hat, Direction: { } direction } => $"Hat {Key(hat)} {OfDirection(direction)}",
		_ => string.Empty,
	};

	/// <summary>The input that <see cref="Word"/> has this word for. Null if there is none.</summary>
	public static DeviceInput? OfWord(string word)
	{
		if (word.StartsWith("Button ", StringComparison.Ordinal))
		{
			return int.TryParse(word.AsSpan("Button ".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var button) ? DeviceInput.OfButton(button) : null;
		}

		if (word.Split(' ', 3) is ["Hat", var number, var way] && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var hat))
		{
			foreach (var direction in Enum.GetValues<HatDirection>())
			{
				if (OfDirection(direction) == way)
				{
					return DeviceInput.OfHat(hat, direction);
				}
			}
		}

		foreach (var axis in Enum.GetValues<Axis>())
		{
			if (OfAxis(axis) == word)
			{
				return DeviceInput.Of(axis);
			}
		}

		return null;
	}

	/// <summary>The name that the user gave this input itself.</summary>
	public static string? Own(DeviceDto? device, DeviceInput input) => device is null ? null : Filled(input switch
	{
		{ Axis: { } axis } => AxisReading.Entry(device, axis)?.Name,
		{ Button: { } button } => device.Buttons?.GetValueOrDefault(Key(button))?.Name,
		{ Hat: { } hat, Direction: { } direction } => device.Hats?.GetValueOrDefault(Key(hat))?.Directions?.GetValueOrDefault(HatDto.Key(direction))?.Name,
		_ => null,
	});

	/// <summary>What to show for an input: a name, or else <see cref="Shown"/>.</summary>
	public static string Name(DeviceDto? device, DeviceInput input) =>
		Given(device, input) ?? (IsShownAsPart(device, input) ? null : OfWholeHat(device, input)) ?? Shown(device, input);

	/// <summary>Whether <see cref="Name"/> is made of a name that the user gave. Otherwise it needs the device beside it.</summary>
	public static bool IsNamed(DeviceDto? device, DeviceInput input) =>
		Given(device, input) is not null || (!IsShownAsPart(device, input) && OfWholeHat(device, input) is not null);

	/// <summary>The part of its group, or the device's word: no group, or the group prefers it. Never the user's name for the input.</summary>
	public static string Shown(DeviceDto? device, DeviceInput input) =>
		GroupOf(device, input) is { } grouped && grouped.Group.ShowAs != GroupShownAs.Input ? PartName(device!, grouped) : Word(input);

	/// <summary>The input with its device, "Right stick, Hat 2 right".</summary>
	/// <param name="deviceName">What the device is called where this stands.</param>
	public static string Place(string deviceName, DeviceDto? device, DeviceInput input) => $"{deviceName}, {Shown(device, input)}";

	/// <summary>
	/// "Button 12", or "Button 18 and Hat 1 right" for a part that the device reports twice. It follows "reported as". Null
	/// for an input without a group: nothing else is ever shown for it.
	/// </summary>
	public static string? ReportedAs(DeviceDto? device, DeviceInput input) =>
		GroupOf(device, input) is { } grouped ? string.Join(" and ", grouped.Part.Inputs.Select(Hardware)) : null;

	/// <summary>The device's word where it stands behind that of a part: "Button 12", or "X axis", because "Stick X" is followed by it.</summary>
	public static string Hardware(DeviceInput input) => input.Axis is { } axis and not (Axis.Slider1 or Axis.Slider2) ? $"{OfAxis(axis)} axis" : Word(input);

	/// <summary>What stands behind the name of a part in a list, "Button 27, Hat 2 down": everything that the device calls it and the name doesn't say. Null for nothing.</summary>
	public static string? Beside(DeviceDto? device, DeviceInput input) =>
		GroupOf(device, input) is { } grouped && Shown(device, input) is var shown
		&& string.Join(", ", grouped.Part.Inputs.Where(each => Word(each) != shown).Select(Hardware)) is { Length: > 0 } words ? words : null;

	/// <summary>Everything a search finds an input by, whichever of it is shown.</summary>
	public static ImmutableArray<string> SearchWords(DeviceDto? device, DeviceInput input)
	{
		var grouped = GroupOf(device, input);
		IEnumerable<string?> words =
		[
			Name(device, input),
			OfWholeHat(device, input),
			grouped is null ? null : PartName(device!, grouped),
			..(grouped?.Part.Inputs ?? [input]).SelectMany(each => (string?[])[Own(device, each), Word(each)]),
		];
		return [..words.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
	}

	/// <summary>
	/// The input that stands for its part of a group in a list: the button, where the device reports a direction of a
	/// hat also as one. Any other input stands for itself.
	/// </summary>
	public static DeviceInput Lead(DeviceDto? device, DeviceInput input) =>
		input.Hat is not null && GroupOf(device, input)?.Part.Button is { } button ? DeviceInput.OfButton(button) : input;

	/// <summary>The input of the part whose name is shown, so that a new name replaces the one that the user sees. Without any name it is the button's.</summary>
	public static DeviceInput Named(DeviceDto? device, DeviceInput input)
	{
		if (GroupOf(device, input) is not { } grouped)
		{
			return input;
		}

		foreach (var each in grouped.Part.Inputs)
		{
			if (Own(device, each) is not null)
			{
				return each;
			}
		}

		return grouped.Part.Inputs[0];
	}

	/// <summary>The group that an input is in. Null if it is in none.</summary>
	public static GroupedInput? GroupOf(DeviceDto? device, DeviceInput input)
	{
		foreach (var (id, group) in device?.Groups ?? ImmutableSortedDictionary<string, DeviceGroupDto>.Empty)
		{
			foreach (var (key, part) in group.Parts ?? ImmutableSortedDictionary<string, GroupPartDto>.Empty)
			{
				if (part.Has(input) && GroupParts.Find(group.Kind, key) is { } kind)
				{
					return new() { Id = id, Group = group, Kind = kind, Part = part };
				}
			}
		}

		return null;
	}

	/// <summary>Where a direction of a hat points, whether the device reports it as one or as a button. Null for everything else.</summary>
	public static HatDirection? PointsTo(DeviceDto? device, DeviceInput input) =>
		GroupOf(device, input) is { Group.Kind: DeviceGroupKind.Hat } grouped && HatDto.TryParseDirection(grouped.Kind.Key, out var direction) ? direction : input.Direction;

	/// <summary>"Hat 2 right".</summary>
	public static string PartName(DeviceDto device, GroupedInput grouped) => $"{OfGroup(device, grouped.Id)} {grouped.Kind.Word}";

	/// <summary>What a group is called. A hat that the device reports has the name of that hat.</summary>
	public static string OfGroup(DeviceDto device, string id)
	{
		if (device.Groups?.GetValueOrDefault(id) is not { } group)
		{
			return string.Empty;
		}

		var reported = ReportedHat(group);
		return Filled(reported is { } hat ? device.Hats?.GetValueOrDefault(Key(hat))?.Name : null)
		       ?? Filled(group.Name)
		       ?? (reported is { } number ? $"Hat {Key(number)}" : NewName(device, group.Kind, IsMainStick(group)));
	}

	/// <summary>The stick that the user holds, not a small one on it: it has the device's X or Y axis.</summary>
	public static bool IsMainStick(DeviceGroupDto group) => group.Kind == DeviceGroupKind.Thumbstick && group.Parts?.Values.Any(static part => part.Axis is Axis.X or Axis.Y) == true;

	/// <summary>The number of the hat that a hat group stands for. Null for one that is made of buttons only, and for other groups.</summary>
	public static int? ReportedHat(DeviceGroupDto group)
	{
		if (group is not { Kind: DeviceGroupKind.Hat, Parts: { } parts })
		{
			return null;
		}

		int? lowest = null;
		foreach (var part in parts.Values)
		{
			if (part.Hat is { } hat && (lowest is null || hat < lowest))
			{
				lowest = hat;
			}
		}

		return lowest;
	}

	/// <summary>A name for a new group that no other group of the device has. A hat gets the next number after those that the device reports.</summary>
	/// <param name="isMainStick">See <see cref="IsMainStick"/>.</param>
	public static string NewName(DeviceDto device, DeviceGroupKind kind, bool isMainStick = false)
	{
		var taken = (device.Groups ?? ImmutableSortedDictionary<string, DeviceGroupDto>.Empty).Values
			.Select(static group => Filled(group.Name)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
		if (kind == DeviceGroupKind.Hat)
		{
			return First("Hat", ReportedHats(device) + 1, isAlwaysNumbered: true);
		}

		return First(kind switch
		{
			DeviceGroupKind.Stages => "Trigger",
			DeviceGroupKind.Thumbstick when isMainStick => "Stick",
			_ => kind.ToString(),
		}, 1, isAlwaysNumbered: false);

		string First(string word, int number, bool isAlwaysNumbered)
		{
			for (;; number++)
			{
				var name = number == 1 && !isAlwaysNumbered ? word : $"{word} {Key(number)}";
				if (!taken.Contains(name))
				{
					return name;
				}
			}
		}
	}

	/// <summary>The highest number of a hat that the device reports, as far as the profile knows it.</summary>
	private static int ReportedHats(DeviceDto device)
	{
		var count = 0;
		foreach (var identity in device.Identities?.Values ?? [])
		{
			count = Math.Max(count, identity.HatCount ?? 0);
		}

		foreach (var hat in device.Hats?.Keys ?? [])
		{
			count = int.TryParse(hat, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? Math.Max(count, number) : count;
		}

		foreach (var group in device.Groups?.Values ?? [])
		{
			count = Math.Max(count, ReportedHat(group) ?? 0);
		}

		return count;
	}

	/// <summary>The user's name for the input, or for the other one of the same part. That of the button comes first.</summary>
	private static string? Given(DeviceDto? device, DeviceInput input)
	{
		if (GroupOf(device, input) is { } grouped)
		{
			foreach (var each in grouped.Part.Inputs)
			{
				if (Own(device, each) is { } name)
				{
					return name;
				}
			}
		}

		return Own(device, input);
	}

	private static bool IsShownAsPart(DeviceDto? device, DeviceInput input) =>
		GroupOf(device, input) is { Group.ShowAs: not GroupShownAs.Input };

	/// <summary>A direction without a name of its own is called by the hat's name and where it points.</summary>
	private static string? OfWholeHat(DeviceDto? device, DeviceInput input) =>
		input is { Hat: { } hat, Direction: { } direction } && Filled(device?.Hats?.GetValueOrDefault(Key(hat))?.Name) is { } name
			? $"{name} {OfDirection(direction)}"
			: null;

	private static string? Filled(string? name) => string.IsNullOrWhiteSpace(name) ? null : name;
	private static string Key(int number) => number.ToString(CultureInfo.InvariantCulture);
}
