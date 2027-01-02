namespace SharpSticks.OutputAbstractions;

// Pausing: everything is let go without doing anything, and the layer stays. A runtime that is never paused
// pays nothing for it: ProcessFrame doesn't know about it, and Run chooses its loop once.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>How often a paused loop looks at a condition that can't wake it.</summary>
	private const int PausePollMs = 50;

	private IRuntimeCondition? _PauseWhen;
	private IRuntimeCondition? _PauseUnless;
	private long _PauseDelayTicks;
	private long _PausedSince;

	/// <summary>By place in <see cref="LayerRoutingTable.AxisOutputs"/>. Null where the axis goes to what a neutral input gives.</summary>
	private BlockedAxisOutput?[] _WhilePaused = [];

	public bool IsPaused { get; private set; }

	/// <summary>Called once by the builder, before the first frame.</summary>
	/// <exception cref="NotSupportedException">The platform can't tell whether a condition holds.</exception>
	internal void UsePause(IConditionSource? when, IConditionSource? unless, TimeSpan delay, ImmutableArray<PausedAxisOutput> whilePaused)
	{
		if (!whilePaused.IsDefaultOrEmpty)
		{
			var outputs = _LayerTable.AxisOutputs;
			_WhilePaused = new BlockedAxisOutput?[outputs.Length];
			for (var place = 0; place < outputs.Length; place++)
			{
				var route = _AxisRoutes[outputs[place]];
				foreach (var paused in whilePaused)
				{
					if (paused.Output.OutputDeviceId == route.OutputDevice.DeviceId && paused.Output.Axis == route.OutputAxis)
					{
						_WhilePaused[place] = paused.Position;
					}
				}
			}
		}

		foreach (var axis in _MacroAxes ?? [])
		{
			foreach (var paused in whilePaused.IsDefault ? [] : whilePaused)
			{
				if (paused.Output.OutputDeviceId == axis.Device.DeviceId && paused.Output.Axis == axis.Axis)
				{
					axis.WhilePaused = paused.Position;
				}
			}
		}

		_PauseDelayTicks = (long)(delay.TotalSeconds * _Time.Frequency);
		if (when is null && unless is null)
		{
			return;
		}

		// Programs wake the loop through the one event that all of its conditions share: a wait takes only 64 handles.
		var hostInput = _HostInput is null ? null : new SharedConditionHostInput(_HostInput, _ConditionChanged ??= new(false));
		_PauseWhen = when?.OpenCondition(hostInput);
		_PauseUnless = unless?.OpenCondition(hostInput);
	}

	private bool IsPauseWanted => _PauseWhen?.IsActive == true || _PauseUnless?.IsActive == false;

	/// <summary>
	/// Lets everything go, without anything happening because of it: macros end without their release part, keys,
	/// mouse buttons and output buttons go up, and each output axis goes to what its route gives for a neutral input,
	/// or to what was set for it. The layer stays. Until <see cref="Resume(DebugLogger?)"/>, don't call <see cref="ProcessFrame"/>.
	/// </summary>
	public void Pause()
	{
		if (IsPaused)
		{
			return;
		}

		var heldSince = InterruptSend();
		IsPaused = true;
		_PausedSince = heldSince ?? _Time.GetTimestamp();
		_Macros?.CancelAll();
		// Those of the button that pauses are the first ones, and go on.
		foreach (var press in _Presses.AsSpan(_PauseButton?.Slots.Presses.Length ?? 0))
		{
			press.Pause();
		}

		// Only at the sinks. Who presses what stays counted, so that a button that is still held is down again afterwards.
		var states = _OutputButtonStates;
		for (var index = 0; index < states.Length; index++)
		{
			if (states[index].LastApplied)
			{
				states[index].LastApplied = false;
				_Sinks[index].SetButtonState(false);
			}
		}

		WriteHats();
		ReleaseValues();
		StopMouseMoves();
		PauseAxisOutputs();
		_InputSynthesizer?.Flush();
	}

	private void PauseAxisOutputs()
	{
		PauseMacroAxes();
		var outputs = _LayerTable.AxisOutputs;
		for (var place = 0; place < outputs.Length; place++)
		{
			var state = _ActiveSelection.Outputs[place];
			var target = _AxisRoutes[outputs[place]];
			if (target.OutputDevice.IsReleased)
			{
				// Whoever has it now says where its axes are.
				continue;
			}

			if (place < _WhilePaused.Length && _WhilePaused[place] is { } chosen)
			{
				// An axis that a block keeps where it was has no value to come back to.
				if (!chosen.IsKept && (state.Route >= 0 || !state.Rest.IsKept))
				{
					WriteAtOnce(target, chosen.Position);
				}

				continue;
			}

			if (target.Smoothed?.Start is { IsHeld: true } start)
			{
				WriteAtOnce(target, start.Position);
				continue;
			}

			if (state.Route < 0)
			{
				continue;
			}

			var route = _AxisRoutes[state.Route];
			var neutral = route.Offset;
			if (route.RuntimeModifier is { } modifier)
			{
				// Only asked: the time it stands still must not pass for it, and its state belongs to the real input. A tiny step beside the
				// neutral value, because a smoothed route tells for its last value where it is on its way, and this is to be the end of it.
				neutral = modifier.Apply(Math.BitIncrement(neutral), _Frame, ApplyMode.Peek);
			}

			WriteAtOnce(route, neutral);
		}
	}

	/// <summary>
	/// Goes on after <see cref="Pause"/> with one frame: positions are read fresh, the time in between didn't pass for
	/// the modifiers, layer holds follow the buttons as they are now, and a button that is down is no new press.
	/// </summary>
	public void Resume(DebugLogger? debugLogger = null)
	{
		if (!IsPaused)
		{
			return;
		}

		IsPaused = false;
		GoOnSince(_PausedSince);
		RestAxisOutputsAfterPause();
		ProcessFrame(debugLogger);
	}

	/// <summary>
	/// No frame has run for a while. That time didn't pass for the modifiers, and a button that was pressed in the meantime is no new press.
	/// </summary>
	private void GoOnSince(long since)
	{
		var now = _Time.GetTimestamp();
		var active = _ActiveSelection;
		for (var index = 0; index < _AxisRoutes.Length; index++)
		{
			if (active.Axes[index] && !IsSharedWithAnEarlierOne(index, active.Axes))
			{
				Resume(_AxisRoutes[index].RuntimeModifier, since, now);
			}
		}

		for (var index = 0; index < _MouseAxisRoutes.Length; index++)
		{
			if (active.Mouse[index])
			{
				Resume(_MouseAxisRoutes[index].RuntimeModifier, since, now);
			}
		}

		for (var index = 0; index < _ScrollAxisRoutes.Length; index++)
		{
			if (active.Scroll[index])
			{
				Resume(_ScrollAxisRoutes[index].RuntimeModifier, since, now);
			}
		}

		foreach (ref readonly var slot in _ComputedSlots.AsSpan(LiveWhilePaused))
		{
			if (slot.Custom is ISuspendableRuntimeModifier computed)
			{
				computed.SkipInactiveTime(now - since);
			}
		}

		_SmoothedAt = now;
		_MouseMovedAt = now;
		foreach (var axis in _MacroAxes ?? [])
		{
			axis.Skip(now - since);
		}

		// The mouse has moved for somebody else in the meantime.
		_HasLastMouseState = false;
		_MouseMoveHasLast = false;
		_ScrollHasLast = false;

		// Before the states read their buttons: a toggle would take one that was pressed in the meantime for a new press.
		IgnoreHeldButtons();
		ReadInputs();
		ResolveSources();
		var frame = _Frame;
		foreach (var cycle in _LayerCycles)
		{
			cycle.WasPressed = frame.IsButtonPressed(cycle.Source);
		}

		_Macros?.TakeTriggers(frame);
	}

	/// <summary>Whether a route before this one works with the same state, which has skipped the time already then.</summary>
	private bool IsSharedWithAnEarlierOne(int index, ImmutableArray<bool> active)
	{
		if (_AxisRoutes[index].RuntimeModifier is not ISharingRuntimeModifier { SharedState: var shared })
		{
			return false;
		}

		for (var other = 0; other < index; other++)
		{
			if (active[other] && Shares(other, shared))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>The axes that no route writes now go back to where their layer wants them.</summary>
	private void RestAxisOutputsAfterPause()
	{
		var outputs = _LayerTable.AxisOutputs;
		for (var place = 0; place < _WhilePaused.Length; place++)
		{
			var state = _ActiveSelection.Outputs[place];
			if (_WhilePaused[place] is { IsKept: false } && state is { Route: < 0, Rest.IsKept: false } && HeldAt(place) is null)
			{
				var target = _AxisRoutes[outputs[place]];
				Write(target, state.Rest.Position);
			}
		}
	}

	/// <summary>For a runtime that was built and can't be used: everything it has opened itself.</summary>
	internal void DisposeWithoutDevices()
	{
		IgnoreReporters();
		RuntimeBuilder.CloseAll(_OutsideSources);
		_Macros?.Dispose();
		DisposeCalls();
		_Mouse?.Dispose();
		_Keyboard?.Dispose();
		foreach (var slot in _ConditionSlots)
		{
			slot.Condition.Dispose();
		}

		_PauseWhen?.Dispose();
		_PauseUnless?.Dispose();
		using (_Connections)
		{
			_ExtensionOutputs?.Dispose();
		}
	}

	/// <summary>The loop of <see cref="Run"/> for a runtime with something that pauses it.</summary>
	/// <param name="waitHandles">Everything that wakes the loop. The last one ends it.</param>
	/// <param name="cancellationToken">Ends it.</param>
	/// <param name="debugLogger">For the frames.</param>
	private void RunPausing(WaitHandle[] waitHandles, CancellationToken cancellationToken, DebugLogger? debugLogger)
	{
		var cancelIndex = waitHandles.Length - 1;
		// The devices go on reporting while nobody reads them, so a paused loop must not wait for them.
		using var paused = new PooledList<WaitHandle>(3);
		var isWoken = true;
		foreach (var condition in (ReadOnlySpan<IRuntimeCondition?>)[_PauseWhen, _PauseUnless])
		{
			if (condition is null)
			{
				continue;
			}

			if (condition.Changed is not { } changed)
			{
				isWoken = false;
			}
			else if (!paused.Contains(changed))
			{
				paused.Add(changed);
			}
		}

		if (_PauseButton is { } first)
		{
			// A state that took over that it is on pauses before the first frame, which would move the outputs for a moment.
			ReadPauseButton(first);
		}

		paused.Add(waitHandles[cancelIndex]);
		var pausedHandles = paused.ToArray();
		long? wantedSince = null;
		while (true)
		{
			if (_IsStopWanted)
			{
				return;
			}

			if (_AreWaitHandlesStale)
			{
				// A device came or went in the last frame. While paused nobody waits for a device, so nothing changes there.
				waitHandles = TakeWaitHandles(cancellationToken);
				cancelIndex = waitHandles.Length - 1;
			}

			var isWanted = IsPauseWanted;
			if (IsPaused || !IsPauseButtonPressed)
			{
				// Everything is let go before anybody hears of a pause.
				TellPauseButton();
			}

			if (IsPaused)
			{
				if (!isWanted && !IsPauseButtonPressed)
				{
					Resume(debugLogger);
				}
				else if (_PauseButton is { } button)
				{
					// Its device has to be heard, and so are all others.
					if (WaitHandle.WaitAny(waitHandles, isWoken && !button.NeedsTime ? Timeout.Infinite : PausePollMs) == cancelIndex)
					{
						return;
					}

					ReadPauseButton(button);
				}
				else if (WaitHandle.WaitAny(pausedHandles, isWoken ? Timeout.Infinite : PausePollMs) == pausedHandles.Length - 1)
				{
					return;
				}

				continue;
			}

			if (IsPauseButtonPressed)
			{
				// Somebody has pressed it, so there is nothing to wait for.
				wantedSince = null;
				Pause();
				continue;
			}

			var timeout = ComputeWaitTimeoutMs();
			if (isWanted)
			{
				// Focus often leaves for a moment, for example when a notification opens.
				var now = _Time.GetTimestamp();
				wantedSince ??= now;
				var remaining = wantedSince.Value + _PauseDelayTicks - now;
				if (remaining <= 0)
				{
					wantedSince = null;
					Pause();
					continue;
				}

				timeout = Sooner(timeout, (int)Math.Min(int.MaxValue, (remaining * 1000 + _Time.Frequency - 1) / _Time.Frequency));
			}
			else
			{
				wantedSince = null;
				if (!isWoken)
				{
					timeout = Sooner(timeout, PausePollMs);
				}
			}

			if (WaitHandle.WaitAny(waitHandles, timeout) == cancelIndex)
			{
				return;
			}

			ProcessFrame(debugLogger);
		}

		static int Sooner(int timeout, int other) => timeout == Timeout.Infinite || other < timeout ? other : timeout;
	}
}
