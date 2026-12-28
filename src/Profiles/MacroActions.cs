using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(PressDto), "press")]
[JsonDerivedType(typeof(ReleaseDto), "release")]
[JsonDerivedType(typeof(WaitDto), "wait")]
[JsonDerivedType(typeof(PressKeyDto), "pressKey")]
[JsonDerivedType(typeof(ReleaseKeyDto), "releaseKey")]
[JsonDerivedType(typeof(PressMouseButtonDto), "pressMouseButton")]
[JsonDerivedType(typeof(ReleaseMouseButtonDto), "releaseMouseButton")]
[JsonDerivedType(typeof(MoveMouseDto), "moveMouse")]
[JsonDerivedType(typeof(MoveMouseToDto), "moveMouseTo")]
[JsonDerivedType(typeof(ScrollDto), "scroll")]
[JsonDerivedType(typeof(ActivateLayerDto), "activateLayer")]
[JsonDerivedType(typeof(DeactivateLayerDto), "deactivateLayer")]
[JsonDerivedType(typeof(CycleLayersActionDto), "cycleLayers")]
[JsonDerivedType(typeof(CustomActionDto), "custom")]
[JsonDerivedType(typeof(UnsupportedActionDto), UnsupportedKind.Discriminator)]
public abstract record MacroActionDto;

/// <summary>
/// A step written in C# outside the library. Kept when saving, but only a program that contains the
/// type can run it.
/// </summary>
public sealed record CustomActionDto : MacroActionDto, ICustomDto
{
	public required string Type { get; init; }

	/// <inheritdoc cref="CustomModifierDto.Package"/>
	public string? Package { get; init; }
	public required JsonObject Values { get; init; }
}

public sealed record PressDto : MacroActionDto
{
	public required string Output { get; init; }
	public required int Button { get; init; }
}

public sealed record ReleaseDto : MacroActionDto
{
	public required string Output { get; init; }
	public required int Button { get; init; }
}

public sealed record WaitDto : MacroActionDto
{
	public required double DurationMs { get; init; }
}

public sealed record PressKeyDto : MacroActionDto
{
	public required Key Key { get; init; }
}

public sealed record ReleaseKeyDto : MacroActionDto
{
	public required Key Key { get; init; }
}

public sealed record PressMouseButtonDto : MacroActionDto
{
	public required OutputMouseButton Button { get; init; }
}

public sealed record ReleaseMouseButtonDto : MacroActionDto
{
	public required OutputMouseButton Button { get; init; }
}

public sealed record MoveMouseDto : MacroActionDto
{
	public required int Dx { get; init; }
	public required int Dy { get; init; }
}

/// <summary>Position from 0 to 1 over the screen.</summary>
public sealed record MoveMouseToDto : MacroActionDto
{
	public required double X { get; init; }
	public required double Y { get; init; }
}

public sealed record ScrollDto : MacroActionDto
{
	public required ScrollDirection Direction { get; init; }
	public int? Amount { get; init; }
	public MouseScrollUnit? Unit { get; init; }
}

public sealed record ActivateLayerDto : MacroActionDto
{
	public required string Layer { get; init; }
}

public sealed record DeactivateLayerDto : MacroActionDto
{
	public required string Layer { get; init; }
}

public sealed record CycleLayersActionDto : MacroActionDto
{
	public required ImmutableArray<string> Layers { get; init; }
}

/// <summary>A macro action that could not be written when a script was exported. Shown, but never run.</summary>
public sealed record UnsupportedActionDto : MacroActionDto, IUnsupportedDto
{
	public required string Description { get; init; }
	public string? Reason { get; init; }
}
