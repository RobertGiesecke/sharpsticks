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
/// joystick: an <see cref="IRuntimeAxisSource"/> or <see cref="IRuntimeButtonSource"/> that implements this too. It reads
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
	/// released, and a state made from it is off, inverted or not. When there is data again, it counts at once.
	/// </summary>
	/// <remarks>
	/// Asked once per frame, right before the value, which is only asked for if this is true. A short gap in the data is
	/// best bridged here, by going on with the last value for a while.
	/// </remarks>
	bool IsAvailable { get; }

	string? IReportsProblem.Problem => null;
}

/// <summary>
/// For the runtime object of a computed axis that is made of a number, such as a speed: that number, for the list in the editor
/// and for comparing it, as in <c>speed &gt; 200</c>. The unit is in <see cref="OfferedEntry{T}.Unit"/>.
/// </summary>
public interface IReportsNumber
{
	/// <summary>Asked for right after <see cref="IRuntimeAxisSource.GetValue"/>, while somebody looks at the list or something compares it. Null if there is none now.</summary>
	double? Number { get; }

	/// <summary>False if this one only has its place on the axis, such as a share from 0 to 1. It is compared by that then. Has to stay the same.</summary>
	bool HasNumber => true;

	/// <summary>
	/// It only ever is 0, 1, 2 and so on, such as a count. Only then can it be compared with an exact number. Say the same in
	/// <see cref="OfferedEntry{T}.IsWhole"/>, which the editor knows without a running profile.
	/// </summary>
	bool IsWhole => false;

	/// <summary>
	/// Called once while the runtime is built, if something compares the number. Data from outside has to call
	/// <see cref="OutsideSignal.Set"/> from then on also when only the number has changed, for example above the end of the axis.
	/// </summary>
	void ReportChanges()
	{
	}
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
