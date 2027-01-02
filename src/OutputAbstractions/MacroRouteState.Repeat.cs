namespace SharpSticks.OutputAbstractions;

// What the steps of a press do beside running once: repeating, the parts of a chain, and keeping the other macros waiting.
internal sealed partial class MacroRouteState
{
	/// <summary>The steps of the press, split where the macro waits for the next one. At least one part, which can be empty.</summary>
	private readonly ImmutableArray<IRuntimeMacroAction>[] _Parts;

	/// <summary>By part: how long after the one before it a press still counts for it. Negative: forever.</summary>
	private readonly long[] _StartOverTicks;

	private readonly MacroRepeat _Repeat;
	private readonly FollowedSettings<MacroTimes> _Times;

	/// <summary>The one that the next press runs.</summary>
	private int _Part;

	/// <summary>When the part before it was through.</summary>
	private long _PartEndedAt;

	/// <summary>A press has begun and isn't through yet, with everything that it repeats.</summary>
	private bool _IsPressing;

	/// <summary>The steps of that press.</summary>
	private ImmutableArray<IRuntimeMacroAction> _Pressing = [];

	/// <summary>How many times more, only for <see cref="MacroRepeatKind.Times"/>.</summary>
	private int _TimesLeft;

	/// <summary>The pause of this press. It was taken when the press began, so a change in the meantime doesn't reach it.</summary>
	private long _PauseTicks;

	/// <summary>The steps start again at this time. Null while they run.</summary>
	private long? _RepeatsAt;

	/// <summary>Only for <see cref="MacroRepeatKind.UntilPressedAgain"/>: it was switched on, and not off again.</summary>
	private bool _IsOn;

	/// <summary>Steps run, or come again after a pause.</summary>
	private bool IsBusy => Running is not null || _RepeatsAt is not null;

	/// <summary>The button of the press that runs is up again.</summary>
	private bool _IsLetGo;

	/// <summary>A step of the press that runs waits until the button is let go.</summary>
	private bool _WaitsForRelease;

	/// <summary>Letting go means something to the steps that run.</summary>
	private bool NeedsRelease => _WaitsForRelease || _Repeat.Kind == MacroRepeatKind.WhileHeld;

	private bool KeepsOthersWaiting => Route is { OthersWait: true };

	private ImmutableArray<IRuntimeMacroAction>[] CreateParts(ImmutableArray<IMacroAction> actions, out long[] startOverTicks)
	{
		if (Route is null || actions.IsDefaultOrEmpty || !actions.Any(static action => action is Macros.NextPressAction))
		{
			startOverTicks = [-1];
			return [CreateRuntimeActions(actions, isPress: Route is not null)];
		}

		var parts = new List<ImmutableArray<IRuntimeMacroAction>>();
		var ticks = new List<long> { -1 };
		var start = 0;
		for (var index = 0; index < actions.Length; index++)
		{
			if (actions[index] is not Macros.NextPressAction next)
			{
				continue;
			}

			parts.Add(CreateRuntimeActions(actions[start..index], isPress: true));
			ticks.Add(next.StartOverAfter is { } after ? (long)(after.TotalSeconds * _Frequency) : -1);
			start = index + 1;
		}

		parts.Add(CreateRuntimeActions(actions[start..], isPress: true));
		startOverTicks = [..ticks];
		return [..parts];
	}

	/// <summary>A press has its turn.</summary>
	/// <returns>Whether it has steps.</returns>
	private bool BeginPress(long now)
	{
		if (_Parts.Length > 1 && _StartOverTicks[_Part] is >= 0 and var ticks && now - _PartEndedAt > ticks)
		{
			_Part = 0;
		}

		_Pressing = _Parts[_Part];
		_Part = (_Part + 1) % _Parts.Length;
		_PartEndedAt = now;
		if (_Pressing.IsEmpty)
		{
			return false;
		}

		_IsPressing = true;
		// What waits first is always its own release.
		_IsLetGo = Pending.Count > 0 || !WasPressedLastFrame;
		_WaitsForRelease = false;
		foreach (var step in _Pressing)
		{
			_WaitsForRelease |= step is ReleaseWait;
		}

		if (_Repeat.IsMoreThanOnce)
		{
			_TimesLeft = _Repeat.Count - 1;
			// Without a frame in between, steps without a wait would never come to an end.
			_PauseTicks = Math.Max((long)((_Repeat.PauseMs ?? _Times.Current.PauseMs) * _Frequency / 1000.0), _Engine.NextFrameTicks);
		}

		if (KeepsOthersWaiting)
		{
			_Engine.Exclusive = this;
		}

		return true;
	}

	/// <summary>The steps of a press are through once.</summary>
	private void FinishPass(long now)
	{
		if (!GoesOn())
		{
			EndPress(now);
			return;
		}

		_RepeatsAt = now + _PauseTicks;
	}

	private bool GoesOn() => _Repeat.Kind switch
	{
		MacroRepeatKind.Times => _TimesLeft > 0,
		// While its steps run, what waits first is always its own release.
		MacroRepeatKind.WhileHeld => Pending.Count == 0,
		MacroRepeatKind.UntilPressedAgain => _IsOn,
		_ => false,
	};

