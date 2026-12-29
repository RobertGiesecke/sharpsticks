namespace SharpSticks.OutputAbstractions;

// A runtime that takes the place of another one, such as the next state of a profile that is edited while it is watched.
public sealed partial class Runtime<TInputDevice, TOutputDevice> : IHandoverRuntime
{
	public void TakeOverFrom(IHandoverRuntime previous)
	{
		var old = (Runtime<TInputDevice, TOutputDevice>)previous;
		((ITraceableRuntime)this).ContinueFrom(old);

		// What is paused stays paused: the old one has let everything go, and a frame in between would press it all
		// for a moment. Only where this one's own conditions end the pause again.
		if (old.IsPaused && (_PauseWhen is not null || _PauseUnless is not null))
		{
			Pause();
			return;
		}

		// With one synthesizer for both, what the old one holds stays down until this one has said what it presses.
		var sharesHeldInputs = _HeldInputs is not null && ReferenceEquals(_HeldInputs, old._HeldInputs);
		if (sharesHeldInputs)
		{
			_HeldInputs!.BeginHandover();
		}
		else
		{
			old._HeldInputs?.ReleaseAll();
		}

		ProcessFrame();

		// A new runtime only writes a button when it changes, and all of its buttons start as released. So what the
		// old one held and this one doesn't press would stay down for good.
		foreach (var (target, index) in old._OutputStateIndexByTarget)
		{
			if (old._OutputButtonStates[index.Value].LastApplied
			    && !(_OutputStateIndexByTarget.TryGetValue(target, out var mine) && _OutputButtonStates[mine.Value].LastApplied))
			{
				old._Sinks[index.Value].SetButtonState(false);
			}
		}

		if (sharesHeldInputs)
		{
			_HeldInputs!.EndHandover();
		}

		_InputSynthesizer?.Flush();
	}

	public void ReleaseHeldInputs() => _HeldInputs?.ReleaseAll();

	public void ReleaseOutputs()
	{
		_HeldInputs?.ReleaseAll();
		foreach (var device in _OutputDevices)
		{
			device.Release();
		}
	}

	public void ReclaimOutputs()
	{
		for (var index = 0; index < _OutputDevices.Length; index++)
		{
			try
			{
				_OutputDevices[index].Reclaim();
			}
			catch
			{
				// All or none: with a part of them, the profile would half work.
				for (var claimed = 0; claimed < index; claimed++)
				{
					_OutputDevices[claimed].Release();
				}

				throw;
			}
		}

		// Whoever had the devices may have changed anything, and the keys were released: every button is written again.
		foreach (ref var state in _OutputButtonStates.AsSpan())
		{
			state.LastApplied = false;
		}
	}

	/// <summary>A virtual stick of the mouse stays where it was, if the new runtime reads the mouse in the same way.</summary>
	private void ContinueMouseSticks(Runtime<TInputDevice, TOutputDevice> old)
	{
		for (var index = 0; index < _MouseAxisSlots.Length; index++)
		{
			if (_MouseAxisSlots[index].Mode != MouseAxisMode.VirtualStick)
			{
				continue;
			}

			var at = old._MouseAxisSources.IndexOf(_MouseAxisSources[index]);
			if (at >= 0)
			{
				_MouseAxisSlots[index].Position = old._MouseAxisSlots[at].Position;
			}
		}
	}

	/// <summary>See <see cref="IContinuedRuntimeModifier"/>.</summary>
	private void ContinueModifiers(Runtime<TInputDevice, TOutputDevice> old)
	{
		foreach (var route in _AxisRoutes)
		{
			if (route.RuntimeModifier is not IContinuedRuntimeModifier { ContinuationKey: { } key } modifier)
			{
				continue;
			}

			foreach (var oldRoute in old._AxisRoutes)
			{
				if (oldRoute.RuntimeModifier is IContinuedRuntimeModifier before && before.ContinuationKey == key)
				{
					modifier.ContinueFrom(before);
					break;
				}
			}
		}
	}

	void ITraceableRuntime.ContinueFrom(ITraceableRuntime previous)
	{
		var old = (Runtime<TInputDevice, TOutputDevice>)previous;
		if (_HasActivatedInitialLayer || !old._HasActivatedInitialLayer)
		{
			return;
		}

		// The layers were entered long ago, so their hooks don't run again. One of them could choose another layer.
		_HasActivatedInitialLayer = true;
		_CycledLayerId = Find(old._CycledLayerId) ?? 0;
		_CycledLayerCause = old._CycledLayerCause;
		var active = Find(old._ActiveLayerId) ?? _CycledLayerId;
		if (active != _ActiveLayerId)
		{
			SwitchTo(active);
		}

		ContinueStates(old);
		ContinueMouseSticks(old);
		ContinueModifiers(old);
		IgnoreHeldButtons();

		if (old._Macros is { } oldMacros)
		{
			_Macros?.TakeTriggers(oldMacros);
		}

		int? Find(int oldLayerId)
		{
			var name = old._LayerTable.LayerIds.First(layer => layer.Value == oldLayerId).Key;
			return _LayerTable.LayerIds.TryGetValue(name, out var layerId) ? layerId : null;
		}
	}
}
