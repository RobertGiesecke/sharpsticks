using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(PressDto), "press")]
[JsonDerivedType(typeof(ReleaseDto), "release")]
[JsonDerivedType(typeof(WaitDto), "wait")]
[JsonDerivedType(typeof(WaitHeldDto), WaitHeldDto.Kind)]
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
[JsonDerivedType(typeof(PreviousLayerActionDto), PreviousLayerActionDto.Kind)]
[JsonDerivedType(typeof(PressHatDto), PressHatDto.Kind)]
[JsonDerivedType(typeof(ReleaseHatDto), ReleaseHatDto.Kind)]
[JsonDerivedType(typeof(MoveAxisDto), MoveAxisDto.Kind)]
[JsonDerivedType(typeof(WaitForPressDto), WaitForPressDto.Kind)]
[JsonDerivedType(typeof(WaitForReleaseDto), WaitForReleaseDto.Kind)]
[JsonDerivedType(typeof(PlaySoundDto), PlaySoundDto.Kind)]
[JsonDerivedType(typeof(SayDto), SayDto.Kind)]
[JsonDerivedType(typeof(StartProgramDto), StartProgramDto.Kind)]
[JsonDerivedType(typeof(StartProfileDto), StartProfileDto.Kind)]
[JsonDerivedType(typeof(StopProfileDto), StopProfileDto.Kind)]
[JsonDerivedType(typeof(CustomActionDto), "custom")]
[JsonDerivedType(typeof(PressCustomDto), PressCustomDto.Kind)]
[JsonDerivedType(typeof(ReleaseCustomDto), ReleaseCustomDto.Kind)]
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

/// <summary>Presses an output that was written in C# outside the library, see <see cref="CustomButtonTargetDto"/>.</summary>
public sealed record PressCustomDto : MacroActionDto, ICustomDto
{
	internal const string Kind = "pressCustom";

	public required string Type { get; init; }

	/// <inheritdoc cref="CustomModifierDto.Package"/>
	public string? Package { get; init; }
	public required JsonObject Values { get; init; }

	[JsonIgnore]
	public CustomButtonTargetDto Target => new() { Type = Type, Package = Package, Values = Values };

	public bool Equals(PressCustomDto? other) => other is not null && Target.Equals(other.Target);
	public override int GetHashCode() => Target.GetHashCode();
}

/// <summary>Releases what <see cref="PressCustomDto"/> has pressed. Its settings have to be the same.</summary>
public sealed record ReleaseCustomDto : MacroActionDto, ICustomDto
{
	internal const string Kind = "releaseCustom";

	public required string Type { get; init; }

	/// <inheritdoc cref="CustomModifierDto.Package"/>
	public string? Package { get; init; }
	public required JsonObject Values { get; init; }

	[JsonIgnore]
	public CustomButtonTargetDto Target => new() { Type = Type, Package = Package, Values = Values };

	public bool Equals(ReleaseCustomDto? other) => other is not null && Target.Equals(other.Target);
	public override int GetHashCode() => Target.GetHashCode();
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

/// <summary>A macro action that could not be written when a script was exported, or that an importer couldn't take over. Shown, but never run.</summary>
public sealed record UnsupportedActionDto : MacroActionDto, IUnsupportedDto
{
	public required string Description { get; init; }
	public string? Reason { get; init; }

	/// <inheritdoc cref="IUnsupportedDto.Why"/>
	public string? Why { get; init; }
}
