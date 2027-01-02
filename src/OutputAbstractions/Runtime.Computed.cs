using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

// Computed sources, and the states that the library has itself: zones, toggles and inverted buttons. They come
// after everything that is read from devices, each one after what it reads. A profile without any pays one
// length check for them (at the end of ResolveSources).
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	private enum ComputedKind : byte
	{
		CustomAxis,
		CustomButton,
		CustomValue,
		Zone,
		Toggle,
		Inverted,

		/// <summary>A custom axis, value or button whose data comes from outside, or an axis that is made from a value.</summary>
		Outside,

		/// <summary>See <see cref="CombinedState"/>.</summary>
		Combined,

		/// <summary>See <see cref="ComparedState"/> and <see cref="RangeState"/>.</summary>
		Compared,

		/// <summary>See <see cref="LayerState"/>.</summary>
		Layer,

		/// <summary>See <see cref="PressState"/>.</summary>
		Press,
	}

	// Mutable: zones and toggles keep their state here between frames.
	private struct ComputedSlot
	{
		public required ComputedKind Kind;
		public required int Slot;

		/// <summary>Only for <see cref="ComputedKind.Combined"/>.</summary>
		public CombinationKind Combination;

		/// <summary>The one slot that a state reads.</summary>
		public int Input;

		/// <summary>Zones and toggles have it built in. For any other button it is a kind of its own.</summary>
		public bool IsInverted;

		/// <summary>Inside the zone, or switched on.</summary>
		public bool IsOn;

		/// <summary>Only for a toggle.</summary>
		public bool WasPressed;

		/// <summary>
		/// Not 0 while what it reads is lost, or while it waits to be off once after that. See <see cref="AfterLoss"/>.
		/// One byte, so that a state is no larger for it.
		/// </summary>
		public byte Loss;

		/// <summary>The edges of a zone, and how far past each of them it may still be on at most.</summary>
		public double Low, High, MostBelow, MostAbove;

		/// <summary>Where a zone has its margin from. Null if it has one of its own.</summary>
		public FollowedSettings<ZoneSettings>? Zones;

		/// <summary>How far past an edge a zone is still on. Taken when the axis comes in, so that the zone ends as it has begun.</summary>
		public double Margin;

		/// <summary>Only for a zone. What is inside is enough to come in, and it lets go only past the margin.</summary>
		public bool IsInZone(double value)
		{
			if (IsOn)
			{
				return value >= Low - Math.Min(Margin, MostBelow) && value <= High + Math.Min(Margin, MostAbove);
			}

			if (!(value >= Low && value <= High))
			{
				return false;
			}

			if (Zones is { } zones)
			{
				Margin = zones.Current.MarginOn(Minimum);
			}

			return true;
		}

		// Only for custom ones.
		public IRuntimeAxisSource? Axis;
		public IRuntimeButtonSource? Button;
		public IRuntimeValueSource? Value;

		/// <summary>Only for <see cref="ComputedKind.Compared"/>.</summary>
		public Comparison? Comparison;

		/// <summary>Only for <see cref="ComputedKind.Press"/>.</summary>
		public RuntimePress? Press;

		/// <summary>By layer: whether this one is active then. Only for <see cref="ComputedKind.Layer"/>.</summary>
		public bool[]? Layers;

		/// <summary>The same object once more, only for <see cref="ComputedKind.Outside"/>. Null for an axis that is made from a value: it has data while its value has.</summary>
		public IOutsideRuntimeSource? Outside;

		/// <summary>The slots that all have to be available.</summary>
		public int[] AxisInputs, ButtonInputs;

		/// <summary>The lowest value of an axis, or of the one that a zone is on.</summary>
		public double Minimum;

		/// <summary>What the extension has made, for what it can do beyond its value.</summary>
		public readonly object? Custom => Axis as object ?? Button as object ?? Value;
	}

	/// <summary>What a computed source has registered while its runtime object is made.</summary>
	private sealed class ComputedInputs
	{
		public SortedSet<int> Axes { get; } = [];
		public SortedSet<int> Buttons { get; } = [];
	}

	/// <summary>Only a class that makes ever new sources gets there.</summary>
	private const int MaxComputedDepth = 64;

	private PooledList<ComputedSlot>? _ComputedSlotBuilder = new();
	private readonly ComputedSlot[] _ComputedSlots;

	/// <summary>
	/// By place in <see cref="_ComputedSlots"/>, which no frame needs it for. Null for one that only has a route's
	/// settings for another one.
	/// </summary>
	private PooledList<object?>? _ComputedSourceBuilder = new();

	private readonly ImmutableArray<object?> _ComputedSources;

	/// <summary>Only set while a custom computed source is being made.</summary>
	private ComputedInputs? _ComputedInputs;

	/// <summary>The sources that are being made, each for the one before it.</summary>
	private PooledList<object>? _ComputedPath;

	/// <summary>Until <see cref="TakeSourceReads"/>.</summary>
	private SourceReads? _SourceReads = new();

	/// <summary>What was read while this was made. Only once: nothing needs it afterwards.</summary>
	internal SourceReads TakeSourceReads()
	{
		var reads = _SourceReads!;
		_SourceReads = null;
		return reads;
	}

	private bool HasContinuousComputedSource =>
		_ComputedSlots.Any(static slot => slot.Custom is IContinuousRuntimeModifier);

	private static bool IsComputed(IButtonSource source) =>
		source is IComputedButtonSource or AxisZoneState or ToggleState or InvertedButton or CombinedState or ComparedState or RangeState or LayerState or PressState;

	public AxisSourceSlot RegisterAxisSource(IAxisSource source)
	{
		var slot = AddAxisSource(source);
		_ComputedInputs?.Axes.Add(slot.Index);
		return slot;
	}

	public ValueSourceSlot RegisterValueSource(IComputedValueSource source)
	{
		var slot = AddAxisSource(source);
		_ComputedInputs?.Axes.Add(slot.Index);
		return new(slot.Index);
	}

	public ButtonSourceSlot RegisterButtonSource(IButtonSource source)
	{
		var slot = AddButtonSource(source);
		_ComputedInputs?.Buttons.Add(slot.Index);
		return slot;
	}

	/// <summary>
	/// Registers what a source reads. Its own slot is only added afterwards, and that alone puts all of them
	/// into an order in which each one comes after what it reads.
	/// </summary>
	private T RegisterInputs<T>(object source, Func<T> register)
	{
		var path = _ComputedPath ??= new();
		for (var index = 0; index < path.Count; index++)
		{
			if (path[index].Equals(source))
			{
				throw new InvalidOperationException(
					$"These sources read each other in a loop: {string.Join(" -> ", path.Skip(index).Append(source))}.");
			}
		}

		if (path.Count == MaxComputedDepth)
		{
			throw new InvalidOperationException(
				$"More than {MaxComputedDepth} sources read each other in a row, starting with {path[0]} -> {path[1]}.");
		}

		path.Add(source);
		var reads = _SourceReads!;
		var reader = reads.Reader;
		reads.Reader = source;
		try
		{
			return register();
		}
		finally
		{
			reads.Reader = reader;
			path.RemoveAt(path.Count - 1);
		}
	}

	/// <summary>Lets a custom source register its inputs, and also says which ones they are.</summary>
	private (T Runtime, ComputedInputs Inputs) CreateCustom<T>(object source, Func<T> create)
	{
		var outer = _ComputedInputs;
		var inputs = _ComputedInputs = new();
		try
		{
			return (RegisterInputs(source, create), inputs);
		}
		finally
		{
			_ComputedInputs = outer;
		}
	}

	private int AddComputed(ComputedSlot slot, object? source)
	{
		_ComputedSlotBuilder!.Add(slot);
		_ComputedSourceBuilder!.Add(source);
		return slot.Slot;
	}

	private int AddComputedAxis(IComputedAxisSource source)
	{
		var (axis, inputs) = CreateCustom(source, () => source.CreateRuntimeSource(this));
		var outside = TakeOutside(axis);
		return AddComputed(new()
		{
			Kind = outside is null && source is not ValueAxisSource ? ComputedKind.CustomAxis : ComputedKind.Outside, Outside = outside,
			Slot = _AxisSourceRegistry!.Count, Axis = axis,
			AxisInputs = [..inputs.Axes], ButtonInputs = [..inputs.Buttons],
			Minimum = source is IUncenteredComputedAxisSource ? 0.0 : -1.0,
		}, source);
	}

	private int AddComputedAxis(ComputedAxisBinding binding)
	{
		if (binding.Deadzone is not (>= 0 and < 1))
		{
			throw new InvalidOperationException($"{binding}: Deadzone must be from 0 to below 1.");
		}

		var source = AddAxisSource(binding.Source);
		if (binding is { Invert: false, Deadzone: 0 })
		{
			return source.Index;
		}

		var isUncentered = binding.Source is IUncenteredComputedAxisSource;
		return AddComputed(new()
		{
			Kind = ComputedKind.CustomAxis, Slot = _AxisSourceRegistry!.Count, Axis = new AdjustedAxis(source, binding, isUncentered),
			AxisInputs = [source.Index], ButtonInputs = [], Minimum = isUncentered ? 0.0 : -1.0,
		}, null);
	}

	private int AddComputedValue(IComputedValueSource source)
	{
		var (value, inputs) = CreateCustom(source, () => source.CreateRuntimeSource(this));
		var outside = TakeOutside(value);
		return AddComputed(new()
		{
			Kind = outside is null ? ComputedKind.CustomValue : ComputedKind.Outside, Outside = outside,
			Slot = _AxisSourceRegistry!.Count, Value = value,
			AxisInputs = [..inputs.Axes], ButtonInputs = [..inputs.Buttons],
		}, source);
	}

	private int AddComputedButton(IComputedButtonSource source)
	{
		var (button, inputs) = CreateCustom(source, () => source.CreateRuntimeSource(this));
		var outside = TakeOutside(button);
		return AddComputed(new()
		{
			Kind = outside is null ? ComputedKind.CustomButton : ComputedKind.Outside, Outside = outside,
			Slot = _ButtonSourceRegistry!.Count, Button = button,
			AxisInputs = [..inputs.Axes], ButtonInputs = [..inputs.Buttons],
		}, source);
	}

	private int AddZone(AxisZoneState zone)
	{
		if (!(zone.Min <= zone.Max) || zone.Margin is { } own && !(own >= 0))
		{
			throw new InvalidOperationException($"{zone}: Max can't be below Min, and Margin can't be below 0.");
		}

		if (zone.Entry != ZoneEntry.Any)
		{
			return AddDirectedZone(zone);
		}

		var input = RegisterInputs(zone, () => AddAxisSource(zone.Axis)).Index;
		var zones = zone.Margin is null ? Follow(zone.Settings) : null;
		var lowest = AxisArithmetic.Lowest(zone.Axis);
		return AddComputed(new()
		{
			Kind = ComputedKind.Zone, Slot = _ButtonSourceRegistry!.Count, Input = input, IsInverted = zone.Inverted,
			Low = zone.Min, High = zone.Max, Minimum = lowest, Zones = zones, Margin = zone.Margin ?? zones!.Current.MarginOn(lowest),
			// An axis that can't get past the margin would stay in the zone.
			MostBelow = ZoneSide.MostMargin(zone.Min - lowest), MostAbove = ZoneSide.MostMargin(1.0 - zone.Max),
			AxisInputs = [], ButtonInputs = [],
		}, zone);
	}

	private int AddToggle(ToggleState toggle)
	{
		var input = RegisterInputs(toggle, () => AddButtonSource(toggle.Button)).Index;
		return AddComputed(new()
		{
			// A button that is held already is no press.
			Kind = ComputedKind.Toggle, Slot = _ButtonSourceRegistry!.Count, Input = input, IsInverted = toggle.Inverted, WasPressed = true,
			AxisInputs = [], ButtonInputs = [],
		}, toggle);
	}

	private int AddInverted(InvertedButton inverted)
	{
		var input = RegisterInputs(inverted, () => AddButtonSource(inverted.Button)).Index;
		return AddComputed(new()
		{
			Kind = ComputedKind.Inverted, Slot = _ButtonSourceRegistry!.Count, Input = input, AxisInputs = [], ButtonInputs = [],
		}, inverted);
	}

	/// <summary>
	/// A virtual stick of the mouse is worked out before any computed button, so one that such a button recenters comes
	/// among the computed sources, after its button. No other profile pays for it.
	/// </summary>
	private int AddMouseStick(MouseAxisBinding stick, IButtonSource recenter)
	{
		var (movement, button) = RegisterInputs(stick,
			() => (AddAxisSource(stick with { Mode = MouseAxisMode.Delta, Recenter = null }), AddButtonSource(recenter)));
		// Without a source, because it isn't one that somebody has given an id. Its button doesn't have to be available.
		return AddComputed(new()
		{
			Kind = ComputedKind.CustomAxis, Slot = _AxisSourceRegistry!.Count, Axis = new MouseStick(stick, movement, button),
			AxisInputs = [movement.Index], ButtonInputs = [], Minimum = -1.0,
		}, null);
	}

	//TODO: a press that begins and ends while the mouse is away doesn't recenter it.
	/// <summary>Keeps its position while the mouse is away, because it isn't asked then.</summary>
	private sealed class MouseStick(MouseAxisBinding binding, AxisSourceSlot movement, ButtonSourceSlot recenter) : IRuntimeAxisSource
	{
		public MouseAxisBinding Binding => binding;
		public double Position { get; set; }

		public double GetValue(InputFrame frame) => Position = frame.IsButtonPressed(recenter)
			? 0.0
			: Math.Clamp(Position + frame.GetAxisValue(movement), -1.0, 1.0);
	}

	/// <summary>A route's own settings, applied to an axis that comes earlier in the same loop.</summary>
	private sealed class AdjustedAxis(AxisSourceSlot source, ComputedAxisBinding binding, bool isUncentered) : IRuntimeAxisSource
	{
		private readonly bool _Invert = binding.Invert;
		private readonly double _Deadzone = binding.Deadzone;

		public double GetValue(InputFrame frame)
		{
			return AxisArithmetic.Read(frame.GetAxisValue(source), isUncentered ? AxisMode.Unsigned : AxisMode.Signed, _Invert, _Deadzone);
		}
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private void ResolveComputedSources()
	{
		if (_Presses.Length != 0)
		{
			_PressNow = _Time.GetTimestamp();
		}

		ResolveComputedSources(_ComputedSlots);
	}

	private void ResolveComputedSources(ComputedSlot[] slots)
	{
		if (_HadLost | _RecoveringStates != 0)
		{
			ResolveComputedSourcesAfterLoss(slots, 0);
			return;
		}

		var buttonsPressed = _ButtonsPressed;
		var buttonsAvailable = _ButtonsAvailable;
		for (var index = 0; index < slots.Length; index++)
		{
			ref var slot = ref slots[index];
			switch (slot.Kind)
			{
				case ComputedKind.Zone:
				{
					var available = _AxisAvailable[slot.Input];
					var value = _AxisValues[slot.Input];
					// Once the axis is back, it has to come into the zone itself again.
					slot.IsOn = available && slot.IsInZone(value);
					buttonsPressed[slot.Slot] = available && slot.IsOn != slot.IsInverted;
					buttonsAvailable[slot.Slot] = available;
					break;
				}
				case ComputedKind.Toggle:
				{
					// While the button is away it counts as held, so that it is no press if it comes back held.
					var pressed = buttonsPressed[slot.Input] || !buttonsAvailable[slot.Input];
					slot.IsOn ^= pressed && !slot.WasPressed && buttonsAvailable[slot.Input];
					slot.WasPressed = pressed;
					buttonsPressed[slot.Slot] = slot.IsOn != slot.IsInverted;
					buttonsAvailable[slot.Slot] = true;
					break;
				}
				case ComputedKind.Inverted:
				{
					var available = buttonsAvailable[slot.Input];
					buttonsPressed[slot.Slot] = available && !buttonsPressed[slot.Input];
					buttonsAvailable[slot.Slot] = available;
					break;
				}
				case ComputedKind.Outside:
					if (ResolveOutside(ref slot, false))
					{
						break;
					}

					// It has just lost its data. What comes after it may read it. What came before is done for this frame.
					ResolveComputedSourcesAfterLoss(slots, index + 1);
					return;
				case ComputedKind.Combined or ComputedKind.Compared or ComputedKind.Layer:
					ResolveCombination(ref slot, false);
					break;
				case ComputedKind.Press:
					ResolvePress(ref slot, false);
					break;
				default:
					ResolveCustom(ref slot, false);
					break;
			}
		}
	}

	/// <summary>
	/// As <see cref="ResolveComputedSources(ComputedSlot[])"/>, while a device or data from outside is lost and until every
	/// state is over it. A loop of its own, so that the usual one is as short as it was.
	/// </summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private void ResolveComputedSourcesAfterLoss(ComputedSlot[] slots, int start)
	{
		var buttonsPressed = _ButtonsPressed;
		var buttonsAvailable = _ButtonsAvailable;
		foreach (ref var slot in slots.AsSpan(start))
		{
			switch (slot.Kind)
			{
				case ComputedKind.Zone:
				{
					// An axis that is in neutral because its device is lost is in no zone.
					var lost = _AxisLost[slot.Input];
					var available = _AxisAvailable[slot.Input] && lost == LossCause.None;
					var value = _AxisValues[slot.Input];
					// Once the axis is back, it has to come into the zone itself again.
					slot.IsOn = available && slot.IsInZone(value);
					var pressed = available && slot.IsOn != slot.IsInverted;
					if (lost != LossCause.None || slot.Loss != 0)
					{
						pressed = AfterLoss(ref slot, lost, pressed);
					}

					buttonsPressed[slot.Slot] = pressed;
					buttonsAvailable[slot.Slot] = available || IsLetGo(lost);
					break;
				}
				case ComputedKind.Toggle:
				{
					// While the button is away it counts as held, so that it is no press if it comes back held.
					var isThere = buttonsAvailable[slot.Input] && _ButtonsLost[slot.Input] == LossCause.None;
					var pressed = buttonsPressed[slot.Input] || !isThere;
					slot.IsOn ^= pressed && !slot.WasPressed && isThere;
					slot.WasPressed = pressed;
					buttonsPressed[slot.Slot] = slot.IsOn != slot.IsInverted;
					buttonsAvailable[slot.Slot] = true;
					break;
				}
				case ComputedKind.Inverted:
				{
					// Released because its device is lost is not released by the user.
					var lost = _ButtonsLost[slot.Input];
					var available = buttonsAvailable[slot.Input] && lost == LossCause.None;
					var pressed = available && !buttonsPressed[slot.Input];
					if (lost != LossCause.None || slot.Loss != 0)
					{
						pressed = AfterLoss(ref slot, lost, pressed);
					}

					buttonsPressed[slot.Slot] = pressed;
					buttonsAvailable[slot.Slot] = available || IsLetGo(lost);
					break;
				}
				case ComputedKind.Outside:
					ResolveOutside(ref slot, true);
					break;
				case ComputedKind.Combined or ComputedKind.Compared or ComputedKind.Layer:
					ResolveCombination(ref slot, true);
					break;
				case ComputedKind.Press:
					ResolvePress(ref slot, true);
					break;
				default:
					ResolveCustom(ref slot, true);
					break;
			}
		}
	}

	/// <summary>
	/// For a state that reads something of a lost device. It is off while the device is away, and whatever reads it in
	/// turn takes it as lost too. When the device is back and the state is as it was before, nothing has happened: it
	/// stays off, and lost for its readers, until it has been off once. So no action runs because a plug was pulled.
	/// Only a device does that. When data from outside is back, the state counts at once: a game that says the same as
	/// before the gap would otherwise keep it off until it says something else.
	/// </summary>
	private const byte WasLost = 1, WasOnBeforeLoss = 2, IsMuted = 4, ByDevice = 8;

	[MethodImpl(MethodImplOptions.NoInlining)]
	private bool AfterLoss(ref ComputedSlot slot, LossCause lost, bool pressed)
	{
		var before = slot.Loss;
		if (lost != LossCause.None)
		{
			var byDevice = (lost & LossCause.Device) != 0 ? ByDevice : (byte)0;
			if ((before & WasLost) == 0)
			{
				// What it showed in the frame before. One that was still waiting has been on all the time.
				var wasOn = (before & IsMuted) != 0 || _ButtonsPressed[slot.Slot];
				slot.Loss = (byte)(WasLost | (wasOn ? WasOnBeforeLoss : 0) | byDevice | (before & ByDevice));
				_RecoveringStates += before == 0 ? 1 : 0;
			}
			else
			{
				slot.Loss |= byDevice;
			}

			_ButtonsLost[slot.Slot] = lost;
			return false;
		}

		const byte wasOnWithDevice = WasOnBeforeLoss | ByDevice;
		var isMuted = pressed && ((before & WasLost) != 0 ? (before & wasOnWithDevice) == wasOnWithDevice : (before & IsMuted) != 0);
		slot.Loss = isMuted ? (byte)(IsMuted | ByDevice) : (byte)0;
		_RecoveringStates -= before != 0 && !isMuted ? 1 : 0;
		_ButtonsLost[slot.Slot] = isMuted ? LossCause.Device : LossCause.None;
		return pressed && !isMuted;
	}

	/// <summary>
	/// Without data from outside, a state is released for everybody and not just unknown: a macro runs its release part,
	/// and an axis made from it goes on. The data can stay away for as long as nobody starts the game.
	/// </summary>
	private static bool IsLetGo(LossCause lost) => (lost & LossCause.Outside) != 0;

	private LossCause ReadsLost(in ComputedSlot slot)
	{
		var lost = LossCause.None;
		foreach (var input in slot.AxisInputs)
		{
			lost |= _AxisLost[input];
		}

		foreach (var input in slot.ButtonInputs)
		{
			lost |= _ButtonsLost[input];
		}

		return lost;
	}

	private void ResolveCustom(ref ComputedSlot slot, bool afterLoss)
	{
		var available = true;
		foreach (var input in slot.AxisInputs)
		{
			available &= _AxisAvailable[input];
		}

		foreach (var input in slot.ButtonInputs)
		{
			available &= _ButtonsAvailable[input];
		}

		var lost = afterLoss ? ReadsLost(in slot) : LossCause.None;
		if ((!available || lost != LossCause.None) && slot.Custom is ILettingGoRuntimeModifier holding)
		{
			holding.LetGo();
		}

		if (slot.Axis is { } axis)
		{
			var value = available ? Math.Clamp(axis.GetValue(_Frame), slot.Minimum, 1.0) : 0.0;
			// Without the number that it is made from, it is at rest.
			available = available && !double.IsNaN(value) || IsLetGo(lost);
			_AxisValues[slot.Slot] = available ? value : 0.0;
			_AxisAvailable[slot.Slot] = available;
			// It is computed from the neutral values of a lost device, as a route would read them. A zone of it is off.
			if (afterLoss)
			{
				_AxisLost[slot.Slot] = lost;
			}
		}
		else if (slot.Value is { } source)
		{
			// A lost number is none: 0 would be one that nobody has measured.
			var value = available && lost == LossCause.None ? source.GetValue(_Frame) : double.NaN;
			available = double.IsFinite(value);
			_AxisValues[slot.Slot] = available ? value : 0.0;
			_AxisAvailable[slot.Slot] = available;
			if (afterLoss)
			{
				_AxisLost[slot.Slot] = lost;
			}
		}
		else
		{
			available &= lost == LossCause.None;
			var pressed = available && slot.Button!.IsPressed(_Frame);
			if (afterLoss && (lost != LossCause.None || slot.Loss != 0))
			{
				pressed = AfterLoss(ref slot, lost, pressed);
			}

			_ButtonsPressed[slot.Slot] = pressed;
			_ButtonsAvailable[slot.Slot] = available || IsLetGo(lost);
		}
	}

	/// <summary>Takes over which toggles are on, which zones are still within their margin, and the presses that are going on.</summary>
	private void ContinueStates(Runtime<TInputDevice, TOutputDevice> old)
	{
		ContinuePresses(old);
		for (var index = 0; index < _ComputedSlots.Length; index++)
		{
			ref var slot = ref _ComputedSlots[index];
			var source = _ComputedSources[index];
			if (slot.Kind is ComputedKind.Zone or ComputedKind.Toggle or ComputedKind.Compared or ComputedKind.Combined || slot.Button is DirectedZone)
			{
				for (var oldIndex = 0; oldIndex < old._ComputedSlots.Length; oldIndex++)
				{
					if (IsSame(source, old._ComputedSources[oldIndex]))
					{
						slot.IsOn = old._ComputedSlots[oldIndex].IsOn;
						if (slot.Button is DirectedZone directed && old._ComputedSlots[oldIndex].Button is DirectedZone before)
						{
							directed.ContinueFrom(before);
						}

						if (slot.Kind != ComputedKind.Toggle && old._ComputedSlots[oldIndex].Loss is not 0 and var loss)
						{
							// Its device is still lost, or it still waits to be left once.
							slot.Loss = loss;
							_RecoveringStates++;
						}

						break;
					}
				}
			}
		}

		// Inverting one doesn't switch it.
		static bool IsSame(object? source, object? old) => (source, old) switch
		{
			(ToggleState a, ToggleState b) => a.Button.Equals(b.Button),
			(AxisZoneState a, AxisZoneState b) => a with { Inverted = false } == b with { Inverted = false },
			(ComparedState a, ComparedState b) => a == b,
			(RangeState a, RangeState b) => a == b,
			(CombinedState a, CombinedState b) => a == b,
			_ => false,
		};
	}

	/// <summary>
	/// A button that is down now has done its part already, and so has an axis in a zone that only taps. This lasts for
	/// one frame, which reads them. Macros need that frame first, see <see cref="IgnoreHeldTriggers"/>.
	/// </summary>
	private void IgnoreHeldButtons()
	{
		foreach (var cycle in _LayerCycles)
		{
			cycle.WasPressed = true;
		}

		foreach (ref var slot in _ComputedSlots.AsSpan())
		{
			slot.WasPressed = true;
		}

		foreach (var route in _AxisToButtonRoutes)
		{
			// As after a tap: the axis has to leave the zone first.
			route.Zone.PulseCooldown = true;
		}
	}

	/// <summary>
	/// The same for macros. They have to know what is down, because a button that they take for held and that isn't
	/// would be let go for them. So this reads the inputs once more than the frame that follows.
	/// </summary>
	private void IgnoreHeldTriggers()
	{
		if (_Macros is { } macros)
		{
			ReadInputs();
			ResolveSources();
			macros.TakeTriggers(_Frame);
		}
	}
}
