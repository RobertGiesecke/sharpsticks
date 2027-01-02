namespace SharpSticks.OutputAbstractions;

/// <summary>Counts the presses of one button for a <see cref="PressState"/>. All times are in ticks of the runtime's clock.</summary>
/// <remarks>
/// When only time has to pass, <see cref="NextDeadlineTicks"/> says when the next frame has to come at the latest. The loop waits until then
/// and not any shorter, so a press costs one frame at the end of its time, and a button that is at rest costs none.
/// </remarks>
internal sealed class RuntimePress
{
	private enum Stage : byte
	{
		/// <summary>The button is up, or it is down and that doesn't count.</summary>
		None,

		/// <summary>It is down, and not for too long yet.</summary>
		First,

		/// <summary>It was let go, and a second press would be within the time.</summary>
		Between,

		/// <summary>It is down for longer than the time.</summary>
		Long,

		/// <summary>It is down for the second time.</summary>
		Second,
	}

	private enum Pulse : byte
	{
		None,
		On,

		/// <summary>The next one follows, and a game has to see that there are two.</summary>
		Break,
	}

	private readonly PressKind _Kind;
	private readonly double? _Ms;
	private readonly double? _PulseMs;
	private readonly FollowedSettings<TapTimes> _Times;
	private readonly long _Frequency;

	// Of the press that is going on. The layer can have others by the time it ends.
	private long _DownTicks;
	private long _SecondTicks;
	private long _PulseTicks;

	private Stage _Stage;
	private Pulse _Pulse;
	private bool _HasNextPulse;

	/// <summary>A button that is held already is no press.</summary>
	private bool _WasPressed = true;

	private long _PressedAt;

	/// <summary>When the pulse or the break ends.</summary>
	private long _PulseEnd;

	/// <summary>Only for <see cref="PressKind.ToggledOrHeld"/>: on without being held.</summary>
	public bool IsSwitchedOn { get; set; }

	/// <param name="press">What it counts.</param>
	/// <param name="times">For what it doesn't say itself.</param>
	/// <param name="frequency">Of the runtime's clock.</param>
	public RuntimePress(PressState press, FollowedSettings<TapTimes> times, long frequency)
	{
		if (press.Kind == PressKind.PressedWhile != press.While is not null)
		{
			throw new InvalidOperationException($"{press}: {nameof(PressState.While)} is there for {nameof(PressKind.PressedWhile)}, and only for that.");
		}

		if (press.Ms is not (null or > 0 and <= int.MaxValue) || press.PulseMs is not (null or > 0 and <= int.MaxValue))
		{
			throw new InvalidOperationException($"{press}: the times have to be above 0 ms.");
		}

		_Kind = press.Kind;
		_Ms = press.Ms;
		_PulseMs = press.PulseMs;
		_Times = times;
		_Frequency = frequency;
	}

	/// <summary>The slot of what has to be on at the press. -1 for none.</summary>
	public int Condition { get; init; } = -1;

	/// <summary>It can be on while the button isn't there, because somebody has switched it on.</summary>
	public bool OutlivesButton => _Kind == PressKind.ToggledOrHeld;

	/// <summary>When something changes without the button. Null while it only waits for the button.</summary>
	public long? NextDeadlineTicks
	{
		get
		{
			long? press = _Stage switch { Stage.First => _PressedAt + _DownTicks, Stage.Between => _PressedAt + _SecondTicks, _ => null };
			return _Pulse != Pulse.None && (press is null || _PulseEnd < press) ? _PulseEnd : press;
		}
	}

