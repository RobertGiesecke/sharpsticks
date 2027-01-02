using System.Collections.Frozen;
using System.Collections.Immutable;
using Collections.Pooled;
using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;
using SharpSticks.VJoy;

namespace SharpSticks.Tests;

/// <summary>
/// Two profiles use one vJoy slot in turns. The driver is played and keeps what was written last, as the real one is said to
/// do when a feeder gives its slot up. What the game sees after a change is what counts here, not what is written.
/// </summary>
public sealed class VJoySharedSlotTests
{
	private sealed class Slot : IVJoyDriver
	{
		public Dictionary<uint, int> Axes { get; } = [];
		public HashSet<uint> Down { get; } = [];

		/// <summary>Every value that an axis got, in this order: the game sees each of them.</summary>
		public List<(uint Axis, int Value)> Written { get; } = [];

		public bool IsTaken { get; set; }

		public bool AcquireVJD(uint deviceId) => !IsTaken;

		public void RelinquishVJD(uint deviceId)
		{
		}

		public bool SetAxis(int value, uint deviceId, uint axisUsage)
		{
			Axes[axisUsage] = value;
			Written.Add((axisUsage, value));
			return true;
		}

		public bool SetBtn(bool pressed, uint deviceId, uint buttonNumber)
		{
			_ = pressed ? Down.Add(buttonNumber) : Down.Remove(buttonNumber);
			return true;
		}

		// A slot without hats.
		public bool SetContPov(int value, uint deviceId, byte hatNumber) => false;
	}

	private readonly Slot _Slot = new();

	private VJoyDevice Open()
	{
		var limits = new AxisLimits(0, 1000);
		return new(1, new Dictionary<Axis, AxisLimits> { [Axis.X] = limits, [Axis.Z] = limits }.ToFrozenDictionary(), inputDeviceId: null) { Driver = _Slot };
	}

	/// <summary>The other profile was stopped, crashed or was killed while its button was down. The one that comes back never uses that button.</summary>
	[Fact]
	public void AButtonThatAnotherProfileLeftDown_IsUp_WhenTheSlotIsTakenBack()
	{
		using var paused = Open();
		paused.SetButtonState(1, false);
		paused.Release();

		using (var other = Open())
		{
			other.SetButtonState(7, true);
		}

		paused.Reclaim();
		paused.RestoreValues();
		Assert.Empty(_Slot.Down);
	}

	/// <summary>
	/// A throttle that the other profile keeps at full while it is paused. That counts only as long as no running profile uses the
	/// slot. A profile that starts resets it, so one that goes on must not find it at full either.
	/// </summary>
	[Fact]
	public void AnAxisThatOnlyAnotherProfileMoves_IsBackInItsMiddle_WhenTheSlotIsTakenBack()
	{
		using var paused = Open();
		paused.SetAxisValue(Axis.X, 0);
		paused.Release();

		var other = Open();
		other.SetAxisValue(Axis.Z, 1);
		other.Release();

		paused.Reclaim();
		paused.RestoreValues();
		Assert.Equal(500, _Slot.Axes[Axis.Z.GetVJoyAxisId()]);
	}

	/// <summary>Opens the one slot, as another process would: it knows nothing of what is there.</summary>
	private sealed class Slots(Func<VJoyDevice> open) : IOutputDeviceFactory<VJoyDevice>
	{
		public IInputSynthesizer? InputSynthesizer => null;

		public PooledList<VJoyDevice> EnumerateConnectedOutputDevices(IReadOnlyCollection<OutputDeviceRequest> requests, IReadOnlyList<JoystickDevice> availableInputs) => [open()];

		public ImmutableArray<AvailableOutputDevice> EnumerateAvailableOutputs() => [];
		public AvailableOutputDevice DescribeDeclaredOutput(uint deviceId, ImmutableArray<Axis> axes, uint buttonCount) => new(deviceId, axes, buttonCount, Guid.Empty, "Slot");
	}

	private readonly FakeDeviceManager _Fakes = new();
	private readonly PauseSwitch _Pause = new();

