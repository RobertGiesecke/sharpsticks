namespace SharpSticks.InputAbstractions;

/// <summary>
/// An axis that stays where it is until something moves it: a throttle from a small stick that goes back to its center by itself, or from two
/// buttons.
/// <code>
/// new MovedAxis { MovedBy = stick.BindAxis(Axis.Y).WithDeadzone(0.05), Start = -1 }.RouteTo(vJoy1.BindAxis(Axis.Z));
/// new MovedAxis { More = stick.BindButton(3), Less = stick.BindButton(4) };
/// </code>
/// </summary>
/// <remarks>
/// <para>
/// It keeps its place during a pause, and when the profile changes. If the device that moves it is gone, it stays where it is.
/// </para>
/// <para>A stick that doesn't rest exactly in its center moves it slowly all the time, so give <see cref="MovedBy"/> a deadzone.</para>
/// <para>Equal ones share one runtime object.</para>
/// </remarks>
public sealed record MovedAxis : IComputedAxisSource
{
	/// <summary>How far this is pushed is how fast the axis moves. Pushed all the way, it goes from one end to the other in <see cref="FullTravel"/>.</summary>
	public IAxisSource? MovedBy { get; init; }

	/// <summary>While this is held, the axis moves up, as fast as if <see cref="MovedBy"/> was pushed all the way.</summary>
	public IButtonSource? More { get; init; }

	/// <summary>While this is held, the axis moves down.</summary>
	public IButtonSource? Less { get; init; }

	/// <summary>Puts the axis back to <see cref="Start"/> at once, and keeps it there while it is held.</summary>
	public IButtonSource? BackToStart { get; init; }

	/// <summary>How long it takes from -1 to 1 at full speed.</summary>
	[ConfigName("fullTravelMs")]
	public TimeSpan FullTravel { get; init; } = TimeSpan.FromSeconds(2);

	/// <summary>Where it is at first, from -1 to 1.</summary>
	public double Start { get; init; }

	/// <summary>It goes no lower than this.</summary>
	public double Lowest { get; init; } = -1.0;

	/// <summary>It goes no higher than this.</summary>
	public double Highest { get; init; } = 1.0;

	/// <summary>
	/// Names it. An axis with the same name goes on where this one was when a runtime takes the place of another one, whatever else has changed.
	/// Without it, one that is moved by the same inputs does. In a runtime that was built for live tuning, its numbers can change while it runs,
	/// see <see cref="ForTuning"/>.
	/// </summary>
	public string? Id { get; init; }

	/// <summary>What is wrong with it. Null if nothing is.</summary>
	public string? FindFault() =>
		MovedBy is null && More is null && Less is null ? "Nothing moves it. It needs an axis or a button."
		: FindFaultOfNumbers();

	private string? FindFaultOfNumbers() =>
		FullTravel <= TimeSpan.Zero ? "It needs some time to get from one end to the other."
		: !(Lowest >= -1.0 && Highest <= 1.0 && Lowest < Highest) ? "Its ends are from -1 to 1, and the lower one is below the higher one."
		: !(Start >= Lowest && Start <= Highest) ? "It has to start between its ends."
		: null;

	/// <summary>The numbers of this one, as <c>ITunableRuntime.TryTune</c> takes them with its <see cref="Id"/>. What moves it stays as it was built.</summary>
	public IAxisModifier ForTuning() => new Numbers(this);

	public void FillDevices(ICollection<int> deviceIds)
	{
		MovedBy?.FillDevices(deviceIds);
		More?.FillDevices(deviceIds);
		Less?.FillDevices(deviceIds);
		BackToStart?.FillDevices(deviceIds);
	}

	/// <exception cref="InvalidOperationException">Something is wrong with it.</exception>
	public IRuntimeAxisSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		if (FindFault() is { } problem)
		{
			throw new InvalidOperationException($"An axis that stays where it is: {problem}");
		}

		var runtime = new MovedAxisRuntime(this, context);
		if (Id is { } id)
		{
			context.LiveTuning?.Add(id, runtime);
		}

