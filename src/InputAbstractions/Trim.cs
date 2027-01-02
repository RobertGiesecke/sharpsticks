namespace SharpSticks.InputAbstractions;

/// <summary>
/// Moves the center of an axis, so that a plane flies straight on without a hand on the stick. What the stick gives is added to it.
/// </summary>
/// <remarks>
/// It keeps where it is while its route doesn't work, during a pause, and when the profile changes. A button that is down already when it begins
/// to work is no press.
/// </remarks>
public sealed record Trim : IAxisModifier
{
	/// <summary>
	/// So long <see cref="More"/> or <see cref="Less"/> has to be held until it goes on moving. Until then it is a press, which moves by exactly one
	/// <see cref="Step"/>.
	/// </summary>
	public static TimeSpan HoldDelay { get; } = TimeSpan.FromMilliseconds(400);

	/// <summary>
	/// What the axis gives when this is pressed stays. The stick then does nothing on its way back, and counts from its center again.
	/// </summary>
	public IButtonSource? Hold { get; init; }

	/// <summary>Moves the center up.</summary>
	public IButtonSource? More { get; init; }

	/// <summary>Moves the center down.</summary>
	public IButtonSource? Less { get; init; }

	/// <summary>The center is where it was at first, and the stick counts as it is.</summary>
	public IButtonSource? BackToZero { get; init; }

	/// <summary>How far one press of <see cref="More"/> or <see cref="Less"/> moves it. From the center to the end is 1. With 0, it moves only while one is held, and at once.</summary>
	public double Step { get; init; } = 0.02;

	/// <summary>How far it moves in each second while <see cref="More"/> or <see cref="Less"/> is held. With 0, only a press moves it.</summary>
	public double PerSecond { get; init; } = 0.25;

	/// <summary>How long it takes to get to where a press or <see cref="BackToZero"/> moves it. With 0, it is there at once.</summary>
	[ConfigName("overMs")]
	public TimeSpan Over { get; init; } = TimeSpan.FromMilliseconds(100);

	/// <summary>
	/// Names it for <see cref="CurveTuning"/>: <see cref="Step"/>, <see cref="PerSecond"/> and <see cref="Over"/> can then change while it runs.
	/// </summary>
	public string? Id { get; init; }

	/// <summary>What is wrong with its numbers. Null if nothing is.</summary>
	public string? FindFault() =>
		!(Step is >= 0.0 and <= 1.0) ? "A press moves it by 0 to 1."
		: !(PerSecond >= 0.0 && double.IsFinite(PerSecond)) ? "It can't move by less than 0 in a second."
		: Over < TimeSpan.Zero ? "A change can't take less than no time."
		: null;

	public void FillDevices(ICollection<int> deviceIds)
	{
		Hold?.FillDevices(deviceIds);
		More?.FillDevices(deviceIds);
		Less?.FillDevices(deviceIds);
		BackToZero?.FillDevices(deviceIds);
	}

	/// <exception cref="InvalidOperationException">Its numbers don't fit.</exception>
	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		if (FindFault() is { } problem)
		{
			throw new InvalidOperationException($"A trim: {problem}");
		}

		// Each route has its own, also if they share its settings: their axes are elsewhere.
		var modifier = new RuntimeModifier(this, context);
		if (Id is { } id)
		{
			context.LiveTuning?.Add(id, modifier);
		}

