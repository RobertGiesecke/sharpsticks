using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(DeviceAxisSourceDto), "axis")]
[JsonDerivedType(typeof(MouseAxisSourceDto), "mouseAxis")]
[JsonDerivedType(typeof(ComputedAxisSourceDto), ComputedSourceDto.Kind)]
[JsonDerivedType(typeof(UnsupportedAxisSourceDto), UnsupportedKind.Discriminator)]
public abstract record AxisSourceDto;

public sealed record DeviceAxisSourceDto : AxisSourceDto
{
	/// <summary>Alias of the device.</summary>
	public required string Device { get; init; }

	public required Axis Axis { get; init; }

	/// <summary>
	/// Only matters if the axis rests at an end of its travel. Not set: a route without settings of its
	/// own reads the axis as <see cref="AxisBase.Axis"/>, and one with settings has to say. See
	/// <see cref="AxisReading"/>.
	/// </summary>
	public AxisBase? Base { get; init; }

	/// <summary>Not together with <see cref="AxisBase.Axis"/>, because the axis gives the range then.</summary>
	public AxisMode? Mode { get; init; }

	public bool? Invert { get; init; }
	public double? Deadzone { get; init; }
}

/// <summary>What a route's own settings start from.</summary>
public enum AxisBase
{
	/// <summary>What the axis reads as: 0 to 1 from the end where it rests, or -1 to 1 if it rests elsewhere.</summary>
	Axis,

	/// <summary>The travel as the device reports it. Where the axis rests is ignored.</summary>
	Raw,
}

[SettingsOf(typeof(MouseAxisBinding))]
public sealed record MouseAxisSourceDto : AxisSourceDto
{
	public required MouseAxis Axis { get; init; }
	public MouseAxisMode? Mode { get; init; }
	public double? CountsPerUnit { get; init; }
	public bool? Invert { get; init; }
	public ButtonSourceDto? Recenter { get; init; }
}

/// <summary>Uses an entry of <see cref="ProfileDocument.Computed"/> that gives an axis.</summary>
public sealed record ComputedAxisSourceDto : AxisSourceDto
{
	/// <summary>The id of the entry.</summary>
	public required string Source { get; init; }

	public bool? Invert { get; init; }
	public double? Deadzone { get; init; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(DeviceButtonSourceDto), "button")]
[JsonDerivedType(typeof(HatSourceDto), "hat")]
[JsonDerivedType(typeof(KeySourceDto), "key")]
[JsonDerivedType(typeof(MouseButtonSourceDto), "mouseButton")]
[JsonDerivedType(typeof(ProcessSourceDto), "process")]
[JsonDerivedType(typeof(ComputedButtonSourceDto), ComputedSourceDto.Kind)]
[JsonDerivedType(typeof(UnsupportedButtonSourceDto), UnsupportedKind.Discriminator)]
public abstract record ButtonSourceDto;

public sealed record DeviceButtonSourceDto : ButtonSourceDto
{
	/// <summary>Alias of the device.</summary>
	public required string Device { get; init; }

	/// <summary>Starts at 1.</summary>
	public required int Button { get; init; }
}

/// <summary>
/// One direction of a hat switch as a button. Up, right, down and left are also pressed on the two diagonals beside
/// them; a diagonal is pressed only there.
/// </summary>
public sealed record HatSourceDto : ButtonSourceDto
{
	/// <summary>Alias of the device.</summary>
	public required string Device { get; init; }

	/// <summary>Starts at 1.</summary>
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

/// <summary>Uses an entry of <see cref="ProfileDocument.Computed"/> that gives a button.</summary>
public sealed record ComputedButtonSourceDto : ButtonSourceDto
{
	/// <inheritdoc cref="ComputedAxisSourceDto.Source"/>
	public required string Source { get; init; }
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
[JsonDerivedType(typeof(CustomButtonTargetDto), CustomButtonTargetDto.Kind)]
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

/// <summary>
/// An output written in C# outside the library, such as a light of a device. Kept when saving, but only a program that
/// contains the type can run it. A profile with one has the version <see cref="ProfileDocument.OutputFormatVersion"/>.
/// </summary>
public sealed record CustomButtonTargetDto : ButtonTargetDto, ICustomDto
{
	internal const string Kind = "custom";

	public required string Type { get; init; }

	/// <inheritdoc cref="CustomModifierDto.Package"/>
	public string? Package { get; init; }
	public required JsonObject Values { get; init; }

	// Two of them with the same settings are one output. JSON objects would only be equal to themselves.
	public bool Equals(CustomButtonTargetDto? other) => ReferenceEquals(this, other)
		|| other is not null && Type == other.Type && ProfileIds.Comparer.Equals(Package ?? string.Empty, other.Package ?? string.Empty) && JsonNode.DeepEquals(Values, other.Values);

	public override int GetHashCode() => HashCode.Combine(Type, Values.Count);
}

/// <summary>Something in <see cref="ProfileDocument.ReadBack"/>. The buttons look like targets.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(ReadBackKeyDto), "key")]
[JsonDerivedType(typeof(ReadBackMouseButtonDto), "mouseButton")]
[JsonDerivedType(typeof(ReadBackMouseAxisDto), "mouseAxis")]
[JsonDerivedType(typeof(ReadBackOutputButtonDto), "outputButton")]
[JsonDerivedType(typeof(ReadBackOutputAxisDto), "outputAxis")]
[JsonDerivedType(typeof(ReadBackOutsideDto), "outside")]
public abstract record ReadBackDto;

public sealed record ReadBackKeyDto : ReadBackDto
{
	public required Key Key { get; init; }
}

public sealed record ReadBackMouseButtonDto : ReadBackDto
{
	public required OutputMouseButton Button { get; init; }
}

public sealed record ReadBackMouseAxisDto : ReadBackDto
{
	public required MouseAxis Axis { get; init; }
}

public sealed record ReadBackOutputButtonDto : ReadBackDto
{
	public required string Output { get; init; }

	/// <summary>Starts at 1.</summary>
	public required int Button { get; init; }
}

public sealed record ReadBackOutputAxisDto : ReadBackDto
{
	public required string Output { get; init; }
	public required Axis Axis { get; init; }
}

/// <summary>A state of an extension that an output with values shows while it reads it. See <see cref="INamesOutsideState{T}"/>.</summary>
public sealed record ReadBackOutsideDto : ReadBackDto
{
	/// <summary>What the extension calls it.</summary>
	public required string State { get; init; }

	// The same as the check for circles: what a user would take for the same.
	public bool Equals(ReadBackOutsideDto? other) => other is not null && string.Equals(State.Trim(), other.State.Trim(), StringComparison.OrdinalIgnoreCase);

	public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(State.Trim());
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
