using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>What a <see cref="DeviceGroupDto"/> is in the user's hand.</summary>
public enum DeviceGroupKind
{
	Hat,

	/// <summary>A button that reports another one when it is pressed further.</summary>
	Stages,

	Wheel,

	/// <summary>A small stick or the main one. The editor calls both a stick.</summary>
	Thumbstick,

	Switch,
}

/// <summary>What the inputs of a group are called while they have no name of their own.</summary>
public enum GroupShownAs
{
	/// <summary>"Hat 2 right".</summary>
	Part,

	/// <summary>The device's word, "Button 12".</summary>
	Input,
}

/// <summary>
/// One physical control that the device reports as several inputs. Only names and drawing read it: a route is bound
/// to the input and the runtime knows no groups, so nothing here changes what a profile does.
/// </summary>
public sealed record DeviceGroupDto
{
	public required DeviceGroupKind Kind { get; init; }

	/// <summary>Not for a hat that the device reports as one: its name is <see cref="HatDto.Name"/>, so that there is only one.</summary>
	public string? Name { get; init; }

	/// <summary>Not set: <see cref="GroupShownAs.Part"/>.</summary>
	public GroupShownAs? ShowAs { get; init; }

	/// <summary>
	/// By a key of <see cref="GroupParts.Of"/>. Any of them can be missing. One that an app doesn't know, such as the "twist" of
	/// a stick in one from before there was that part, stays in the file, but is an error: such an app doesn't start the profile.
	/// </summary>
	public ImmutableSortedDictionary<string, GroupPartDto>? Parts { get; init; }
}

/// <summary>
/// The inputs that are one part of a group: an axis, a button, or a direction of a hat. A button and a direction can
/// stand together, because some sticks report both at once.
/// </summary>
public sealed record GroupPartDto
{
	public Axis? Axis { get; init; }
	public int? Button { get; init; }

	/// <summary>The number of the hat, with <see cref="Direction"/>.</summary>
	public int? Hat { get; init; }

	public HatDirection? Direction { get; init; }

	/// <summary>The button comes before the hat: a new route is bound to the first one.</summary>
	[JsonIgnore]
	public ImmutableArray<DeviceInput> Inputs
	{
		get
		{
			var inputs = ImmutableArray.CreateBuilder<DeviceInput>(2);
			if (Axis is { } axis)
			{
				inputs.Add(DeviceInput.Of(axis));
			}

			if (Button is { } button)
			{
				inputs.Add(DeviceInput.OfButton(button));
			}

			if (Hat is { } hat && Direction is { } direction)
			{
				inputs.Add(DeviceInput.OfHat(hat, direction));
			}

			return inputs.ToImmutable();
		}
	}

	internal bool Has(DeviceInput input) => input switch
	{
		{ Axis: { } axis } => Axis == axis,
		{ Button: { } button } => Button == button,
		{ Hat: { } hat } => Hat == hat && Direction == input.Direction,
		_ => false,
	};
}

/// <summary>One input as the device reports it: an axis, a button, or a direction of a hat.</summary>
public readonly record struct DeviceInput
{
	public Axis? Axis { get; private init; }
	public int? Button { get; private init; }
	public int? Hat { get; private init; }
	public HatDirection? Direction { get; private init; }

	public static DeviceInput Of(Axis axis) => new() { Axis = axis };
	public static DeviceInput OfButton(int button) => new() { Button = button };
	public static DeviceInput OfHat(int hat, HatDirection direction) => new() { Hat = hat, Direction = direction };

	/// <summary>What a route has as its source for this input.</summary>
	/// <param name="device">The device in the profile.</param>
	public object On(string device) => this switch
	{
		{ Axis: { } axis } => new DeviceAxisSourceDto { Device = device, Axis = axis },
		{ Hat: { } hat, Direction: { } direction } => new HatSourceDto { Device = device, Hat = hat, Direction = direction },
		_ => new DeviceButtonSourceDto { Device = device, Button = Button ?? 0 },
	};

	/// <returns>Null for a source that is no input of a device.</returns>
	public static DeviceInput? Of(object? source) => source switch
	{
		DeviceAxisSourceDto axis => Of(axis.Axis),
		DeviceButtonSourceDto button => OfButton(button.Button),
		HatSourceDto hat => OfHat(hat.Hat, hat.Direction),
		_ => null,
	};
}

