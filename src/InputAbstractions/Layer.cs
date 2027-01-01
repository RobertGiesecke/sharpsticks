namespace SharpSticks.InputAbstractions;

/// <summary>A named route layer. Unlayered routes belong to <see cref="Main"/>.</summary>
public sealed class Layer
{
	public static Layer Main { get; } = new("main");

	public string Name { get; }
	public LayerReference? BaseLayer { get; }
	/// <summary>Macro actions run when this layer enters the effective layer ancestry.</summary>
	public ImmutableArray<IMacroAction> OnActivated { get; init; } = [];
	/// <summary>Macro actions run when this layer leaves the effective layer ancestry.</summary>
	public ImmutableArray<IMacroAction> OnDeactivated { get; init; } = [];

	/// <summary>Hide inherited routes driven by the same input button or axis.</summary>
	public bool HideSameSource { get; init; } = true;

	/// <summary>Hide inherited routes writing to the same output button, axis or mouse event.</summary>
	public bool HideSameTarget { get; init; }

	/// <summary>Single inherited routes, or everything one input does, that are off in this layer.</summary>
	public ImmutableArray<LayerBlock> Blocks { get; init; } = [];

	/// <summary>
	/// A button that is pressed while this layer is active, or one that is based on it. For a state that is made from several
	/// things: <c>landing.IsActive &amp; trigger</c>.
	/// </summary>
	public LayerState IsActive => new(this);

	public Layer(string name)
	{
		Name = name;
	}

	public Layer(string name, LayerReference baseLayer)
	{
		Name = name;
		BaseLayer = baseLayer;
	}

	public LayeredRoute Route(IConfigurableRoute route) => route.In(this);
}

public union LayerReference(Layer, string)
{
	public string LayerName => this switch
	{
		Layer { Name: var n } => n,
		string n => n,
	};

	private sealed class LayerNameEqualityComparer : IEqualityComparer<LayerReference>
	{
		public bool Equals(LayerReference x, LayerReference y) => StringComparer.OrdinalIgnoreCase.Equals(x.LayerName, y.LayerName);

		public int GetHashCode(LayerReference obj) => StringComparer.OrdinalIgnoreCase.GetHashCode(obj.LayerName);
	}

	public static IEqualityComparer<LayerReference> LayerNameComparer { get; } = new LayerNameEqualityComparer();
}

/// <summary>Associates a route (including a combined route) with a layer.</summary>
public sealed record LayeredRoute(IConfigurableRoute Route, LayerReference Layer) : IConfigurableRoute
{
	/// <summary>A name for <see cref="RouteReference"/>, where the route object itself isn't at hand.</summary>
	public string? Id { get; init; }

	/// <summary>
	/// The inherited routes this one hides, see <see cref="RouteOverrideExtensions.Replacing"/>. Null: the
	/// layer's <see cref="InputAbstractions.Layer.HideSameSource"/> decides. Empty: hides nothing by its source.
	/// </summary>
	public ImmutableArray<RouteReference>? Replaces { get; init; }
}

public sealed record LayerCycleRoute(IButtonSource Source, ImmutableArray<LayerReference> Layers) : IConfigurableRoute;

public sealed record LayerHoldRoute(IButtonSource Source, LayerReference Layer, bool Inverted = false) : IConfigurableRoute;

public static class LayerRoutingExtensions
{
	public static LayeredRoute In(this IConfigurableRoute route, LayerReference layer) =>
		new(route, layer);

	public static LayerCycleRoute CycleLayers(this IButtonSource source, params ReadOnlySpan<LayerReference> layers) =>
		new(source, [..layers]);

	public static LayerHoldRoute UseLayer(this IButtonSource source, LayerReference layer, bool inverted = false) =>
		new(source, layer, inverted);
}