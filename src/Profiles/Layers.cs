namespace SharpSticks.Profiles;

/// <summary>A mode. <c>main</c> is always there and has no base.</summary>
public sealed record LayerDto
{
	public const string MainId = "main";

	public required string Id { get; init; }
	public string? Name { get; init; }

	/// <summary>The layer this one inherits from; the main layer if not set.</summary>
	public string? Base { get; init; }

	/// <summary>
	/// It uses none of the routes of what it is based on, and the modes based on it don't either. Everything else of its base stays: it is
	/// active with this one.
	/// </summary>
	public bool? TakesOverNothing { get; init; }

	public bool? HideSameSource { get; init; }
	public bool? HideSameTarget { get; init; }

	/// <summary>Inherited routes or inputs that are off in this layer and the ones based on it.</summary>
	public ImmutableArray<BlockDto>? Blocks { get; init; }

	/// <summary>
	/// Runs when the layer, or one based on it, becomes active. Everything is based on
	/// <see cref="MainId"/>, so there it runs once, when the profile starts.
	/// </summary>
	public ImmutableArray<MacroActionDto>? OnActivated { get; init; }
	public ImmutableArray<MacroActionDto>? OnDeactivated { get; init; }

	/// <summary>Shared settings that are other ones in this mode and in those based on it, one for each type. The main mode has none, it uses <see cref="ProfileDocument.Defaults"/>.</summary>
	public ImmutableArray<DefaultSettingsDto>? Defaults { get; init; }
}

public enum BlockedAxisBehavior
{
	Keep,
	Center,
	Min,
	Max,
	Value,
}

/// <summary>
/// Blocks one inherited route, or everything inherited that one input does. It has exactly one of
/// <see cref="Route"/>, <see cref="Axis"/> and <see cref="Button"/>.
/// </summary>
public sealed record BlockDto
{
	/// <summary>The id of a route or of a single zone.</summary>
	public string? Route { get; init; }

	public AxisSourceDto? Axis { get; init; }
	public ButtonSourceDto? Button { get; init; }

	/// <summary>
	/// What the output axis does while the block is in force and no other route writes to it. Not set: it
	/// goes to the center.
	/// </summary>
	public BlockedAxisBehavior? Output { get; init; }

	/// <summary>From -1 to 1, for <see cref="BlockedAxisBehavior.Value"/>.</summary>
	public double? Value { get; init; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(HoldLayerDto), "hold")]
[JsonDerivedType(typeof(CycleLayersDto), "cycle")]
[JsonDerivedType(typeof(PreviousLayerDto), PreviousLayerDto.Kind)]
public abstract record LayerControlDto
{
	public required string Id { get; init; }
	public required ButtonSourceDto Source { get; init; }
}

public sealed record HoldLayerDto : LayerControlDto
{
	public required string Layer { get; init; }

	/// <summary>Active while the button is released.</summary>
	public bool? Inverted { get; init; }
}

public sealed record CycleLayersDto : LayerControlDto
{
	public required ImmutableArray<string> Layers { get; init; }
}
