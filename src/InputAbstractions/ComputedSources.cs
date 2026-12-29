namespace SharpSticks.InputAbstractions;

/// <summary>
/// An axis that no device has: it is worked out from other inputs once per frame, such as an axis from
/// two buttons. Goes from -1 to 1, and further values are cut off. Works as the source of a route. With
/// <see cref="DeriveConfigAttribute"/> on the class, profiles can use it too.
/// </summary>
/// <remarks>
/// <para>
/// Equal sources share one runtime object, so make it a record. <see cref="IFillDevices.FillDevices"/>
/// has to name the devices of all inputs it reads.
/// </para>
/// <para>
/// While one of the inputs it has registered is unavailable, it is unavailable too, and its runtime object
/// isn't called.
/// </para>
/// <para>
/// It can read other computed sources, and gets their values of the same frame. If they lead back to it, the
/// runtime refuses to be built. It can't notice that if the objects themselves contain each other.
/// </para>
/// </remarks>
public interface IComputedAxisSource : IAxisSource
{
	/// <summary>Called once while the runtime is built. Register the inputs here and keep their slots.</summary>
	IRuntimeAxisSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice;
}

/// <summary>A computed axis without a center, like a lever. Goes from 0 to 1.</summary>
public interface IUncenteredComputedAxisSource : IComputedAxisSource;

/// <summary>A button that no device has, worked out from other inputs. See <see cref="IComputedAxisSource"/>.</summary>
public interface IComputedButtonSource : IButtonSource
{
	/// <inheritdoc cref="IComputedAxisSource.CreateRuntimeSource{TInputDevice}"/>
	IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice;
}

/// <summary>
/// Works out a computed axis. Add <see cref="IContinuousRuntimeModifier"/> if the value changes over time
/// while its inputs stand still, and <see cref="ISuspendableRuntimeModifier"/> if the time of a pause must not count.
/// </summary>
public interface IRuntimeAxisSource
{
	/// <summary>
	/// Called exactly once per frame, before all routes and modifiers. Shouldn't allocate. A result that
	/// is not a number makes the axis unavailable for this frame.
	/// </summary>
	double GetValue(InputFrame frame);
}

/// <summary>Works out a computed button. See <see cref="IRuntimeAxisSource"/>.</summary>
public interface IRuntimeButtonSource
{
	/// <inheritdoc cref="IRuntimeAxisSource.GetValue"/>
	bool IsPressed(InputFrame frame);
}

/// <summary>
/// A computed axis with a route's own settings. Routes with different ones still share the same axis.
/// </summary>
public sealed record ComputedAxisBinding : IAxisSource
{
	public required IComputedAxisSource Source { get; init; }

	/// <summary>Swaps the two ends.</summary>
	public bool Invert { get; init; }

	/// <summary>From 0 to below 1. Values up to this one count as 0, and the rest is stretched.</summary>
	public double Deadzone { get; init; }

	public void FillDevices(ICollection<int> deviceIds) => Source.FillDevices(deviceIds);
}
