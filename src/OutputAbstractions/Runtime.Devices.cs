using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

/// <summary>What a runtime does with a device that the profile names but that is not connected when it is built.</summary>
public enum MissingDevices
{
	/// <summary>Building fails.</summary>
	Throw,

	/// <summary>The runtime is built without it. Its inputs read as <see cref="LostDevices"/> says, until <c>SetDevice</c> gives it one.</summary>
	Unavailable,
}

/// <summary>What the inputs of a device read while it is not connected or can't be read.</summary>
public enum LostDevices
{
	/// <summary>
	/// As if everything on it had been let go: buttons are released and axes are at their neutral position
	/// (<see cref="AxisBinding.Neutral"/>). Routes, zones, levers and layer holds see that like any other position.
	/// The same goes for a single axis, button or hat that a connected device doesn't have.
	/// </summary>
	Neutral,

	/// <summary>Nothing: the outputs of its axes keep their last value, and it selects no layer, inverted or not.</summary>
	Unavailable,
}

public enum InputDeviceStatus
{
	/// <summary>The first frame with what the device reports has begun, after it was given to the runtime or could not be read.</summary>
	Connected,

	/// <summary>It could not be read. The runtime goes on trying.</summary>
	ReadFailed,

	/// <summary>The runtime has no device for it anymore.</summary>
	Missing,
}