		return modifier;
	}

	/// <summary>A button, and whether it was down in the last frame. One that isn't there counts as held, so that it is no press if it comes back held.</summary>
	private struct Press
	{
		private bool _WasDown;

		public bool IsDown { get; private set; }

		public static Press Held => new() { _WasDown = true };

		/// <returns>Whether it was pressed just now.</returns>
		public bool Read(ButtonSourceSlot? slot, InputFrame frame)
		{
			if (slot is not { } button)
			{
				return false;
			}

			var isThere = frame.IsButtonAvailable(button) && !frame.IsButtonLost(button);
			IsDown = isThere && frame.IsButtonPressed(button);
			var isPress = IsDown && !_WasDown;
			_WasDown = IsDown || !isThere;
			return isPress;
		}
	}

	private struct TrimState
	{
		public bool HasStarted;
		public long LastTime;

		/// <summary>Where the center is now, and where it goes.</summary>
		public double Center, Target;

		/// <summary>The seconds until it is there.</summary>
		public double Left;

		/// <summary>The part of the stick that is already in the center. It gets less as the stick goes back, and never more.</summary>
		public double Taken;

		/// <summary>1 while More is held, -1 while Less is, and for how many seconds.</summary>
		public int Direction;
		public double HeldFor;

		public Press Hold, More, Less, BackToZero;
	}

	private sealed record RuntimeModifier : StatefulRuntimeInputModifier<double, TrimState>, IRuntimeAxisModifier, ISuspendableRuntimeModifier, IHandsOverState, ITunableModifier, ITrimmingRuntimeModifier
	{
		private readonly Trim _Built;
		private readonly ITimeSource _Time;
		private readonly FrameRequest? _Frames;
		private readonly ButtonSourceSlot? _Hold, _More, _Less, _BackToZero;

		// Only changed between two frames.
		private double _Step, _PerSecond, _OverSeconds, _DelaySeconds;

		public RuntimeModifier(Trim trim, IRuntimeContext context)
		{
			_Built = trim;
			_Time = context.TimeSource;
			_Frames = context.FrameRequest;
			(_Hold, _More, _Less, _BackToZero) = (Slot(trim.Hold), Slot(trim.More), Slot(trim.Less), Slot(trim.BackToZero));
			Take(trim);

			ButtonSourceSlot? Slot(IButtonSource? button) => button is null ? null : context.RegisterButtonSource(button);
		}

		public double Center => State.Center;

		// The buttons stay those that were built.
		public object? Prepare(IAxisModifier parameters) => parameters is Trim trim && trim.FindFault() is null ? trim : null;

		public void Take(object prepared)
		{
			var trim = (Trim)prepared;
			(_Step, _PerSecond, _OverSeconds) = (trim.Step, trim.PerSecond, trim.Over.TotalSeconds);
			_DelaySeconds = trim.Step > 0.0 ? HoldDelay.TotalSeconds : 0.0;
		}

		public void TakeStateOf(IRuntimeAxisModifier previous)
		{
			if (previous is not RuntimeModifier other)
			{
				return;
			}

			ref var state = ref ChangeableState;
			state = other.State;
			// Another button that is down now wasn't pressed for this.
			KeepIfSame(ref state.Hold, _Built.Hold, other._Built.Hold);
			KeepIfSame(ref state.BackToZero, _Built.BackToZero, other._Built.BackToZero);
			if (!KeepIfSame(ref state.More, _Built.More, other._Built.More) | !KeepIfSame(ref state.Less, _Built.Less, other._Built.Less))
			{
				state.Direction = 0;
			}
		}

		private static bool KeepIfSame(ref Press press, IButtonSource? button, IButtonSource? before)
		{
			if (Equals(button, before))
			{
				return true;
			}

			press = Press.Held;
			return false;
		}

		public void SkipInactiveTime(long elapsedTicks)
		{
			if (elapsedTicks <= 0)
			{
				return;
			}

			ref var state = ref ChangeableState;
			state.LastTime += elapsedTicks;
			LetButtonsGo(ref state);
		}

		private static void LetButtonsGo(ref TrimState state)
		{
			state.Hold = state.More = state.Less = state.BackToZero = Press.Held;
			state.Direction = 0;
		}

		protected override double Apply(double input, InputFrame frame, ref TrimState state, ApplyMode applyMode)
		{
			if (applyMode == ApplyMode.Peek)
			{
				return state.Center + input - StillTaken(state.Taken, input);
			}

			var now = _Time.GetTimestamp();
			if (!state.HasStarted)
			{
				state.HasStarted = true;
				LetButtonsGo(ref state);
			}
			else if (now > state.LastTime)
			{
				Pass(ref state, (now - state.LastTime) / (double)_Time.Frequency);
			}

			state.LastTime = now;
			state.Taken = StillTaken(state.Taken, input);
			ReadButtons(ref state, input, frame);
			if (state.Left > 0.0 || state.Direction != 0 && _PerSecond > 0.0 && state.Target * state.Direction < 1.0)
			{
				_Frames?.IsWanted = true;
			}

			return state.Center + input - state.Taken;
		}

		private static double StillTaken(double taken, double input) =>
			taken > 0.0 ? Math.Clamp(input, 0.0, taken) : taken < 0.0 ? Math.Clamp(input, taken, 0.0) : 0.0;

		/// <summary>What was so since the last frame was so all the time in between.</summary>
		private void Pass(ref TrimState state, double elapsed)
		{
			if (state.Left > 0.0)
			{
				state.Center = elapsed < state.Left ? state.Center + (state.Target - state.Center) * (elapsed / state.Left) : state.Target;
				state.Left = Math.Max(0.0, state.Left - elapsed);
			}

			if (state.Direction != 0)
			{
				var before = Math.Max(state.HeldFor, _DelaySeconds);
				state.HeldFor += elapsed;
				if (state.HeldFor > before)
				{
					var way = state.Direction * _PerSecond * (state.HeldFor - before);
					state.Target = Math.Clamp(state.Target + way, -1.0, 1.0);
					state.Center = Math.Clamp(state.Center + way, -1.0, 1.0);
				}
			}
		}

		private void ReadButtons(ref TrimState state, double input, InputFrame frame)
		{
			if (state.Hold.Read(_Hold, frame))
			{
				state.Center = state.Target = Math.Clamp(state.Center + input - state.Taken, -1.0, 1.0);
				state.Left = 0.0;
				state.Taken = input;
			}

			if (state.BackToZero.Read(_BackToZero, frame))
			{
				// The stick counts as it is again. The output gets there together with the center.
				state.Center -= state.Taken;
				state.Taken = 0.0;
				MoveTo(ref state, 0.0);
			}

			var isMore = state.More.Read(_More, frame);
			var isLess = state.Less.Read(_Less, frame);
			if (isMore || isLess)
			{
				state.Direction = isMore ? 1 : -1;
				state.HeldFor = 0.0;
				if (_Step > 0.0)
				{
					MoveTo(ref state, Math.Clamp(state.Target + state.Direction * _Step, -1.0, 1.0));
				}
			}
			else if (state.Direction > 0 && !state.More.IsDown || state.Direction < 0 && !state.Less.IsDown)
			{
				state.Direction = 0;
			}
		}

		private void MoveTo(ref TrimState state, double target)
		{
			state.Target = target;
			state.Left = _OverSeconds;
			if (_OverSeconds <= 0.0)
			{
				state.Center = target;
			}
		}
	}
}
