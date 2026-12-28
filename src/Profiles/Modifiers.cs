using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(CurveReferenceDto), "ref")]
[JsonDerivedType(typeof(CurveDto), "curve")]
[JsonDerivedType(typeof(BlendedCurveDto), "blended")]
[JsonDerivedType(typeof(WhenPressedDto), "whenPressed")]
[JsonDerivedType(typeof(AxisValueDto), "axisValue")]
[JsonDerivedType(typeof(CustomModifierDto), "custom")]
[JsonDerivedType(typeof(UnsupportedModifierDto), UnsupportedKind.Discriminator)]
public abstract record ModifierDto
{
	/// <summary>Shown in lists; used for entries of <see cref="ProfileDocument.Curves"/>.</summary>
	public string? Name { get; init; }

	/// <summary>The name was made up by the script export and not chosen by the user.</summary>
	public bool? AutoName { get; init; }
}

/// <summary>Uses an entry of <see cref="ProfileDocument.Curves"/>.</summary>
public sealed record CurveReferenceDto : ModifierDto
{
	public required string Curve { get; init; }
}

/// <inheritdoc cref="AxisCurve"/>
public sealed record CurveDto : ModifierDto
{
	public double? Max { get; init; }
	public double? Exponent { get; init; }
	public double? LinearShare { get; init; }
	public double? Saturation { get; init; }
}

/// <inheritdoc cref="BlendedAxisCurve"/>
public sealed record BlendedCurveDto : ModifierDto
{
	public required ModifierDto Normal { get; init; }
	public required ModifierDto Precision { get; init; }

	/// <summary>What moves the blend from normal to precision, usually one lever.</summary>
	public required ImmutableArray<ModifierDto> Factors { get; init; }

	public ModifierDto? FactorCurve { get; init; }
	public double? FactorLow { get; init; }
	public double? FactorHigh { get; init; }
	public bool? Stateful { get; init; }
	public double? RestThreshold { get; init; }
	public double? OffsetDecayMs { get; init; }
	public double? OffsetFadeStart { get; init; }
	public double? OffsetFadeEnd { get; init; }
	public double? LeverSmoothingMs { get; init; }
}

/// <inheritdoc cref="WhenButtonPressedAxisModifier"/>
public sealed record WhenPressedDto : ModifierDto
{
	public required ImmutableArray<ButtonSourceDto> Buttons { get; init; }
	public ModifierDto? Pressed { get; init; }
	public ModifierDto? NotPressed { get; init; }
	public WhenButtonPressedStateful? Stateful { get; init; }
}

/// <summary>Ignores its input and reads another axis instead.</summary>
public sealed record AxisValueDto : ModifierDto
{
	public required AxisSourceDto Source { get; init; }
	public ModifierDto? Modifier { get; init; }
}

/// <summary>
/// A modifier written in C# outside the library. Kept when saving, but only a program that contains
/// the type can run it.
/// </summary>
public sealed record CustomModifierDto : ModifierDto, ICustomDto
{
	public required string Type { get; init; }

	/// <summary>
	/// The id of an entry in <see cref="ProfileDocument.Packages"/>. Not set: the type comes from the
	/// custom projects.
	/// </summary>
	public string? Package { get; init; }
	public required JsonObject Values { get; init; }
}

/// <summary>A modifier that could not be written when a script was exported. Shown, but never run.</summary>
public sealed record UnsupportedModifierDto : ModifierDto, IUnsupportedDto
{
	public required string Description { get; init; }
	public string? Reason { get; init; }
}
