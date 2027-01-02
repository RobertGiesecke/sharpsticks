using System.Collections.Frozen;
using SharpSticks.LinuxNative;
using SharpSticks.LinuxOutput;
using SharpSticks.OutputAbstractions;
using SharpSticks.VJoy;

namespace SharpSticks.Tests;

/// <summary>What the two kinds of virtual sticks get for a hat. Both are played: no device of this PC is touched.</summary>
public sealed class OutputHatBackendTests
{
	private sealed class Slot : IVJoyDriver
	{
		public List<string> Log { get; } = [];

		/// <summary>The driver refuses what the slot doesn't have.</summary>
		public int Hats { get; init; } = 2;

		public bool IsTaken { get; set; }
		public bool AcquireVJD(uint deviceId) => !IsTaken;

		public void RelinquishVJD(uint deviceId)
		{
		}

		public bool SetAxis(int value, uint deviceId, uint axisUsage) => true;
		public bool SetBtn(bool pressed, uint deviceId, uint buttonNumber) => true;

		public bool SetContPov(int value, uint deviceId, byte hatNumber)
		{
			if (hatNumber > Hats)
			{
				return false;
			}

			Log.Add($"{hatNumber} = {value}");
			return true;
		}
	}

	private static VJoyDevice Open(Slot slot) => new(1, FrozenDictionary<Axis, AxisLimits>.Empty, inputDeviceId: null) { Driver = slot, HatCount = slot.Hats };

	[Fact]
	public void VJoy_GetsAnAngle_Once()
	{
		var slot = new Slot();
		using var device = Open(slot);
		foreach (var direction in Enum.GetValues<HatDirection>())
		{
			device.SetHatState(2, direction);
			device.SetHatState(2, direction);
		}

		device.SetHatState(2, null);
		Assert.Equal(["2 = 0", "2 = 4500", "2 = 9000", "2 = 13500", "2 = 18000", "2 = 22500", "2 = 27000", "2 = 31500", "2 = -1"], slot.Log);
		// The way back, as an input reads it.
		Assert.All(Enum.GetValues<HatDirection>(), static direction => Assert.Equal(direction, HatStates.FromAngle((uint)VJoyHats.ToAngle(direction))));
		Assert.Null(HatStates.FromAngle(unchecked((uint)VJoyHats.ToAngle(null))));
		Assert.Throws<InvalidOperationException>(() => device.SetHatState(3, HatDirection.Up));
	}

	[Fact]
	public void VJoy_TakenBack_GetsItsOwnHats_AndTheOthersAtRest()
	{
		var slot = new Slot();
		using var device = Open(slot);
		device.SetHatState(1, HatDirection.Right);
		device.Release();
		device.Reclaim();
		slot.Log.Clear();
		device.RestoreValues();
		device.RestoreValues();
		Assert.Equal(["1 = 9000", "2 = -1"], slot.Log);
	}

	[Fact]
	public void VJoy_LetsGoOfWhatIsPushed()
	{
		var slot = new Slot();
		using var device = Open(slot);
		device.SetHatState(1, HatDirection.Right);
		slot.Log.Clear();
		device.ReleaseButtons();
		device.ReleaseButtons();
		Assert.Equal(["1 = -1"], slot.Log);

		// Of a profile that was killed, nobody knows what it held.
		slot.Log.Clear();
		Assert.True(VJoyDevice.ReleaseButtonsOf(1, slot));
		Assert.Equal(["1 = -1", "2 = -1"], slot.Log);
		slot.IsTaken = true;
		Assert.False(VJoyDevice.ReleaseButtonsOf(1, slot));
	}

	[Fact]
	public void VJoy_WithoutTheHats_SaysWhatToSet()
	{
		Assert.Null(VJoyHats.ProblemOf(1, wanted: 0, continuous: 0, fourWay: 4));
		Assert.Null(VJoyHats.ProblemOf(1, wanted: 2, continuous: 2, fourWay: 0));

		var none = VJoyHats.ProblemOf(3, wanted: 2, continuous: 0, fourWay: 0)!;
		Assert.StartsWith("vJoy device 3 has no hats, and hat 2 is used. Start “Configure vJoy”, choose device 3,", none);
		Assert.Contains("“POVs” to 2 or more", none);
		Assert.Contains("only has hats with four directions", VJoyHats.ProblemOf(3, wanted: 1, continuous: 0, fourWay: 4));
		Assert.Contains("has only 1 hat, and hat 2 is used", VJoyHats.ProblemOf(3, wanted: 2, continuous: 1, fourWay: 0));
	}

