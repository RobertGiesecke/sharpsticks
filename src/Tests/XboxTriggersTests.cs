using SharpSticks.DirectInput;

namespace SharpSticks.Tests;

/// <summary>The two triggers of Xbox controllers. The four places of XInput are made up: no controller is read.</summary>
public sealed class XboxTriggersTests
{
	private static readonly Guid _One = new("00000001-0000-0000-0000-000000000001");
	private static readonly Guid _Other = new("00000001-0000-0000-0000-000000000002");

	private sealed class Places : IXInput
	{
		private readonly XInputState?[] _States = new XInputState?[XInputSlots.Count];
		public int Reads;

		public XInputState? this[int slot]
		{
			set => _States[slot] = value;
		}

		public bool TryRead(int slot, out XInputState state)
		{
			Interlocked.Increment(ref Reads);
			state = _States[slot] ?? default;
			return _States[slot] is not null;
		}
	}

	private readonly Places _Places = new();
	private readonly XInputSlots _Slots;
	private readonly FakeTimeSource _Time = new();

	public XboxTriggersTests() => _Slots = new(_Places);

	private (int Left, int Right) Read(XboxTriggers triggers, double shared, params ReadOnlySpan<int> buttons)
	{
		var bits = 0UL;
		foreach (var button in buttons)
		{
			bits |= 1UL << button - 1;
		}

		var state = new JoystickState { ButtonBitsLow = bits };
		triggers.AddTo(ref state, shared);
		return (state.Slider1, state.Slider2);
	}

	[Theory]
	[InlineData(@"\\?\hid#vid_045e&pid_02ff&ig_00#8&1#{x}", true)]
	[InlineData(@"\\?\hid#vid_3344&pid_40cc#8&1#{x}", false)]
	[InlineData(null, false)]
	public void AController_IsKnownByItsPath(string? path, bool isXbox) => Assert.Equal(isXbox, XboxTriggers.IsXbox(path));

	[Fact]
	public void TheOnlyController_HasBothTriggersAtOnce()
	{
		_Places[2] = new() { LeftTrigger = 200, RightTrigger = 200 };
		var triggers = new XboxTriggers(_Slots, _One, _Time);

		// DirectInput says 0 for two triggers that are pulled the same.
		Assert.Equal((200, 200), Read(triggers, 0.0));
		Assert.True(triggers.IsFound);
	}

	[Fact]
	public void OfTwo_ItIsTheOneWithTheSameButtons()
	{
		_Places[0] = new() { LeftTrigger = 12 };
		_Places[1] = new() { LeftTrigger = 90, RightTrigger = 80 };
		var (first, second) = (new XboxTriggers(_Slots, _One, _Time), new XboxTriggers(_Slots, _Other, _Time));

		// At rest nobody knows, and the shared axis stands for them.
		Assert.Equal((10, 0), Read(first, 0.04));
		Assert.False(first.IsFound);

		// The first one holds A, the second one B.
		_Places[0] = new() { Buttons = 0x1000, LeftTrigger = 12 };
		_Places[1] = new() { Buttons = 0x2000, LeftTrigger = 90, RightTrigger = 80 };
		for (var frame = 0; frame < 3; frame++)
		{
			Read(first, 0.04, 1);
			Read(second, 0.04, 2);
		}

		Assert.Equal((12, 0), Read(first, 0.04, 1));
		Assert.Equal((90, 80), Read(second, 0.04, 2));
	}

	[Fact]
	public void TheSameController_KeepsItsPlaceAfterAnApply()
	{
		_Places[0] = new() { LeftTrigger = 50 };
		_ = new XboxTriggers(_Slots, _One, _Time);
		_Places[1] = new() { LeftTrigger = 70 };
		var again = new XboxTriggers(_Slots, _One, _Time);
		Assert.True(again.IsFound);
		Assert.Equal((50, 0), Read(again, 0.196));
	}

	[Fact]
	public void WithoutXInput_TheSharedAxisStandsForThem_AndEmptyPlacesAreNotAskedInAFrame()
	{
		var triggers = new XboxTriggers(_Slots, _One, _Time);
		Assert.Equal((255, 0), Read(triggers, 1.0));
		Assert.Equal((0, 255), Read(triggers, -1.0));
		SpinWait.SpinUntil(() => Volatile.Read(ref _Places.Reads) == 8, 5000);
		var reads = Volatile.Read(ref _Places.Reads);
		for (var frame = 0; frame < 100; frame++)
		{
			Read(triggers, 0.5);
		}

		// Another search comes only after a second.
		Assert.Equal(reads, Volatile.Read(ref _Places.Reads));
	}

	[Fact]
	public void PulledOut_ThePlaceIsFreeForAnother()
	{
		_Places[0] = new() { LeftTrigger = 50 };
		var triggers = new XboxTriggers(_Slots, _One, _Time);
		_Places[0] = null;
		Assert.Equal((51, 0), Read(triggers, 0.2));
		Assert.False(triggers.IsFound);
		_Places[0] = new() { RightTrigger = 20 };
		Assert.Equal((0, 20), Read(new(_Slots, _Other, _Time), -0.08));
	}
}