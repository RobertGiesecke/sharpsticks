namespace SharpSticks.DirectInput;

/// <summary>
/// The two triggers of an Xbox controller, each as an axis of its own. DirectInput has both on one axis, where they cancel each other out.
/// Everything else of the controller is read through DirectInput as before, and so is the moment in which something changes: nothing
/// asks XInput again and again. So the controller is the same device that it always was, with two more axes.
/// </summary>
/// <remarks>
/// Windows doesn't say which of the four places of XInput a device has. With one controller there is no question. With several, it is the
/// one whose buttons and triggers do the same as those of the device. Until something was pressed, the shared axis stands for the
/// triggers, which is right as long as only one of them is pulled.
/// </remarks>
internal sealed class XboxTriggers : IThreadPoolWorkItem
{
	/// <summary>The left trigger. A controller has no other control with this name.</summary>
	public static Axis Left => Axis.Slider1;

	public static Axis Right => Axis.Slider2;

	/// <summary>What these axes are, and the one that both share.</summary>
	public static ImmutableDictionary<Axis, string> Names { get; } = ImmutableDictionary.CreateRange(
		[KeyValuePair.Create(Left, "Left trigger"), KeyValuePair.Create(Right, "Right trigger"), KeyValuePair.Create(Axis.Z, "Both triggers")]);

	/// <summary>What XInput gives for a trigger that is pulled all the way.</summary>
	public const int Full = 255;

	/// <summary>In how many frames in a row a place must fit, and no other one. The two libraries are read one after the other, so one frame can lie.</summary>
	private const int FramesToFind = 3;

	/// <summary>After that many frames in a row in which the place doesn't fit, it was the wrong one.</summary>
	private const int FramesToDoubt = 200;

	private const double PulledFrom = 0.25;
	private const double Tolerance = 0.15;

	// A, B, X, Y, both shoulders, back, start, and both sticks: the order in which DirectInput numbers them.
	private static ReadOnlySpan<ushort> Buttons => [0x1000, 0x2000, 0x4000, 0x8000, 0x0100, 0x0200, 0x0020, 0x0010, 0x0040, 0x0080];

	private readonly XInputSlots _Slots;
	private readonly Guid _Controller;
	private readonly ITimeSource _Time;
	private readonly int[] _Fits = new int[XInputSlots.Count];

	/// <summary>One bit for each place that has a controller, as of the last search.</summary>
	private volatile int _Connected;

	private volatile bool _IsSearching;
	private int _Slot = -1;
	private int _Doubts;
	private long _NextSearch;

	/// <param name="slots">Who has which place.</param>
	/// <param name="controller">The instance id of the device in DirectInput.</param>
	/// <param name="time">For the time between two searches.</param>
	public XboxTriggers(XInputSlots slots, Guid controller, ITimeSource time)
	{
		_Slots = slots;
		_Controller = controller;
		_Time = time;
		_Slot = slots.Find(controller);
		if (_Slot < 0)
		{
			Search();
		}
	}

	/// <summary>An interface of an Xbox controller, and of everything that says it is one. Microsoft's own way to tell.</summary>
	public static bool IsXbox(string? path) => path?.Contains("IG_", StringComparison.OrdinalIgnoreCase) == true;

	/// <summary>Whether the place of this controller is known.</summary>
	public bool IsFound => _Slot >= 0;

	/// <summary>Puts both triggers into what DirectInput has read.</summary>
	/// <param name="state">Gets them.</param>
	/// <param name="shared">The axis that both share in DirectInput, from -1 for the right one to 1 for the left one.</param>
	public void AddTo(ref JoystickState state, double shared)
	{
		if (_Slot < 0)
		{
			Find(in state, shared);
		}

		if (_Slot >= 0)
		{
			if (_Slots.Input.TryRead(_Slot, out var read))
			{
				state = state with { Slider1 = read.LeftTrigger, Slider2 = read.RightTrigger };
				Doubt(in state, in read, shared);
				return;
			}

			Forget();
		}

		state = state with { Slider1 = ToTrigger(shared), Slider2 = ToTrigger(-shared) };

		static int ToTrigger(double value) => (int)Math.Round(Math.Clamp(value, 0.0, 1.0) * Full);
	}

	private void Find(in JoystickState state, double shared)
	{
		var connected = _Connected;
		if (connected == 0)
		{
			SearchLater();
			return;
		}

		if (_Slots.Find(_Controller) is >= 0 and var known)
		{
			_Slot = known;
			return;
		}

		// At rest, all of them look the same.
		if (!IsUsed(in state, shared))
		{
			return;
		}

		var found = -1;
		for (var slot = 0; slot < XInputSlots.Count; slot++)
		{
			if ((connected & 1 << slot) == 0 || !_Slots.IsFree(slot))
			{
				continue;
			}

			if (!_Slots.Input.TryRead(slot, out var read))
			{
				_Connected = connected &= ~(1 << slot);
				continue;
			}

			_Fits[slot] = Fits(in state, in read, shared) ? _Fits[slot] + 1 : 0;
			if (_Fits[slot] > 0)
			{
				found = found == -1 && _Fits[slot] >= FramesToFind ? slot : -2;
			}
		}

		if (found >= 0)
		{
			Take(found);
		}
	}

	private void Take(int slot)
	{
		if (_Slots.TryTake(slot, _Controller))
		{
			_Doubts = 0;
			_Slot = slot;
		}
	}

	/// <summary>The only controller at the time can have been another one, whose device isn't there yet.</summary>
	private void Doubt(in JoystickState state, in XInputState read, double shared)
	{
		if (Fits(in state, in read, shared))
		{
			_Doubts = 0;
		}
		else if (++_Doubts >= FramesToDoubt)
		{
			Forget();
		}
	}

	private void Forget()
	{
		_Slots.Free(_Slot, _Controller);
		_Slot = -1;
		_Doubts = 0;
		_Connected = 0;
		_Fits.AsSpan().Clear();
	}

	private static bool IsUsed(in JoystickState state, double shared) =>
		(state.ButtonBitsLow & (1UL << Buttons.Length) - 1) != 0 || Math.Abs(shared) >= PulledFrom;

	private static bool Fits(in JoystickState state, in XInputState read, double shared)
	{
		var buttons = Buttons;
		for (var index = 0; index < buttons.Length; index++)
		{
			if ((state.ButtonBitsLow >> index & 1) != 0 != ((read.Buttons & buttons[index]) != 0))
			{
				return false;
			}
		}

		// Only how far, because a driver may count the other way round.
		return Math.Abs(Math.Abs(read.LeftTrigger - read.RightTrigger) / (double)Full - Math.Abs(shared)) <= Tolerance;
	}

	/// <summary>Not in the frame: asking for an empty place takes long.</summary>
	private void SearchLater()
	{
		var now = _Time.GetTimestamp();
		if (_IsSearching || now < _NextSearch)
		{
			return;
		}

		_NextSearch = now + _Time.Frequency;
		_IsSearching = true;
		ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
	}

	void IThreadPoolWorkItem.Execute() => Search();

	/// <summary>Looks which places have a controller.</summary>
	private void Search()
	{
		var connected = 0;
		for (var slot = 0; slot < XInputSlots.Count; slot++)
		{
			if (_Slots.IsFree(slot) && _Slots.Input.TryRead(slot, out _))
			{
				connected |= 1 << slot;
			}
		}

		if (int.IsPow2(connected))
		{
			// There is only this one, or the others are known.
			_Slots.TryTake(int.TrailingZeroCount(connected), _Controller);
		}

		_Connected = connected;
		_IsSearching = false;
	}
}