		return runtime;
	}

	/// <summary>Only carries them to <see cref="CurveTuning.TryTune"/>.</summary>
	internal sealed record Numbers(MovedAxis Axis) : IAxisModifier
	{
		public bool AreFine => Axis.FindFaultOfNumbers() is null;

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => throw new InvalidOperationException("These are only the numbers of an axis.");
	}
}

internal sealed class MovedAxisRuntime : IRuntimeAxisSource, ISuspendableRuntimeModifier, ITunableModifier
{
	/// <summary>
	/// In seconds. While it moves, the frames come far closer together than this. A longer gap is a time in which nobody asked, such as one without
	/// data, and nobody has moved it then.
	/// </summary>
	private const double LongestGap = 0.1;

	private readonly AxisSourceSlot? _MovedBy;
	private readonly ButtonSourceSlot? _More, _Less, _BackToStart;
	private readonly ITimeSource _Time;
	private readonly FrameRequest? _Frames;

	// Only changed between two frames.
	private double _Start, _Lowest, _Highest, _PerSecond;

	private long _LastTime;

	/// <summary>From -1 to 1. It counts from the frame in which it came until the next one.</summary>
	private double _Speed;

	public MovedAxisRuntime(MovedAxis axis, IRuntimeContext context)
	{
		Axis = axis;
		_Time = context.TimeSource;
		_Frames = context.FrameRequest;
		_MovedBy = axis.MovedBy is { } source ? context.RegisterAxisSource(source) : null;
		(_More, _Less, _BackToStart) = (Slot(axis.More), Slot(axis.Less), Slot(axis.BackToStart));
		Position = axis.Start;
		UseNumbers(axis);

		ButtonSourceSlot? Slot(IButtonSource? button) => button is null ? null : context.RegisterButtonSource(button);
	}

	public MovedAxis Axis { get; }
	public double Position { get; private set; }

	/// <summary>Whether this one is the other one with other settings.</summary>
	public bool IsSameAs(MovedAxis other) => Axis.Id is not null || other.Id is not null
		? Axis.Id == other.Id
		: Equals(Axis.More, other.More) && Equals(Axis.Less, other.Less)
			&& (Axis.MovedBy is null || other.MovedBy is null ? Axis.MovedBy is null && other.MovedBy is null : ModifierHandover.IsSameInput(Axis.MovedBy, other.MovedBy));

	/// <summary>It is here now. Between two frames.</summary>
	public void PutTo(double position) => Position = Math.Clamp(position, _Lowest, _Highest);

	public void ContinueFrom(MovedAxisRuntime other)
	{
		PutTo(other.Position);
		(_LastTime, _Speed) = (other._LastTime, other._Speed);
	}

	public double GetValue(InputFrame frame)
	{
		var now = _Time.GetTimestamp();
		if (_Speed != 0.0)
		{
			PutTo(Position + _Speed * _PerSecond * Math.Min((now - _LastTime) / (double)_Time.Frequency, LongestGap));
		}

		_LastTime = now;
		if (IsDown(_BackToStart))
		{
			Position = _Start;
			_Speed = 0.0;
			return Position;
		}

		_Speed = Math.Clamp((_MovedBy is { } axis ? frame.GetAxisValue(axis) : 0.0) + (IsDown(_More) ? 1.0 : 0.0) - (IsDown(_Less) ? 1.0 : 0.0), -1.0, 1.0);
		if (_Speed > 0.0 ? Position < _Highest : _Speed < 0.0 && Position > _Lowest)
		{
			_Frames?.IsWanted = true;
		}

		return Position;

		bool IsDown(ButtonSourceSlot? button) => button is { } slot && frame.IsButtonPressed(slot);
	}

	public void SkipInactiveTime(long elapsedTicks) => _LastTime += elapsedTicks;

	public object? Prepare(IAxisModifier parameters) => parameters is MovedAxis.Numbers { AreFine: true } numbers ? numbers.Axis : null;

	public void Take(object prepared) => UseNumbers((MovedAxis)prepared);

	private void UseNumbers(MovedAxis axis)
	{
		(_Start, _Lowest, _Highest, _PerSecond) = (axis.Start, axis.Lowest, axis.Highest, 2.0 / axis.FullTravel.TotalSeconds);
		PutTo(Position);
	}
}