	/// <summary>Once per frame.</summary>
	/// <param name="isPressed">Whether the button is down.</param>
	/// <param name="isThere">False while nobody knows whether it is.</param>
	/// <param name="counts">Whether a press that begins now counts.</param>
	/// <param name="now">The same for all of them in a frame, so that no press counts for two.</param>
	/// <returns>Whether it is on.</returns>
	public bool Step(bool isPressed, bool isThere, bool counts, long now)
	{
		if (!isThere)
		{
			// If it comes back held, that is no press.
			_WasPressed = true;
			_Stage = Stage.None;
			EndPulses();
			return IsSwitchedOn;
		}

		if (isPressed != _WasPressed)
		{
			_WasPressed = isPressed;
			if (isPressed && _Kind == PressKind.PressedWhile)
			{
				// There is no time to wait for.
				_Stage = counts ? Stage.Long : Stage.None;
			}
			else if (isPressed)
			{
				Press(now);
			}
			else
			{
				LetGo(now);
			}
		}

		// After the button: what it does in the frame that ends the time was still within it.
		if (_Stage == Stage.First && now - _PressedAt >= _DownTicks || _Stage == Stage.Between && now - _PressedAt >= _SecondTicks)
		{
			if (_Stage == Stage.Between && _Kind == PressKind.PressedOnce)
			{
				StartPulse(now);
			}

			_Stage = _Stage == Stage.First ? Stage.Long : Stage.None;
		}

		if (_Pulse != Pulse.None && now >= _PulseEnd)
		{
			GoOnWithPulses(now);
		}

		return _Kind switch
		{
			PressKind.HeldFor or PressKind.PressedWhile => _Stage == Stage.Long,
			PressKind.PressedTwice => _Stage == Stage.Second,
			PressKind.ToggledOrHeld => IsSwitchedOn || _Stage is Stage.First or Stage.Long,
			_ => _Pulse == Pulse.On,
		};
	}

	private void Press(long now)
	{
		if (_Stage == Stage.Between)
		{
			_Stage = Stage.Second;
			return;
		}

		_Stage = Stage.First;
		_PressedAt = now;
		var times = _Times.Current;
		_SecondTicks = Ticks(_Ms ?? PressState.TimeOf(_Kind, times));
		// Only for a single press, a tap and the wait for the second press are two things.
		_DownTicks = _Kind == PressKind.PressedOnce ? Ticks(times.LongestMs) : _SecondTicks;
		_PulseTicks = Ticks(_PulseMs ?? times.PulseMs);
	}

	private long Ticks(double ms) => Math.Max(1, (long)(ms * _Frequency / 1000.0));

	private void LetGo(long now)
	{
		var was = _Stage;
		_Stage = Stage.None;
		switch (_Kind)
		{
			case PressKind.Tapped when was == Stage.First:
				StartPulse(now);
				break;
			case PressKind.PressedTwice or PressKind.PressedOnce when was == Stage.First:
				_Stage = Stage.Between;
				break;
			case PressKind.ToggledOrHeld when was != Stage.None:
				// Held for long, it is only on for that long, also if it was on before.
				IsSwitchedOn = !IsSwitchedOn && was == Stage.First;
				break;
		}
	}

	private void StartPulse(long now)
	{
		if (_Pulse != Pulse.None)
		{
			_HasNextPulse = true;
			return;
		}

		_Pulse = Pulse.On;
		_PulseEnd = now + _PulseTicks;
	}

	private void GoOnWithPulses(long now)
	{
		if (_Pulse == Pulse.On && !_HasNextPulse)
		{
			_Pulse = Pulse.None;
			return;
		}

		_HasNextPulse &= _Pulse == Pulse.On;
		_Pulse = _Pulse == Pulse.On ? Pulse.Break : Pulse.On;
		_PulseEnd = now + _PulseTicks;
	}

	private void EndPulses() => (_Pulse, _HasNextPulse) = (Pulse.None, false);

	/// <summary>
	/// Forgets what hasn't counted yet, so that nothing comes of it after a pause. What is on because the button is held stays, for a button that
	/// still is afterwards.
	/// </summary>
	public void Pause()
	{
		_WasPressed = true;
		_Stage = (_Stage, _Kind) switch
		{
			// It is on already, and when the button is let go, that is no tap.
			(Stage.First, PressKind.ToggledOrHeld) => Stage.Long,
			(Stage.Long or Stage.Second, _) => _Stage,
			_ => Stage.None,
		};
		EndPulses();
	}

	/// <summary>Goes on where the same one was in the runtime that this one takes the place of. It keeps its times.</summary>
	public void ContinueFrom(RuntimePress old)
	{
		_Stage = old._Stage;
		_Pulse = old._Pulse;
		_HasNextPulse = old._HasNextPulse;
		_WasPressed = old._WasPressed;
		_PressedAt = old._PressedAt;
		_PulseEnd = old._PulseEnd;
		_DownTicks = old._DownTicks;
		_SecondTicks = old._SecondTicks;
		_PulseTicks = old._PulseTicks;
		IsSwitchedOn = old.IsSwitchedOn;
	}
}
