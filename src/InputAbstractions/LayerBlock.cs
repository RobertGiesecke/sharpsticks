namespace SharpSticks.InputAbstractions;

/// <summary>One route of the profile: the route object itself, or the <see cref="LayeredRoute.Id"/> it was given.</summary>
public union RouteReference(IConfigurableRoute, string);

/// <summary>
/// What the output axis of a blocked route does as long as no active route writes to it. The default is
/// <see cref="Center"/>.
/// </summary>
public readonly record struct BlockedAxisOutput
{
	/// <summary>Stays at the last value written.</summary>
	public static BlockedAxisOutput Keep { get; } = new() { IsKept = true };

	public static BlockedAxisOutput Center => default;
	public static BlockedAxisOutput Min { get; } = At(-1.0);
	public static BlockedAxisOutput Max { get; } = At(1.0);

	/// <param name="position">From −1 to 1, as the output axis receives it: after curves.</param>
	public static BlockedAxisOutput At(double position) => position is >= -1.0 and <= 1.0
		? new() { Position = position }
		: throw new ArgumentOutOfRangeException(nameof(position), position, "An output axis goes from -1 to 1.");

	public bool IsKept { get; private init; }

	/// <summary>Where the axis goes, unless it <see cref="IsKept"/>.</summary>
	public double Position { get; private init; }
}

/// <summary>
/// Switches off inherited routes in a layer and in the layers based on it, without another route in
/// their place. The layer's own routes are never affected.
/// </summary>
public sealed record LayerBlock
{
	private LayerBlock()
	{
	}

	/// <summary>Blocks one inherited route. A combined route is blocked as a whole.</summary>
	public static LayerBlock Of(RouteReference route, BlockedAxisOutput axisOutput = default) =>
		new() { Route = route, AxisOutput = axisOutput };

	/// <summary>
	/// Blocks every inherited route driven by the button. It still works as a layer control and inside
	/// modifiers.
	/// </summary>
	public static LayerBlock Input(IButtonSource source) => new() { Source = source };

	/// <summary>
	/// Blocks every inherited route driven by the axis, whatever its invert or deadzone. It still works
	/// inside modifiers and as the second axis of a merge.
	/// </summary>
	public static LayerBlock Input(IAxisSource source, BlockedAxisOutput axisOutput = default) =>
		new() { Source = source, AxisOutput = axisOutput };

	/// <summary>Null if the block is for an input.</summary>
	public RouteReference? Route { get; private init; }

	/// <summary>An <see cref="IButtonSource"/> or <see cref="IAxisSource"/>. Null if the block is for a route.</summary>
	public IFillDevices? Source { get; private init; }

	public BlockedAxisOutput AxisOutput { get; private init; }
}

public static class RouteOverrideExtensions
{
	/// <summary>
	/// Hides exactly these inherited routes in the route's layer and the layers based on it. The layer's
	/// <see cref="Layer.HideSameSource"/> no longer applies to this route: without any routes named here
	/// it is added next to the inherited ones.
	/// </summary>
	public static LayeredRoute Replacing(this LayeredRoute route, params ReadOnlySpan<RouteReference> routes) =>
		route with { Replaces = [..routes] };
}
