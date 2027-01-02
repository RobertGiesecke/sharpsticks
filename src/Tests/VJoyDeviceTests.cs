using System.Collections.Frozen;
using SharpSticks.OutputAbstractions;
using SharpSticks.VJoy;

namespace SharpSticks.Tests;

/// <summary>What a vJoy slot gets when it is given up and taken back. The driver is played: no slot of this PC is touched.</summary>
public sealed class VJoyDeviceTests
{
	private sealed class Slot : IVJoyDriver
	{
		public List<string> Log { get; } = [];
		public bool IsTaken { get; set; }
		public bool RefusesValues { get; set; }

		public bool AcquireVJD(uint deviceId)
		{
			Log.Add(IsTaken ? $"refuse {deviceId}" : $"acquire {deviceId}");
			return !IsTaken;
		}

		public void RelinquishVJD(uint deviceId) => Log.Add($"relinquish {deviceId}");

		public bool SetAxis(int value, uint deviceId, uint axisUsage)
		{
			Log.Add($"axis {axisUsage:X} = {value}");
			return !RefusesValues;
		}

		public bool SetBtn(bool pressed, uint deviceId, uint buttonNumber)
		{
			Log.Add($"button {buttonNumber} {(pressed ? "down" : "up")}");
			return !RefusesValues;
		}

		public bool SetContPov(int value, uint deviceId, byte hatNumber)
		{
			Log.Add($"hat {hatNumber} = {value}");
			return !RefusesValues;
		}
	}

	private readonly Slot _Slot = new();
	private readonly VJoyDevice _Device;

	public VJoyDeviceTests()
	{
		var limits = new AxisLimits(0, 1000);
		_Device = new(3, new Dictionary<Axis, AxisLimits> { [Axis.X] = limits, [Axis.Y] = limits, [Axis.Z] = limits }.ToFrozenDictionary(), inputDeviceId: null) { Driver = _Slot };
		_Device.SetAxisValue(Axis.X, -1);
		_Device.SetAxisValue(Axis.X, 1);
		_Device.SetAxisValue(Axis.Y, 0);
		_Device.SetButtonState(2, true);
		_Device.SetButtonState(5, true);
		_Device.SetButtonState(5, false);
		_Slot.Log.Clear();
	}

	/// <summary>Its own last values, and everything else at rest: somebody else may have left anything there.</summary>
	private static readonly string[] _Values =
		["axis 30 = 1000", "axis 31 = 500", "axis 32 = 500", ..Enumerable.Range(1, 128).Select(static button => $"button {button} {(button == 2 ? "down" : "up")}")];

	/// <summary>Everything once, axes first, and nothing before the slot is ours. No reset either.</summary>
	[Fact]
	public void AfterItIsTakenBack_EverythingIsWrittenAgain()
	{
		_Device.Release();
		_Device.Reclaim();
		Assert.Equal(["relinquish 3", "acquire 3"], _Slot.Log);

		_Device.RestoreValues();
		Assert.Equal(["relinquish 3", "acquire 3", .._Values], _Slot.Log);

		// Once, and what is the same afterwards isn't written again.
		_Slot.Log.Clear();
		_Device.RestoreValues();
		_Device.SetAxisValue(Axis.X, 1);
		_Device.SetButtonState(2, true);
		Assert.Empty(_Slot.Log);
		_Device.SetButtonState(2, false);
		Assert.Equal(["button 2 up"], _Slot.Log);
	}

	[Fact]
	public void WhileSomebodyElseHasIt_NothingIsWritten()
	{
		_Device.Release();
		_Slot.IsTaken = true;
		Assert.ThrowsAny<InvalidOperationException>(_Device.RestoreValues);
		Assert.Equal(["relinquish 3"], _Slot.Log);
	}

	/// <summary>As when a profile has two slots, and another program has the second one: the first one is given up again.</summary>
	[Fact]
	public void TakenBackInVain_ItStillKnowsItsValues()
	{
		_Device.Release();
		_Device.Reclaim();
		_Device.Release();
		_Device.Reclaim();
		_Slot.Log.Clear();
		_Device.RestoreValues();
		Assert.Equal(_Values, _Slot.Log);
	}

	[Fact]
	public void WithoutRestoring_TheNextFrameWritesEverything()
	{
		_Device.Release();
		_Device.Reclaim();
		_Slot.Log.Clear();
		_Device.SetAxisValue(Axis.X, 1);
		_Device.SetButtonState(5, false);
		Assert.Equal(["axis 30 = 1000", "button 5 up"], _Slot.Log);
	}

	[Fact]
	public void AValueThatTheDriverRefuses_IsNoSuccess()
	{
		_Device.Release();
		_Device.Reclaim();
		_Slot.RefusesValues = true;
		Assert.Throws<InvalidOperationException>(_Device.RestoreValues);
	}
}