	/// <param name="hats">What the configuration tool writes for them: an angle in 32 bits, or a direction in four.</param>
	/// <param name="continuous">How many go in all directions.</param>
	/// <param name="fourWay">How many go in four.</param>
	[Theory]
	[InlineData("75 20 95 01 09 39 81 02 09 39 81 02 09 39 81 02 09 39 81 02", 4, 0)]
	[InlineData("75 20 95 01 09 39 81 02 09 39 81 01 09 39 81 01 09 39 81 01", 1, 0)]
	[InlineData("75 04 95 01 09 39 81 02 09 39 81 02 75 04 95 06 81 01", 0, 2)]
	[InlineData("75 20 95 04 81 01", 0, 0)]
	public void VJoy_Descriptor_TellsItsHats(string hats, uint continuous, uint fourWay)
	{
		var descriptor = Convert.FromHexString($"05 01 09 04 A1 01 85 01 15 00 26 FF 7F 75 20 95 01 09 30 81 02 {hats} 05 09 19 01 29 10 75 01 95 10 81 02 C0".Replace(" ", ""));
		Assert.True(VJoyHidReportDescriptor.TryParse(descriptor, out var axes, out var buttons, out var hatCount, out var fourWayHatCount));
		Assert.Equal<Axis>([Axis.X], axes);
		Assert.Equal((16u, continuous, fourWay), (buttons, hatCount, fourWayHatCount));
	}

	private sealed class Uinput : IUinputDevice
	{
		public List<string> Log { get; } = [];
		public void Write(ReadOnlySpan<LinuxInputEvent> events) => Log.Add(string.Join(' ', events.ToArray().Select(static sent => $"{sent.Type}:{sent.Code:x}={sent.Value}")));
		public void Destroy() => Log.Add("gone");
	}

	/// <summary>Two axes, and both in one report.</summary>
	[Fact]
	public void Linux_GetsTwoAxesAtOnce()
	{
		var uinput = new Uinput();
		using (var device = new LinuxOutputDevice(1, uinput, FrozenDictionary<Axis, ushort>.Empty, FrozenDictionary<int, ushort>.Empty, hatCount: 2, inputDeviceId: null))
		{
			device.SetHatState(1, null);
			device.SetHatState(1, HatDirection.UpRight);
			device.SetHatState(1, HatDirection.UpRight);
			device.SetHatState(2, HatDirection.DownLeft);
			device.SetHatState(2, null);
			Assert.Throws<InvalidOperationException>(() => device.SetHatState(3, HatDirection.Up));
		}

		Assert.Equal(["Abs:10=1 Abs:11=-1 Syn:0=0", "Abs:12=-1 Abs:13=1 Syn:0=0", "Abs:12=0 Abs:13=0 Syn:0=0", "gone"], uinput.Log);
	}

	/// <summary>As the input side puts the two axes together again.</summary>
	[Fact]
	public void Linux_EveryDirection_IsReadBackAsItself() => Assert.All(Enum.GetValues<HatDirection>(), static direction =>
	{
		var (x, y) = LinuxOutputAxisCodes.GetHatPosition(direction);
		Assert.Equal(direction, default(HatStates).WithAxis(3, isVertical: false, x).WithAxis(3, isVertical: true, y)[3]);
	});

	[Fact]
	public void Linux_TheDeviceIsMadeWithItsHats()
	{
		Assert.Equal([(0, -32767, 32767), (0x10, -1, 1), (0x11, -1, 1), (0x12, -1, 1), (0x13, -1, 1)],
			LinuxOutputAxisCodes.GetAbsRanges([Axis.X, Axis.X], hatCount: 2).Select(static range => ((int)range.Code, range.Min, range.Max)));
		Assert.Single(LinuxOutputAxisCodes.GetAbsRanges([Axis.X], hatCount: 0));
		Assert.Equal(0x16, LinuxOutputAxisCodes.GetHatCode(4));
	}
}