// Devices that come and go while the runtime runs (library design, section 6b).
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	// Buttons that were down when their device came back. They count from the next press.
	private struct HeldButtons
	{
		/// <summary>Anything below is set. The only thing a frame looks at for a device that is simply there.</summary>
		public bool IsActive;

		/// <summary>The next state that is read says which buttons are held.</summary>
		public bool IsArmed;

		public ulong Low;
		public ulong High;

		/// <summary>All four bits of each hat that has been pushed since the device came back, as in <see cref="HatStates.Bits"/>.</summary>
		public ushort Hats;
	}

	/// <summary>Why a source has no value of its own.</summary>
	[Flags]
	private enum LossCause : byte
	{
		None = 0,
		Device = 1,

		/// <summary>An <see cref="IOutsideRuntimeSource"/> has no data.</summary>
		Outside = 2,
	}

	private readonly HeldButtons[] _Held;
	private readonly bool _LostIsNeutral;

	/// <summary>
	/// By source, as the values: whether it reads neutral only because its device or its data from outside is lost. A zone,
	/// an inverted button and every other state that is made from such a source is not pressed, because nobody put the device there.
	/// </summary>
	private readonly LossCause[] _AxisLost;

	private readonly LossCause[] _ButtonsLost;

	/// <summary>
	/// The frame has to go through <see cref="ResolveLost"/>: something was lost in the last one, or a device lacks what
	/// is read from it. So a setup whose devices have everything looks at nothing more than this.
	/// </summary>
	private bool _HadLost;

	/// <summary>By place in the slots of each kind: the device that is there now doesn't have it.</summary>
	private sealed record LackingControls(bool[] Axes, bool[] Buttons, bool[] Hats);

	/// <summary>Null while the connected devices have all that is read from them. Only found out anew when a device is set.</summary>
	private LackingControls? _Lacking;

	/// <param name="devices">By place in <see cref="_DeviceSlots"/>.</param>
	private LackingControls? FindLacking(TInputDevice?[] devices)
	{
		var lacking = new LackingControls(
			[.._JoystickAxisSlots.Select(slot => devices[slot.DeviceIndex]?.HasAxis(slot.Binding.Axis) == false)],
			[.._JoystickButtonSlots.Select(slot => devices[slot.DeviceIndex]?.HasButton(slot.ButtonNumber) == false)],
			[.._JoystickHatSlots.Select(slot => devices[slot.DeviceIndex]?.HasHat(HatStates.NumberOf(slot.Mask)) == false)]);
		return lacking.Axes.Contains(true) || lacking.Buttons.Contains(true) || lacking.Hats.Contains(true) ? lacking : null;
	}

	private void UseLacking(LackingControls? lacking)
	{
		_Lacking = lacking;
		// Once more after the last one has gone, to clear what it left.
		_HadLost |= lacking is not null;
	}

	/// <summary>In this frame a device is missing or could not be read.</summary>
	private bool _IsStateMissing;

	/// <summary>What each axis reads while it isn't there, by place in <see cref="_JoystickAxisSlots"/>.</summary>
	private readonly double[] _AxisNeutral;

	/// <summary>The states that are off because of a lost device, or still wait after it. See <c>AfterLoss</c>.</summary>
	private int _RecoveringStates;

	// Only while a device is lost or lacks something, and once more when all are back. The frame itself reads a lost
	// device as it always has, as unavailable, so that it costs nothing while all are there. This puts the neutral
	// values in their place. What a connected device doesn't have counts in the same way.
	[MethodImpl(MethodImplOptions.NoInlining)]
	private void ResolveLost()
	{
		var isNeutral = _LostIsNeutral;
		var cause = isNeutral ? LossCause.Device : LossCause.None;
		var anyLost = _IsStateMissing && isNeutral;
		var lacking = _Lacking;
		_HadLost = anyLost || lacking is not null;
		// The states that still wait write their own place again in this frame.
		_ButtonsLost.AsSpan().Clear();
		_AxisLost.AsSpan().Clear();
		if (!_HadLost)
		{
			return;
		}

		var states = _CurrentStates;
		var buttons = _JoystickButtonSlots;
		for (var index = 0; index < buttons.Length; index++)
		{
			ref readonly var slot = ref buttons[index];
			if (anyLost && !states[slot.DeviceIndex].HasValue || lacking is not null && lacking.Buttons[index])
			{
				LetGo(slot.Slot);
			}
		}

		var hats = _JoystickHatSlots;
		for (var index = 0; index < hats.Length; index++)
		{
			ref readonly var slot = ref hats[index];
			if (anyLost && !states[slot.DeviceIndex].HasValue || lacking is not null && lacking.Hats[index])
			{
				LetGo(slot.Slot);
			}
		}

		var axes = _JoystickAxisSlots;
		var neutral = _AxisNeutral;
		for (var index = 0; index < axes.Length; index++)
		{
			ref readonly var slot = ref axes[index];
			if (anyLost && !states[slot.DeviceIndex].HasValue || lacking is not null && lacking.Axes[index])
			{
				_AxisValues[slot.Slot] = isNeutral ? neutral[index] : 0.0;
				_AxisAvailable[slot.Slot] = isNeutral;
				_AxisLost[slot.Slot] = cause;
			}
		}

		return;

		void LetGo(int slot)
		{
			_ButtonsPressed[slot] = false;
			_ButtonsAvailable[slot] = isNeutral;
			_ButtonsLost[slot] = cause;
		}
	}

	/// <summary>
	/// A device that takes the place of another one, with everything that follows from it. Whoever sets the device works
	/// that out, so that the frame only has to take it over.
	/// </summary>
	private sealed class DeviceChange : IThreadPoolWorkItem
	{
		public required int DeviceIndex { get; init; }
		public required TInputDevice? Device { get; init; }

		/// <summary>The one before it. Closing it takes a moment, so that is done after the frame and somewhere else.</summary>
		public required TInputDevice? Previous { get; init; }

		/// <summary>With all the devices that are there then, as <see cref="WaitHandles"/>.</summary>
		public required LackingControls? Lacking { get; init; }

		/// <summary>What the loop waits for from then on. The place of the last one, the request to stop, is still empty.</summary>
		public required WaitHandle[] WaitHandles { get; init; }

		void IThreadPoolWorkItem.Execute() => Previous?.Dispose();
	}

	/// <summary>Held while a change is worked out. The frame never takes it.</summary>
	private readonly Lock _SetDeviceGate = new();

	/// <summary>The devices as they are after all changes that still wait.</summary>
	private readonly TInputDevice?[] _NextDevices;

	/// <summary>Held only to add a change or to take the list.</summary>
	private readonly Lock _PendingDevicesGate = new();
	private List<DeviceChange> _PendingDevices = [];
	private List<DeviceChange> _AppliedDevices = [];
	private bool _HasPendingDevices;

	/// <summary>What the loop waits for has changed, see <see cref="TakeWaitHandles"/>.</summary>
	private bool _AreWaitHandlesStale;

	private WaitHandle[]? _NextWaitHandles;
	private bool _IsDisposed;
	/// <summary>Wakes the loop for a frame, when a device was set.</summary>
	private readonly AutoResetEvent _DevicesChanged = new(false);

	/// <inheritdoc/>
	public ImmutableArray<int> DeviceSlotIds => ImmutableCollectionsMarshal.AsImmutableArray(_DeviceSlotIds);

	/// <inheritdoc/>
	public event Action<int, InputDeviceStatus>? DeviceStatusChanged;

	/// <inheritdoc/>
	public bool HasDevice(int slotId) => Volatile.Read(ref _DeviceSlots[SlotIndex(slotId)]) is not null;

	/// <inheritdoc/>
	public void SetDevice(int slotId, TInputDevice? device)
	{
		var index = SlotIndex(slotId);
		lock (_SetDeviceGate)
		{
			if (_IsDisposed)
			{
				device?.Dispose();
				return;
			}

			var previous = _NextDevices[index];
			if (ReferenceEquals(previous, device))
			{
				return;
			}

			_NextDevices[index] = device;
			var change = new DeviceChange
			{
				DeviceIndex = index,
				Device = device,
				Previous = previous,
				// It may have other controls than the one before.
				Lacking = FindLacking(_NextDevices),
				WaitHandles = WaitHandles(_NextDevices),
			};
			lock (_PendingDevicesGate)
			{
				_PendingDevices.Add(change);
				Volatile.Write(ref _HasPendingDevices, true);
			}
		}

		_DevicesChanged.Set();
	}
	private int SlotIndex(int slotId) => DeviceIndexesById.TryGetValue(slotId, out var index)
		? index
		: throw new ArgumentOutOfRangeException(nameof(slotId), slotId, "The runtime reads no device with this id.");

	[MethodImpl(MethodImplOptions.NoInlining)]
	private void ApplyPendingDevices()
	{
		List<DeviceChange> pending;
		lock (_PendingDevicesGate)
		{
			pending = _PendingDevices;
			_PendingDevices = _AppliedDevices;
			_AppliedDevices = pending;
			Volatile.Write(ref _HasPendingDevices, false);
		}

		foreach (var change in pending)
		{
			var index = change.DeviceIndex;
			Volatile.Write(ref _DeviceSlots[index], change.Device);
			foreach (ref var slot in _JoystickAxisSlots.AsSpan())
			{
				if (slot.DeviceIndex == index)
				{
					slot = slot with { Device = change.Device };
				}
			}

			// Whatever is held on the new device has not been pressed as far as the routes know.
			_Held[index] = change.Device is null ? default : new() { IsActive = true, IsArmed = true };
			_HasReportedFailure[index] = false;
			UseLacking(change.Lacking);
			_NextWaitHandles = change.WaitHandles;
			_AreWaitHandlesStale = true;
			if (change.Previous is not null)
			{
				ThreadPool.UnsafeQueueUserWorkItem(change, preferLocal: false);
			}

			if (change.Device is null)
			{
				DeviceStatusChanged?.Invoke(_DeviceSlotIds[index], InputDeviceStatus.Missing);
			}
		}

		pending.Clear();
		if (Volatile.Read(ref _HasNextTest))
		{
			ApplyNextTest();
		}
	}
	/// <summary>Takes away the buttons that have been down since the device came back, until each is let go.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private JoystickState WithoutHeld(int deviceIndex, in JoystickState state)
	{
		ref var held = ref _Held[deviceIndex];
		if (held.IsArmed)
		{
			held.IsArmed = false;
			held.Low = state.ButtonBitsLow;
			held.High = state.ButtonBitsHigh;
			held.Hats = PushedHats(state.Hats.Bits);
			DeviceStatusChanged?.Invoke(_DeviceSlotIds[deviceIndex], InputDeviceStatus.Connected);
		}
		else
		{
			held.Low &= state.ButtonBitsLow;
			held.High &= state.ButtonBitsHigh;
			// A hat counts as a whole: moved from one direction to the next it has not been let go.
			held.Hats &= PushedHats(state.Hats.Bits);
		}

		held.IsActive = (held.Low | held.High | held.Hats) != 0;
		return state with
		{
			ButtonBitsLow = state.ButtonBitsLow & ~held.Low,
			ButtonBitsHigh = state.ButtonBitsHigh & ~held.High,
			Hats = new((ushort)(state.Hats.Bits & ~held.Hats)),
		};
	}

	/// <summary>All four bits for each hat that is not at rest.</summary>
	private static ushort PushedHats(ushort bits)
	{
		var pushed = 0;
		for (var shift = 0; shift < HatStates.MaxHats * 4; shift += 4)
		{
			if (((bits >> shift) & 0xF) != 0)
			{
				pushed |= 0xF << shift;
			}
		}

		return (ushort)pushed;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private void OnReadFailed(int deviceIndex, string? error)
	{
		if (error is not null)
		{
			_FailureMessages[deviceIndex].Write(error);
		}

		// It counts as let go, so what is held when it can be read again has not been pressed.
		_Held[deviceIndex] = new() { IsActive = true, IsArmed = true };
		DeviceStatusChanged?.Invoke(_DeviceSlotIds[deviceIndex], InputDeviceStatus.ReadFailed);
	}

	/// <summary>Everything the loop waits for. The last one is the request to stop.</summary>
	private WaitHandle[] TakeWaitHandles(CancellationToken cancellationToken)
	{
		_AreWaitHandlesStale = false;
		var handles = _NextWaitHandles;
		_NextWaitHandles = null;
		// One that was made before somebody began to watch lacks the watcher. Only the first frame can meet that.
		if (handles is null || _TraceFrameRequested is { } watcher && Array.IndexOf(handles, watcher) < 0)
		{
			handles = WaitHandles(_DeviceSlots);
		}

		handles[^1] = cancellationToken.WaitHandle;
		return handles;
	}

	/// <param name="devices">By place in <see cref="_DeviceSlots"/>.</param>
	/// <returns>With an empty place at the end, for the request to stop.</returns>
	private WaitHandle[] WaitHandles(TInputDevice?[] devices)
	{
		using var handles = new PooledList<WaitHandle>(devices.Length + 8 + _ConditionSlots.Length);
		foreach (var device in devices)
		{
			if (device is not null)
			{
				handles.Add(device.DataAvailable);
			}
		}
		if (_Mouse is not null)
		{
			handles.Add(_Mouse.DataAvailable);
		}

		if (_Keyboard is not null)
		{
			handles.Add(_Keyboard.DataAvailable);
		}

		foreach (var slot in AllConditionSlots)
		{
			if (slot.Condition.Changed is { } changed && !handles.Contains(changed))
			{
				handles.Add(changed);
			}
		}

		if (_TraceFrameRequested is not null)
		{
			handles.Add(_TraceFrameRequested);
		}

		// Without it, new numbers of a curve would show only when a device moves.
		if (_Tuning is not null)
		{
			handles.Add(_Tuning.Changed);
		}

		foreach (var condition in (ReadOnlySpan<IRuntimeCondition?>)[_PauseWhen, _PauseUnless])
		{
			if (condition?.Changed is { } changed && !handles.Contains(changed))
			{
				handles.Add(changed);
			}
		}

		// Shared with the conditions, so it may be there already.
		if (_OutsideSignal is not null && !handles.Contains(_ConditionChanged!))
		{
			handles.Add(_ConditionChanged!);
		}

		handles.Add(_DevicesChanged);
		return [..handles.Span, null!];
	}

	private void DisposeDevices()
	{
		lock (_SetDeviceGate)
		{
			_IsDisposed = true;
			foreach (var change in _PendingDevices)
			{
				change.Device?.Dispose();
			}

			_PendingDevices.Clear();
		}

		foreach (var device in _DeviceSlots)
		{
			// One that came through SetDevice is the runtime's own, whoever owns those it was built with.
			if (device is not null && (_OwnsDevices || !_Devices.Contains(device)))
			{
				device.Dispose();
			}
		}

		_DevicesChanged.Dispose();
	}
}
