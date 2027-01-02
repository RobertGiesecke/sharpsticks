namespace SharpSticks.Profiles;

/// <summary>
/// One direction of a hat of an output device. Up and right together are up-right, and two that are opposite are nothing.
/// A profile with one has <see cref="ProfileDocument.GapsFormatVersion"/>, as one that says how many hats an output has.
/// </summary>
public sealed record OutputHatTargetDto : ButtonTargetDto
{
	internal const string Kind = "outputHat";

	/// <summary>The most that a virtual stick can have.</summary>
	public const int MaxHats = 4;

	public required string Output { get; init; }

	/// <summary>Starts at 1.</summary>
	public required int Hat { get; init; }

	public required HatDirection Direction { get; init; }
}

public sealed record PressHatDto : MacroActionDto
{
	internal const string Kind = "pressHat";

	public required string Output { get; init; }

	/// <inheritdoc cref="OutputHatTargetDto.Hat"/>
	public required int Hat { get; init; }

	public required HatDirection Direction { get; init; }
}

public sealed record ReleaseHatDto : MacroActionDto
{
	internal const string Kind = "releaseHat";

	public required string Output { get; init; }

	/// <inheritdoc cref="OutputHatTargetDto.Hat"/>
	public required int Hat { get; init; }

	public required HatDirection Direction { get; init; }
}

/// <summary>A direction of a hat of an output, in <see cref="ProfileDocument.ReadBack"/>.</summary>
public sealed record ReadBackOutputHatDto : ReadBackDto
{
	public required string Output { get; init; }

	/// <inheritdoc cref="OutputHatTargetDto.Hat"/>
	public required int Hat { get; init; }

	public required HatDirection Direction { get; init; }
}