	/// <summary>Drives X with a stick at 0.6 and button 1 with a button that is down. While it is paused, X is at 1. Nothing uses Z.</summary>
	private IOutputRuntimeContext<FakeJoystickDevice, VJoyDevice> Build(FakeJoystickDevice stick)
	{
		var output = OutputDevice.WithId(1);
		return Runtime<FakeJoystickDevice, VJoyDevice>.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = new Slots(Open),
			TimeSource = _Fakes.TimeSource,
			HostInput = _Fakes.HostInput,
			DeviceOwnership = DeviceOwnership.Caller,
			KeepOutputValues = true,
			PauseWhen = _Pause,
			PauseDelay = TimeSpan.Zero,
			WhilePaused = [new() { Output = output.BindAxis(Axis.X), Position = BlockedAxisOutput.At(1) }],
			Routes = [stick.BindAxis(Axis.X).RouteTo(output.BindAxis(Axis.X)), stick.BindButton(1).RouteTo(output.BindButton(1))],
		});
	}

	private FakeJoystickDevice Stick()
	{
		var stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddButtons(1).Build();
		stick.SetAxisValue(Axis.X, 0.6);
		stick.PressButton(1);
		return stick;
	}

	/// <summary>Another profile has the slot for a while, and is killed.</summary>
	private void UseByAnother()
	{
		var other = Open();
		other.SetAxisValue(Axis.X, -1);
		other.SetAxisValue(Axis.Z, 1);
		other.SetButtonState(7, true);
		_Slot.Written.Clear();
	}

	private int[] Of(Axis axis) => [.._Slot.Written.Where(written => written.Axis == axis.GetVJoyAxisId()).Select(static written => written.Value)];

	/// <summary>Going on must not show the game the value of the pause first, and neither the middle.</summary>
	[Theory]
	[InlineData(true, 800, new uint[] { 1 })]
	[InlineData(false, 1000, new uint[0])]
	public void TheSlotThatIsTakenBack_GetsEachValueOnce(bool goesOn, int x, uint[] down)
	{
		using var runtime = Build(Stick());
		runtime.ProcessFrame();
		_Pause.IsOn = true;
		runtime.Pause();
		var handover = (IHandoverRuntime)runtime;
		HashSet<uint> ids = [1];
		handover.ReleaseOutputs(ids);
		UseByAnother();

		if (goesOn)
		{
			_Pause.IsOn = false;
			handover.ReclaimOutputsAndResume(ids);
		}
		else
		{
			handover.ReclaimOutputs(ids);
		}

		Assert.Equal(!goesOn, runtime.IsPaused);
		Assert.Equal([x], Of(Axis.X));
		Assert.Equal([500], Of(Axis.Z));
		Assert.Equal(down, _Slot.Down);
	}

	/// <summary>Another process goes on for a paused one. If nobody else had the slot, what it doesn't use stays as it is.</summary>
	[Theory]
	[InlineData(true, false, 800, new uint[] { 1 })]
	[InlineData(true, true, 1000, new uint[0])]
	[InlineData(false, false, 800, new uint[] { 1, 7 })]
	public void TheNextProcess_GivesEachAxisItsValueAtOnce(bool wasShared, bool staysPaused, int x, uint[] down)
	{
		UseByAnother();
		_Pause.IsOn = staysPaused;
		using var next = Build(Stick());
		((IHandoverRuntime)next).TakeOver(new() { Layers = ["main"], IsPaused = true, OutputsWereShared = wasShared });

		Assert.Equal(staysPaused, next.IsPaused);
		Assert.Equal([x], Of(Axis.X));
		Assert.Equal(wasShared ? [500] : [], Of(Axis.Z));
		Assert.Equal(down, _Slot.Down.Order());
	}

	/// <summary>A profile that is stopped lets its buttons go. A throttle that dropped because of that would be worse than one that stays.</summary>
	[Fact]
	public void ReleasingTheButtons_LeavesTheAxes()
	{
		using var device = Open();
		device.SetAxisValue(Axis.X, 1);
		device.SetButtonState(1, true);
		device.ReleaseButtons();
		Assert.Empty(_Slot.Down);
		Assert.Equal([1000], Of(Axis.X));

		// The process that replaces it has the slot now, with the same button down.
		device.SetButtonState(1, true);
		device.Release();
		device.ReleaseButtons();
		Assert.Equal([1u], _Slot.Down);
	}

	[Theory]
	[InlineData(false, new uint[0])]
	[InlineData(true, new uint[] { 7 })]
	public void WhatAKilledProfileHeld_IsReleased_UnlessSomebodyHasTheSlot(bool isTaken, uint[] down)
	{
		UseByAnother();
		_Slot.IsTaken = isTaken;
		Assert.Equal(!isTaken, VJoyDevice.ReleaseButtonsOf(1, _Slot));
		Assert.Equal(down, _Slot.Down);
		Assert.Empty(_Slot.Written);
	}
}
