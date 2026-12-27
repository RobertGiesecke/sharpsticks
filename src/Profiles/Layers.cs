namespace SharpSticks.Profiles;

/// <summary>A mode. <c>main</c> is always there and has no base.</summary>
public sealed record LayerDto
{
	public const string MainId = "main";

	public required string Id { get; init; }
	public string? Name { get; init; }

	/// <summary>The layer this one inherits from; the main layer if not set.</summary>
	public string? Base { get; init; }

	public bool? HideSameSource { get; init; }
	public bool? HideSameTarget { get; init; }

	/// <summary>Inherited routes or inputs that are off in this layer. Not supported by the runtime yet.</summary>
	public ImmutableArray<BlockDto>? Blocks { get; init; }

	/// <summary>
	/// Runs when the layer, or one based on it, becomes active. Everything is based on
	/// <see cref="MainId"/>, so there it runs once, when the profile starts.
	/// </summary>
	public ImmutableArray<MacroActionDto>? OnActivated { get; init; }
	public ImmutableArray<MacroActionDto>? OnDeactivated { get; init; }
}

public enum BlockedAxisBehavior
{
	Keep,
	Center,
	Min,
	Max,
	Value,
}

/// <summary>Blocks one inherited route, or everything one input does.</summary>
public sealed record BlockDto
{
	public string? Route { get; init; }
	public AxisSourceDto? Axis { get; init; }
	public ButtonSourceDto? Button { get; init; }
	public BlockedAxisBehavior? Output { get; init; }
	public double? Value { get; init; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(HoldLayerDto), "hold")]
[JsonDerivedType(typeof(CycleLayersDto), "cycle")]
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
