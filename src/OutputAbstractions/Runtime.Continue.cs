namespace SharpSticks.OutputAbstractions;

// A runtime that takes the place of another one, such as the next state of a profile that is edited while it is watched.
public sealed partial class Runtime<TInputDevice, TOutputDevice> : IHandoverRuntime
{
	public void TakeOverFrom(IHandoverRuntime previous)
	{
		var old = (Runtime<TInputDevice, TOutputDevice>)previous;
		((ITraceableRuntime)this).ContinueFrom(old);
		old.EndSend();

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

		// Two outputs of an extension can be the same thing with other settings, such as a light with a new color: the old
		// one has to let go before the new one presses.
		_ExtensionOutputs?.HoldBack();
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

		// The sinks above only tell the old hats, which write nothing anymore.
		LetGoOfHatsOf(old);
		old.ReleaseValuesFor(this);
		old._ExtensionOutputs?.HandOver();
		_ExtensionOutputs?.Write();

		if (sharesHeldInputs)
		{
			_HeldInputs!.EndHandover();
		}

		_InputSynthesizer?.Flush();
	}

	public void ReleaseHeldInputs()
	{
		EndTest(isLast: false);
		EndSend();
		_ExtensionOutputs?.ReleaseAll();
		_HeldInputs?.ReleaseAll();
	}

