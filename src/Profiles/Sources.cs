namespace SharpSticks.Profiles;

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(DeviceAxisSourceDto), "axis")]
[JsonDerivedType(typeof(MouseAxisSourceDto), "mouseAxis")]
[JsonDerivedType(typeof(UnsupportedAxisSourceDto), UnsupportedKind.Discriminator)]
public abstract record AxisSourceDto;

public sealed record DeviceAxisSourceDto : AxisSourceDto
{
	/// <summary>Alias of the device.</summary>
	public required string Device { get; init; }

	public required Axis Axis { get; init; }
	public AxisMode? Mode { get; init; }
	public bool? Invert { get; init; }
	public double? Deadzone { get; init; }
}

public sealed record MouseAxisSourceDto : AxisSourceDto
{
	public required MouseAxis Axis { get; init; }
	public MouseAxisMode? Mode { get; init; }
	public double? CountsPerUnit { get; init; }
	public bool? Invert { get; init; }
	public ButtonSourceDto? Recenter { get; init; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(DeviceButtonSourceDto), "button")]
[JsonDerivedType(typeof(HatSourceDto), "hat")]
[JsonDerivedType(typeof(KeySourceDto), "key")]
[JsonDerivedType(typeof(MouseButtonSourceDto), "mouseButton")]
[JsonDerivedType(typeof(ProcessSourceDto), "process")]
[JsonDerivedType(typeof(UnsupportedButtonSourceDto), UnsupportedKind.Discriminator)]
public abstract record ButtonSourceDto;

public sealed record DeviceButtonSourceDto : ButtonSourceDto
{
	/// <summary>Alias of the device.</summary>
	public required string Device { get; init; }

	/// <summary>Starts at 1.</summary>
	public required int Button { get; init; }
}

public enum HatDirection
{
	Up,
	UpRight,
	Right,
	DownRight,
	Down,
	DownLeft,
	Left,
	UpLeft,
}

/// <summary>One direction of a hat switch. Not supported by the runtime yet.</summary>
public sealed record HatSourceDto : ButtonSourceDto
{
	public required string Device { get; init; }
	public required int Hat { get; init; }
	public required HatDirection Direction { get; init; }
}

public sealed record KeySourceDto : ButtonSourceDto
{
	public required Key Key { get; init; }
}

public sealed record MouseButtonSourceDto : ButtonSourceDto
{
	public required MouseButton Button { get; init; }
}

public sealed record ProcessSourceDto : ButtonSourceDto
{
	/// <summary>File name without a path; <c>.exe</c> is optional.</summary>
	public required string Program { get; init; }

	public required ProcessConditionKind Condition { get; init; }
}

public sealed record AxisTargetDto
{
	public required string Output { get; init; }
	public required Axis Axis { get; init; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(OutputButtonTargetDto), "outputButton")]
[JsonDerivedType(typeof(KeyTargetDto), "key")]
[JsonDerivedType(typeof(MouseButtonTargetDto), "mouseButton")]
[JsonDerivedType(typeof(ScrollTargetDto), "scroll")]
[JsonDerivedType(typeof(UnsupportedButtonTargetDto), UnsupportedKind.Discriminator)]
public abstract record ButtonTargetDto;

public sealed record OutputButtonTargetDto : ButtonTargetDto
{
	public required string Output { get; init; }

	/// <summary>Starts at 1.</summary>
	public required int Button { get; init; }
}

public sealed record KeyTargetDto : ButtonTargetDto
{
	public required Key Key { get; init; }
}

public sealed record MouseButtonTargetDto : ButtonTargetDto
{
	public required OutputMouseButton Button { get; init; }
}

public sealed record ScrollTargetDto : ButtonTargetDto
{
	public required ScrollDirection Direction { get; init; }
	public int? Amount { get; init; }
	public MouseScrollUnit? Unit { get; init; }
}

/// <summary>An axis source that could not be written when a script was exported. Shown, but never run.</summary>
public sealed record UnsupportedAxisSourceDto : AxisSourceDto, IUnsupportedDto
{
	public required string Description { get; init; }
	public string? Reason { get; init; }
}

/// <summary>A button source that could not be written when a script was exported. Shown, but never run.</summary>
public sealed record UnsupportedButtonSourceDto : ButtonSourceDto, IUnsupportedDto
{
	public required string Description { get; init; }
	public string? Reason { get; init; }
}

/// <summary>A button target that could not be written when a script was exported. Shown, but never run.</summary>
public sealed record UnsupportedButtonTargetDto : ButtonTargetDto, IUnsupportedDto
{
	public required string Description { get; init; }
	public string? Reason { get; init; }
}
