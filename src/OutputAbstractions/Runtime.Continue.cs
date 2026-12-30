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

		if (old.IsPaused)
		{
			// Its macros have forgotten what was down, and more can have been pressed since.
			IgnoreHeldTriggers();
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

	public void ReleaseOutputs(IReadOnlySet<uint> deviceIds)
	{
		ThrowUnlessPaused();
		_HeldInputs?.ReleaseAll();
		foreach (var device in _OutputDevices)
		{
			if (deviceIds.Contains(device.DeviceId))
			{
				device.Release();
			}
		}
	}

	public void ReclaimOutputs(IReadOnlySet<uint> deviceIds)
	{
		using var claimed = new PooledList<TOutputDevice>(_OutputDevices.Length);
		Reclaim(deviceIds, claimed, isPaused: true);
		foreach (var device in claimed)
		{
			device.RestoreValues();
		}
	}

	public void ReclaimOutputsAndResume(IReadOnlySet<uint> deviceIds)
	{
		using var claimed = new PooledList<TOutputDevice>(_OutputDevices.Length);
		Reclaim(deviceIds, claimed, isPaused: false);
		Resume();
		foreach (var device in claimed)
		{
			device.RestoreValues();
		}
	}

	/// <summary>Takes devices back and writes those of their axes that no frame writes. Everything else is still as somebody else left it.</summary>
	/// <param name="deviceIds">Which ones.</param>
	/// <param name="claimed">Gets those that it didn't have.</param>
	/// <param name="isPaused">They get their values of the pause.</param>
	private void Reclaim(IReadOnlySet<uint> deviceIds, PooledList<TOutputDevice> claimed, bool isPaused)
	{
		ThrowUnlessPaused();
		try
		{
			foreach (var device in _OutputDevices)
			{
				if (device.IsReleased && deviceIds.Contains(device.DeviceId))
				{
					device.Reclaim();
					claimed.Add(device);
				}
			}

			if (claimed.Count > 0)
			{
				// The runtime may be a newer one than the one that gave them up, with other values for a pause.
				RestAxisOutputs(claimed, isPaused);
				if (isPaused)
				{
					PauseAxisOutputs();
				}
			}
		}
		catch
		{
			// All or none, as above. What it had kept stays its own.
			foreach (var device in claimed)
			{
				device.Release();
			}

			throw;
		}
	}

	private void ThrowUnlessPaused()
	{
		if (!IsPaused)
		{
			throw new InvalidOperationException("Only a paused runtime can give single outputs up or take them back.");
		}
	}

	private bool _KeepsLayer;

	public void KeepLayer()
	{
		_KeepsLayer = true;
		// Their buttons stay among the sources, so whoever watches still sees them. No frame asks what for.
		_LayerCycles = [];
		_LayerHolds = [];
	}

	public RuntimeHandover CaptureHandover(HandoverNames? names = null)
	{
		var toggles = ImmutableDictionary.CreateBuilder<string, bool>(StringComparer.Ordinal);
		var mouseSticks = ImmutableDictionary.CreateBuilder<string, double>(StringComparer.Ordinal);
		foreach (var (name, toggle) in names?.Toggles ?? ImmutableDictionary<string, ToggleState>.Empty)
		{
			if (FindToggle(toggle) is >= 0 and var index)
			{
				toggles[name] = _ComputedSlots[index].IsOn;
			}
		}

		foreach (var (name, stick) in names?.MouseSticks ?? ImmutableDictionary<string, MouseAxisBinding>.Empty)
		{
			if (PositionOf(stick) is { } position)
			{
				mouseSticks[name] = position;
			}
		}


		var positions = ImmutableDictionary.CreateBuilder<string, double>(StringComparer.Ordinal);
		foreach (var route in _AxisRoutes)
		{
			if (route.RuntimeModifier is IContinuedRuntimeModifier { ContinuationKey: { } key, ContinuationValue: { } value })
			{
				positions[key] = value;
			}
		}

		var layerNames = ((ITraceableRuntime)this).LayerNames;
		return new()
		{
			Layers = _HasActivatedInitialLayer ? [.._LayerTable.Ancestries[_CycledLayerId].Select(layerId => layerNames[layerId])] : [],
			Positions = positions.ToImmutable(),
			Toggles = toggles.ToImmutable(),
			MouseSticks = mouseSticks.ToImmutable(),
			IsPaused = IsPaused,
			HeldButtons =
			[
				..from state in _OutputStateIndexByTarget
				where state.Key is OutputButtonBinding && _OutputButtonStates[state.Value.Value].LastApplied
				let button = (OutputButtonBinding)state.Key
				select new HeldOutputButton(button.OutputDeviceId, button.ButtonNumber),
			],
		};
	}

	public void TakeOver(RuntimeHandover handover, HandoverNames? names = null)
	{
		// Before the frame below, and for a paused one too: it goes on with them later.
		foreach (var (name, toggle) in names?.Toggles ?? ImmutableDictionary<string, ToggleState>.Empty)
		{
			if (!handover.Toggles.TryGetValue(name, out var isOn))
			{
				continue;
			}

			// Its button may be down right now. That was a press for the other process already (a toggle starts so).
			// The inverted one is a state of its own that is switched along.
			for (var index = FindToggle(toggle); index >= 0; index = FindToggle(toggle, index + 1))
			{
				_ComputedSlots[index].IsOn = isOn;
			}
		}

		foreach (var (name, stick) in names?.MouseSticks ?? ImmutableDictionary<string, MouseAxisBinding>.Empty)
		{
			if (handover.MouseSticks.TryGetValue(name, out var position))
			{
				MoveMouseStick(stick, position);
			}
		}


		if (!_HasActivatedInitialLayer && !handover.Layers.IsDefaultOrEmpty)
		{
			// As in ContinueFrom: the layers were entered long ago, in the other process.
			_HasActivatedInitialLayer = true;
			_CycledLayerId = 0;
			for (var index = handover.Layers.Length - 1; index >= 0; index--)
			{
				if (_LayerTable.LayerIds.TryGetValue(handover.Layers[index], out var layerId))
				{
					_CycledLayerId = layerId;
					break;
				}
			}

			if (_CycledLayerId != _ActiveLayerId)
			{
				SwitchTo(_CycledLayerId);
			}

			IgnoreHeldButtons();
			IgnoreHeldTriggers();
		}

		foreach (var route in _AxisRoutes)
		{
			if (route.RuntimeModifier is IContinuedRuntimeModifier { ContinuationKey: { } key } modifier
			    && handover.Positions.TryGetValue(key, out var value))
			{
				modifier.Continue(value);
			}
		}

		// As in TakeOverFrom: what is paused stays paused, without a frame in between that presses everything for a moment. One that
		// is to go on does that at once, so that no axis goes to its value of the pause first.
		if (IsPauseWanted)
		{
			// The other one may have been running until the end, and left them down.
			foreach (var held in handover.HeldButtons)
			{
				if (_OutputDevicesById.TryGetValue(held.Device, out var device))
				{
					device.SetButtonState(held.Button, false);
				}
			}

			Pause();
			RestoreShared();
			return;
		}

		ProcessFrame();

		// The devices were opened as the other process left them, and a button is only written when it changes.
		foreach (var held in handover.HeldButtons)
		{
			var isStillHeld = _OutputStateIndexByTarget.TryGetValue(new OutputButtonBinding(held.Device, held.Button), out var mine)
			                  && _OutputButtonStates[mine.Value].LastApplied;
			if (!isStillHeld && _OutputDevicesById.TryGetValue(held.Device, out var device))
			{
				device.SetButtonState(held.Button, false);
			}
		}

		RestoreShared();
		_InputSynthesizer?.Flush();

		void RestoreShared()
		{
			if (!handover.OutputsWereShared)
			{
				return;
			}

			foreach (var device in _OutputDevices)
			{
				device.RestoreValues();
			}
		}
	}

	/// <returns>The place in <see cref="_ComputedSlots"/>, or -1. An unused state isn't found: nothing reads it.</returns>
	private int FindToggle(ToggleState toggle, int from = 0)
	{
		for (var index = from; index < _ComputedSlots.Length; index++)
		{
			if (_ComputedSources[index] is ToggleState mine && mine.Button.Equals(toggle.Button))
			{
				return index;
			}
		}

		return -1;
	}

	/// <summary>The virtual sticks that a computed button recenters.</summary>
	private IEnumerable<MouseStick> ComputedMouseSticks => _ComputedSlots.Select(static slot => slot.Axis).OfType<MouseStick>();

	/// <returns>The place in <see cref="_MouseAxisSlots"/>, or -1.</returns>
	private int FindMouseStick(MouseAxisBinding stick) =>
		stick.Mode == MouseAxisMode.VirtualStick ? _MouseAxisSources.IndexOf(stick) : -1;

	/// <returns>Null if nothing reads the mouse in this way.</returns>
	private double? PositionOf(MouseAxisBinding stick) => FindMouseStick(stick) is >= 0 and var index
		? _MouseAxisSlots[index].Position
		: ComputedMouseSticks.FirstOrDefault(other => other.Binding == stick)?.Position;

	/// <summary>Does nothing if nothing reads the mouse in this way.</summary>
	private void MoveMouseStick(MouseAxisBinding stick, double position)
	{
		position = Math.Clamp(position, -1.0, 1.0);
		if (FindMouseStick(stick) is >= 0 and var index)
		{
			_MouseAxisSlots[index].Position = position;
		}
		else if (ComputedMouseSticks.FirstOrDefault(other => other.Binding == stick) is { } computed)
		{
			computed.Position = position;
		}
	}

	/// <summary>A virtual stick of the mouse stays where it was, if the new runtime reads the mouse in the same way.</summary>
	private void ContinueMouseSticks(Runtime<TInputDevice, TOutputDevice> old)
	{
		foreach (var stick in _MouseAxisSources.Concat(ComputedMouseSticks.Select(static stick => stick.Binding)))
		{
			if (old.PositionOf(stick) is { } position)
			{
				MoveMouseStick(stick, position);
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
		if (old._KeepsLayer)
		{
			KeepLayer();
		}

		if (_HasActivatedInitialLayer || !old._HasActivatedInitialLayer)
		{
			return;
		}

		// The layers were entered long ago, so their hooks don't run again. One of them could choose another layer.
		_HasActivatedInitialLayer = true;
		// A chosen layer that is gone leaves its nearest layer below that is still there, down to the main one.
		_CycledLayerId = FindNearest(old._CycledLayerId);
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

		int FindNearest(int oldLayerId)
		{
			// From the main layer up to the layer itself.
			var ancestry = old._LayerTable.Ancestries[oldLayerId];
			for (var index = ancestry.Length - 1; index >= 0; index--)
			{
				if (Find(ancestry[index]) is { } layerId)
				{
					return layerId;
				}
			}

			return 0;
		}
	}
}