	private void EndPress(long now)
	{
		_IsPressing = false;
		_RepeatsAt = null;
		_PartEndedAt = now;
		if (_Repeat.Kind == MacroRepeatKind.UntilPressedAgain)
		{
			// The button went up long ago. Letting go is the end of the repeating here.
			Pending.Enqueue(TriggerKind.OnRelease);
		}
	}

	/// <summary>For a press in <see cref="MacroReentry.DropIfBusy"/>.</summary>
	private void DropIfBusy(TriggerKind kind)
	{
		if (kind is TriggerKind.OnPress)
		{
			if (!IsBusy && Pending.Count == 0)
			{
				_DropsRelease = false;
				Pending.Enqueue(kind);
				return;
			}

			// The release of one that is dropped while steps run counts all the same once they are through, as it always has. But one that repeats
			// while it is held or waits for the release has its own one, and so has one that waits for another macro.
			_DropsRelease = !IsBusy || NeedsRelease;
			return;
		}

		if (_DropsRelease)
		{
			_DropsRelease = false;
			return;
		}

		if (!IsBusy || NeedsRelease)
		{
			Pending.Enqueue(kind);
		}
	}

	/// <summary>For a press in <see cref="MacroReentry.CancelAndRestart"/>.</summary>
	private void CancelAndRestart(TriggerKind kind)
	{
		// The release must not take away the press before it while that waits for another macro. And one that repeats a number of times would
		// never get through them if letting go of the button ended it, nor would one that waits for just that get to the steps after it.
		if (kind is TriggerKind.OnRelease && (!IsBusy && Pending.Count > 0 || _IsPressing && (_WaitsForRelease || _Repeat is { Kind: MacroRepeatKind.Times, Count: > 1 })))
		{
			Pending.Enqueue(kind);
			return;
		}

		StopSteps();
		Pending.Clear();
		Pending.Enqueue(kind);
	}

	/// <summary>For every press in <see cref="MacroRepeatKind.UntilPressedAgain"/>. Letting go of the button says nothing there.</summary>
	private void SwitchOnOrOff()
	{
		_IsOn = !_IsOn;
		if (_IsOn)
		{
			// One that was still on its last time just goes on.
			if (!_IsPressing)
			{
				Pending.Enqueue(TriggerKind.OnPress);
			}

			return;
		}

		if (_IsPressing)
		{
			if (Route!.Reentry == MacroReentry.CancelAndRestart)
			{
				StopSteps();
				Pending.Enqueue(TriggerKind.OnRelease);
			}
		}
		else if (Pending.Count > 0)
		{
			// It has never begun.
			Pending.Clear();
		}
		else
		{
			// A part of a chain without steps.
			Pending.Enqueue(TriggerKind.OnRelease);
		}
	}

	/// <summary>In the middle of them, and lets go of what they hold.</summary>
	private void StopSteps()
	{
		if (!IsBusy)
		{
			return;
		}

		if (_IsPressing)
		{
			_PartEndedAt = _Engine.Now;
		}

		_IsPressing = false;
		_RepeatsAt = null;
		_Engine.LetGo(this);
		if (Running is not null)
		{
			_Engine.ReturnSession(Running);
			Running = null;
		}
	}

	/// <summary>It goes on where the one in the runtime before this one was.</summary>
	/// <param name="previous">With the same button.</param>
	/// <param name="works">Both belong to modes that are active.</param>
	public void ContinueFrom(MacroRouteState previous, bool works)
	{
		if (previous._Parts.Length == _Parts.Length)
		{
			_Part = previous._Part;
			_PartEndedAt = previous._PartEndedAt;
		}

		if (!works || !previous._IsPressing || previous._Repeat.Kind != _Repeat.Kind || !previous.GoesOn()
		    || _Repeat.Kind is not (MacroRepeatKind.WhileHeld or MacroRepeatKind.UntilPressedAgain))
		{
			return;
		}

		// The same part again, from its first step.
		_Part = (_Part + _Parts.Length - 1) % _Parts.Length;
		_PartEndedAt = _Engine.Now;
		_IsOn = previous._IsOn;
		_WaitingPresses++;
		Pending.Enqueue(TriggerKind.OnPress);
	}

	/// <summary>Whether it is the same macro as far as one can tell: its steps are made anew with every change.</summary>
	public bool IsLike(MacroRouteState other) => Equals(Route!.Binding, other.Route!.Binding) && _Parts.Length == other._Parts.Length && _Repeat.Kind == other._Repeat.Kind;

	/// <summary>The step for <see cref="Macros.WaitForRelease"/>. It needs no frame of its own: the release brings one.</summary>
	internal sealed class ReleaseWait(MacroRouteState macro) : IRuntimeMacroAction
	{
		public MacroStatus Step(MacroContext ctx) => macro._IsLetGo ? MacroStatus.Done : MacroStatus.RunAgainNextFrame;
	}
}