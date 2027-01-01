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

/// <summary>
/// A number as it was measured, such as a speed or the percent of a battery. It has no ends, so it is no axis: nothing can take it for one,
/// neither a route nor a lever. It can be compared, <c>speed &gt; 200</c>. See <see cref="IComputedAxisSource"/> for the rest.
/// </summary>
/// <remarks>
/// The unit and the usual range can depend on the settings. They are also asked for while a profile is only being edited, so answer from
/// the settings alone, and open nothing.
/// </remarks>
public interface IComputedValueSource : INumberSource
{
	/// <summary>Such as "m/s" or "%". Null if it has none.</summary>
	string? Unit => null;

	/// <summary>It is always a whole number. Only such a one can be compared with = and &lt;&gt;, because others are hardly ever exactly the same.</summary>
	bool IsWhole => false;

	/// <summary>Where the number usually is: 0 to 5. It limits nothing. The editor begins with it, and its bars go from end to end of it.</summary>
	NumberRange? UsualRange => null;

	/// <inheritdoc cref="IComputedAxisSource.CreateRuntimeSource{TInputDevice}"/>
	IRuntimeValueSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice;
}

/// <summary>From one number to another.</summary>
public readonly record struct NumberRange(double From, double To);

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

/// <summary>
/// Gives the number of a <see cref="IComputedValueSource"/>. See <see cref="IRuntimeAxisSource"/>. With data from outside, call
/// <see cref="OutsideSignal.Set"/> for each change of the number, and for nothing else.
/// </summary>
public interface IRuntimeValueSource
{
	/// <summary>
	/// Called exactly once per frame, before all routes and modifiers. Shouldn't allocate. Without a finite number, there is no data for
	/// this frame.
	/// </summary>
	double GetValue(InputFrame frame);
}

/// <summary>Works out a computed button. See <see cref="IRuntimeAxisSource"/>.</summary>
public interface IRuntimeButtonSource
{
	/// <inheritdoc cref="IRuntimeAxisSource.GetValue"/>
	bool IsPressed(InputFrame frame);
}

/// <summary>A part of a setup that can say why it does not work, such as a source or an output of an extension.</summary>
public interface IReportsProblem
{
	/// <summary>
	/// What keeps it from working, as a sentence for the user: "The game isn't running." Null if nothing does.
	/// </summary>
	/// <remarks>
	/// Read about once a second while somebody looks, and not by the frame loop. So it must be safe to read from any
	/// thread, and must not wait for anything. Give the same string until something changes, so that nothing is made anew.
	/// </remarks>
	string? Problem { get; }

	/// <summary>
	/// False if the user has nothing to change, as with "Star Citizen isn't running.": the editor then shows the text as a state, and not as
	/// something that is wrong. Read right after <see cref="Problem"/>.
	/// </summary>
	bool IsFault => true;
}

/// <summary>
/// For the runtime object of a computed source whose data comes from outside, such as from a game or a device that is no
/// joystick: an <see cref="IRuntimeAxisSource"/>, <see cref="IRuntimeValueSource"/> or <see cref="IRuntimeButtonSource"/> that implements this too. It reads
/// on a thread of its own and calls <see cref="OutsideSignal.Set"/> when a value has changed.
/// </summary>
/// <remarks>
/// <para>
/// The runtime disposes it when it ends, and also if the rest of the setup can't be built. A pause doesn't. When a
/// changed profile takes over, the new object is made before the old one is disposed, so both can share one connection.
/// </para>
/// <para>
/// Before a constructor throws, it has to close what it has opened. Nobody else knows of it yet.
/// </para>
/// </remarks>
public interface IOutsideRuntimeSource : IReportsProblem, IDisposable
{
	/// <summary>
	/// Whether there is data. Without any, it counts like a stick that is unplugged: the axis is at rest, the button is
	/// released, a value isn't there, and a state made from it is off, inverted or not. When there is data again, it counts at once.
	/// </summary>
	/// <remarks>
	/// Asked once per frame, right before the value, which is only asked for if this is true. A short gap in the data is
	/// best bridged here, by going on with the last value for a while.
	/// </remarks>
	bool IsAvailable { get; }

	string? IReportsProblem.Problem => null;
}

/// <summary>
/// For the runtime object of a computed axis that is made of a number, such as a speed: that number, for the list in the editor.
/// The unit is in <see cref="OfferedEntry{T}.Unit"/>.
/// </summary>
/// <remarks>Only for extensions that were made before there was <see cref="IComputedValueSource"/>. Use that one.</remarks>
//TODO: remove it together with OfferedEntry.Unit as soon as all seven extensions have values, and no profile pins an older one.
public interface IReportsNumber
{
	/// <summary>Asked for right after <see cref="IRuntimeAxisSource.GetValue"/>, and only while somebody looks at the list. Null if there is none now.</summary>
	double? Number { get; }
}

/// <summary>
/// Wakes the frame loop when data from outside has changed. A source gets it from <see cref="IRuntimeContext.OutsideSignal"/>.
/// </summary>
public sealed class OutsideSignal
{
	private readonly EventWaitHandle _Changed;

	internal OutsideSignal(EventWaitHandle changed) => _Changed = changed;

	/// <summary>
	/// Asks for a frame, from any thread. Only call it when a value is really another one, or <see cref="IOutsideRuntimeSource.IsAvailable"/>
	/// is: each call can cost a frame. After the runtime has ended, it does nothing.
	/// </summary>
	public void Set()
	{
		try
		{
			_Changed.Set();
		}
		catch (ObjectDisposedException)
		{
			// Whoever waited is gone.
		}
	}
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