/// <summary>A part that a kind of group can have.</summary>
public sealed record GroupPart
{
	/// <summary>In <see cref="DeviceGroupDto.Parts"/>.</summary>
	public required string Key { get; init; }

	/// <summary>Follows the name of the group: "press harder".</summary>
	public required string Word { get; init; }

	public bool IsAxis { get; init; }

	/// <summary>What the user is asked to do for it. Null: what all buttons are asked for.</summary>
	public string? Asks { get; init; }

	/// <summary>Few controls have it, so it is only offered for adding.</summary>
	public bool IsExtra { get; init; }
}

/// <summary>Which parts the kinds of groups have, in the order in which they are listed.</summary>
public static class GroupParts
{
	private static readonly ImmutableArray<GroupPart> Hat =
	[
		New("up"), New("right"), New("down"), New("left"), New("press"),
		New("upRight", "up right", isExtra: true), New("downRight", "down right", isExtra: true),
		New("downLeft", "down left", isExtra: true), New("upLeft", "up left", isExtra: true),
	];

	private static readonly ImmutableArray<GroupPart> Stages = [Stage(1), Stage(2)];
	private static readonly ImmutableArray<GroupPart> Wheel = [New("up"), New("down"), New("press"), New("pressHarder", "press harder")];

	private static readonly ImmutableArray<GroupPart> Thumbstick =
	[
		New("x", "X") with { IsAxis = true, Asks = "Move it left and right" },
		New("y", "Y") with { IsAxis = true, Asks = "Move it forward and back" },
		New("twist") with { IsAxis = true, Asks = "Twist it" },
		New("press") with { Asks = "Press it" },
	];

	private static readonly ImmutableArray<GroupPart> Switch = [New("up"), New("down"), New("press", isExtra: true)];

	/// <summary>More stages than these two follow by their number, see <see cref="Stage"/>.</summary>
	public static ImmutableArray<GroupPart> Of(DeviceGroupKind kind) => kind switch
	{
		DeviceGroupKind.Hat => Hat,
		DeviceGroupKind.Stages => Stages,
		DeviceGroupKind.Wheel => Wheel,
		DeviceGroupKind.Thumbstick => Thumbstick,
		DeviceGroupKind.Switch => Switch,
		_ => [],
	};

	/// <returns>Null if the kind has no such part.</returns>
	public static GroupPart? Find(DeviceGroupKind kind, string key)
	{
		foreach (var part in Of(kind))
		{
			if (part.Key == key)
			{
				return part;
			}
		}

		return kind == DeviceGroupKind.Stages && StageNumber(key) is { } number ? Stage(number) : null;
	}

	/// <summary>A stage of a button, from 1.</summary>
	public static GroupPart Stage(int number) =>
		New(number.ToString(CultureInfo.InvariantCulture), $"stage {number.ToString(CultureInfo.InvariantCulture)}", isExtra: number > 2);

	/// <summary>The parts that a group has, in the order of its kind. One that the kind doesn't know is left out.</summary>
	public static IEnumerable<(GroupPart Kind, GroupPartDto Part)> InOrder(DeviceGroupDto group)
	{
		var parts = group.Parts ?? ImmutableSortedDictionary<string, GroupPartDto>.Empty;
		var kinds = group.Kind == DeviceGroupKind.Stages
			? parts.Keys.Select(StageNumber).OfType<int>().Order().Select(Stage)
			: Of(group.Kind).Where(part => parts.ContainsKey(part.Key));
		return kinds.Select(kind => (kind, parts[kind.Key]));
	}

	/// <summary>The kind as the user reads it: "Button with stages".</summary>
	public static string KindName(DeviceGroupKind kind) => kind switch
	{
		DeviceGroupKind.Hat => "Hat switch",
		DeviceGroupKind.Stages => "Button with stages",
		DeviceGroupKind.Wheel => "Scroll wheel",
		DeviceGroupKind.Thumbstick => "Stick",
		DeviceGroupKind.Switch => "Two-way switch",
		_ => kind.ToString(),
	};

	// Only as it is written, or "1" and "01" would be two parts with one name.
	private static int? StageNumber(string key) =>
		int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
		                                                                                   && number.ToString(CultureInfo.InvariantCulture) == key
			? number
			: null;

	private static GroupPart New(string key, string? word = null, bool isExtra = false) => new() { Key = key, Word = word ?? key, IsExtra = isExtra };
}