	public void ReleaseOutputs()
	{
		ReleaseHeldInputs();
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

		ClearHats();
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
		// Whoever goes on from here knows nothing of it.
		InterruptSend();
		var toggles = ImmutableDictionary.CreateBuilder<string, bool>(StringComparer.Ordinal);
		var mouseSticks = ImmutableDictionary.CreateBuilder<string, double>(StringComparer.Ordinal);
		foreach (var (name, toggle) in names?.Toggles ?? ImmutableDictionary<string, ToggleState>.Empty)
		{
			if (FindToggle(toggle) is >= 0 and var index)
			{
				toggles[name] = _ComputedSlots[index].IsOn;
			}
		}

		foreach (var (name, press) in names?.Presses ?? ImmutableDictionary<string, PressState>.Empty)
		{
			if (press.Kind == PressKind.ToggledOrHeld && FindPress(this, press) is { } counted)
			{
				toggles[name] = counted.IsSwitchedOn;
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

		foreach (var output in _SmoothedOutputs ?? [])
		{
			if (output.Filter.HasStarted)
			{
				positions[NameOfSmoothed(output)] = output.Filter.Value;
			}

			if (output.Start is { IsHeld: true } start)
			{
				positions[NameOfStart(output)] = start.Position;
			}
		}

		foreach (var axis in MovedAxes)
		{
			if (axis.Axis.Id is { } id)
			{
				positions[NameOfMoved(id)] = axis.Position;
			}
		}

		foreach (var axis in _MacroAxes ?? [])
		{
			if (axis.IsHeld)
			{
				positions[NameOfMacroAxis(axis)] = axis.Position;
			}
		}

		var layerNames = ((ITraceableRuntime)this).LayerNames;
		return new()
		{
			Layers = _HasActivatedInitialLayer ? [.._LayerTable.Ancestries[_CycledLayerId].Select(layerId => layerNames[layerId])] : [],
			LayerBefore = _LayerBefore >= 0 ? layerNames[_LayerBefore] : null,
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
			HeldHats = HeldHats,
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

		foreach (var (name, press) in names?.Presses ?? ImmutableDictionary<string, PressState>.Empty)
		{
			if (press.Kind == PressKind.ToggledOrHeld && handover.Toggles.TryGetValue(name, out var isOn) && FindPress(this, press) is { } counted)
			{
				counted.IsSwitchedOn = isOn;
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

			_LayerBefore = handover.LayerBefore is { } before && _LayerTable.LayerIds.TryGetValue(before, out var beforeId) ? beforeId : -1;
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

		foreach (var output in _SmoothedOutputs ?? [])
		{
			// If somebody else had the outputs since, nobody knows where they are now.
			if (!handover.OutputsWereShared && handover.Positions.TryGetValue(NameOfSmoothed(output), out var position))
			{
				output.Put(position);
			}

			if (!handover.Positions.ContainsKey(NameOfStart(output)))
			{
				output.Start?.End();
			}
		}

		if (!handover.OutputsWereShared)
		{
			_StartsWithoutRoute = null;
		}

		foreach (var axis in MovedAxes)
		{
			if (axis.Axis.Id is { } id && handover.Positions.TryGetValue(NameOfMoved(id), out var position))
			{
				axis.PutTo(position);
			}
		}

		foreach (var axis in _MacroAxes ?? [])
		{
			if (handover.Positions.TryGetValue(NameOfMacroAxis(axis), out var position))
			{
				axis.HoldAt(position);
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

			LetGoOfHats(handover.HeldHats);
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

		LetGoOfHats(handover.HeldHats);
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

	/// <summary>A route with a modifier, for finding it again in the runtime that takes the place of this one.</summary>
	/// <param name="InactiveSince">Negative if it never worked.</param>
	private readonly record struct ModifiedRoute(
		int LayerId, IAxisSource Source, object Target, IAxisModifier? Modifier, IRuntimeAxisModifier? Runtime, bool IsActive, long InactiveSince)
	{
		/// <summary>See <see cref="ISharingRuntimeModifier"/>. Null for all others.</summary>
		public object? SharedState => (Runtime as ISharingRuntimeModifier)?.SharedState;
	}

	private PooledList<ModifiedRoute> ModifiedAxisRoutes() => _AxisRoutes.Select((route, index) => new ModifiedRoute(
		_LayerTable.AxisLayers[index], route.Source, (route.OutputDevice.DeviceId, route.OutputAxis), route.Modifier, route.RuntimeModifier,
		_ActiveSelection.Axes[index], _AxisInactiveSince[index])).ToPooledList();

	private PooledList<ModifiedRoute> ModifiedMouseRoutes() => _MouseAxisRoutes.Select((route, index) => new ModifiedRoute(
		_LayerTable.MouseLayers[index], route.Source, route.Direction, route.Modifier, route.RuntimeModifier,
		_ActiveSelection.Mouse[index], _MouseInactiveSince[index])).ToPooledList();

	private PooledList<ModifiedRoute> ModifiedScrollRoutes() => _ScrollAxisRoutes.Select((route, index) => new ModifiedRoute(
		_LayerTable.ScrollLayers[index], route.Source, (route.Axis, route.Unit), route.Modifier, route.RuntimeModifier,
		_ActiveSelection.Scroll[index], _ScrollInactiveSince[index])).ToPooledList();

	/// <summary>
	/// What modifiers hold goes along, so that an output doesn't jump because a setting has changed. Only where the route
	/// is still the same one: its layer, input and output, and the kinds of its modifiers in their order.
	/// </summary>
	private void ContinueModifierStates(Runtime<TInputDevice, TOutputDevice> old)
	{
		using var axes = ModifiedAxisRoutes();
		using var oldAxes = old.ModifiedAxisRoutes();
		TakeModifierStates(old, axes, oldAxes, _AxisInactiveSince);
		using var mouse = ModifiedMouseRoutes();
		using var oldMouse = old.ModifiedMouseRoutes();
		TakeModifierStates(old, mouse, oldMouse, _MouseInactiveSince);
		using var scroll = ModifiedScrollRoutes();
		using var oldScroll = old.ModifiedScrollRoutes();
		TakeModifierStates(old, scroll, oldScroll, _ScrollInactiveSince);
	}

	private void TakeModifierStates(Runtime<TInputDevice, TOutputDevice> old, PooledList<ModifiedRoute> routes, PooledList<ModifiedRoute> oldRoutes,
		long[] inactiveSince)
	{
		var now = _Time.GetTimestamp();
		using var taken = new PooledSet<object>();
		for (var index = 0; index < routes.Count; index++)
		{
			var route = routes[index];
			if (route.Runtime is not IHandsOverState modifier)
			{
				continue;
			}

			foreach (var before in oldRoutes)
			{
				if (before.Runtime is null || !IsSameRoute(route, before))
				{
					continue;
				}

				// The time in which the old one stood still counts as little as it would have there.
				var since = StoodStillSince(before);
				if (!route.IsActive)
				{
					inactiveSince[index] = since;
				}

				var isActive = route.IsActive;
				if (route.SharedState is { } shared)
				{
					if (!taken.Add(shared))
					{
						break;
					}

					// One state for several routes stands still while none of them works.
					isActive = routes.Any(other => other.IsActive && ReferenceEquals(other.SharedState, shared));
					var oldShared = before.SharedState;
					since = oldRoutes.Where(other => ReferenceEquals(other.SharedState, oldShared)).Max(StoodStillSince);
				}

				modifier.TakeStateOf(before.Runtime);
				if (isActive)
				{
					Resume(route.Runtime, since, now);
				}

				break;
			}
		}

		// Now, if it works.
		long StoodStillSince(ModifiedRoute before) => !before.IsActive ? before.InactiveSince : old.IsPaused ? old._PausedSince : now;

		bool IsSameRoute(in ModifiedRoute route, in ModifiedRoute before) =>
			// The main layer is the main layer, whatever it is called.
			(before.LayerId == 0 ? 0 : FindLayer(old, before.LayerId)) == route.LayerId
			&& before.Target.Equals(route.Target)
			&& ModifierHandover.IsSameInput(route.Source, before.Source)
			&& ModifierHandover.AreSameKinds(route.Modifier, before.Modifier);
	}

	/// <returns>The layer of this runtime with the same name, or null.</returns>
	private int? FindLayer(Runtime<TInputDevice, TOutputDevice> old, int oldLayerId)
	{
		var name = old._LayerTable.LayerIds.First(layer => layer.Value == oldLayerId).Key;
		return _LayerTable.LayerIds.TryGetValue(name, out var layerId) ? layerId : null;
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
		_LayerBefore = old._LayerBefore >= 0 ? Find(old._LayerBefore) ?? -1 : -1;
		var active = Find(old._ActiveLayerId) ?? _CycledLayerId;
		if (active != _ActiveLayerId)
		{
			SwitchTo(active);
		}

		ContinueStates(old);
		ContinueMouseSticks(old);
		ContinueMovedAxes(old);
		ContinueZoneSides(old);
		ContinueModifiers(old);
		ContinueModifierStates(old);
		ContinueSmoothed(old);
		ContinueMacroAxes(old);
		IgnoreHeldButtons();

		if (old._Macros is { } oldMacros)
		{
			_Macros?.TakeTriggers(oldMacros, old._ActiveSelection.Macros, _ActiveSelection.Macros);
		}

		int? Find(int oldLayerId) => FindLayer(old, oldLayerId);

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
