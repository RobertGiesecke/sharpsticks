namespace SharpSticks.InputAbstractions;

/// <summary>
/// Runs axis routes without a runtime: no devices, no outputs, no threads and no platform code. The
/// modifiers are the ones the game gets, and the arithmetic around them is <see cref="AxisArithmetic"/>,
/// so a graph drawn from this is what a runtime does with the same inputs.
/// </summary>
/// <remarks>
/// <para>
/// Every input is at rest in the middle of its travel until it is set, and buttons are released. Time
/// only moves with <see cref="Step(double,TimeSpan,Span{double})"/>.
/// </para>
/// <para>
/// A stateful modifier needs at least one step before a sweep. Without it, every point of the sweep counts
/// as its first frame, and a blended curve that holds an offset shows its normal curve.
/// </para>
/// <para>Changing a setting takes a new simulator, which is a few small objects.</para>
/// </remarks>
public sealed class AxisSimulator : IRuntimeContext<JoystickDevice>
{
	private readonly Part[] _Parts;
	private readonly Clock _Clock = new();
	private readonly InputFrame _Frame;
	private readonly double[] _AxisValues;
	private readonly bool[] _ButtonsPressed;
	private readonly IAxisSource[] _AxisSources;
	private readonly IButtonSource[] _ButtonSources;

	// Only while it is built: the modifiers register what they read.
	private Dictionary<IAxisSource, int>? _AxisRegistry = [];
	private Dictionary<IButtonSource, int>? _ButtonRegistry = [];

	private readonly record struct Part(AxisSourceSlot Source, double Scale, double Offset, IRuntimeAxisModifier? Modifier);

	private sealed class Clock : ITimeSource
	{
		public long Now;
		public long Frequency => TimeSpan.TicksPerSecond;
		public long GetTimestamp() => Now;
	}

	/// <param name="parts">
	/// The routes to run. One for a plain route; the two of a fine axis or of an absolute axis from a relative
	/// one, as their combined route gives them, so that they share their state.
	/// </param>
	public AxisSimulator(params ReadOnlySpan<AxisRoute> parts)
	{
		if (parts.IsEmpty)
		{
			throw new ArgumentException("At least one route is needed.", nameof(parts));
		}

		_Parts = new Part[parts.Length];
		for (var index = 0; index < parts.Length; index++)
		{
			var route = parts[index];
			_Parts[index] = new(RegisterAxisSource(route.Source), route.Scale, route.Offset,
				route.Modifier?.CreateModifierRuntimeContext(this));
		}

		_AxisSources = new IAxisSource[_AxisRegistry!.Count];
		foreach (var (source, slot) in _AxisRegistry)
		{
			_AxisSources[slot] = source;
		}

		_ButtonSources = new IButtonSource[_ButtonRegistry!.Count];
		foreach (var (source, slot) in _ButtonRegistry)
		{
			_ButtonSources[slot] = source;
		}

		_AxisValues = new double[_AxisSources.Length];
		_ButtonsPressed = new bool[_ButtonSources.Length];
		var axisAvailable = new bool[_AxisValues.Length];
		var buttonsAvailable = new bool[_ButtonsPressed.Length];
		Array.Fill(axisAvailable, true);
		Array.Fill(buttonsAvailable, true);
		_Frame = new([], _AxisValues, axisAvailable, _ButtonsPressed, buttonsAvailable);
		_AxisRegistry = null;
		_ButtonRegistry = null;

		// At rest. An unsigned binding of an axis in the middle of its travel reads a half.
		for (var slot = 0; slot < _AxisSources.Length; slot++)
		{
			_AxisValues[slot] = Read(_AxisSources[slot], 0.0);
		}
	}

	/// <summary>How many routes it runs.</summary>
	public int PartCount => _Parts.Length;

	/// <summary>Whether a part can change over time while its inputs stand still, so that a runtime with it ticks, all the time or until that has come to rest.</summary>
	public bool IsContinuous
	{
		get
		{
			foreach (var part in _Parts)
			{
				if (part.Modifier is IContinuousRuntimeModifier)
				{
					return true;
				}
			}

			return _FrameRequest is not null;
		}
	}

	/// <summary>The share of the second curve in the last step of a part with a blended curve. Null without one.</summary>
	public double? Blend(int part = 0) => (_Parts[part].Modifier as IBlendingRuntimeModifier)?.Blend;

	/// <summary>
	/// Moves an input that a modifier reads, such as the lever of a blended curve or the second axis of a merge.
	/// </summary>
	/// <param name="source">As the modifier names it. One that nothing reads is ignored.</param>
	/// <param name="position">
	/// For a joystick axis the position over its whole travel, from -1 to 1: the binding's mode, invert and
	/// deadzone are applied as a device does. For a computed axis its value, to which a route's own invert and
	/// deadzone are applied. For every other source the value itself.
	/// </param>
	/// <returns>False if nothing reads this source.</returns>
	public bool SetAxis(IAxisSource source, double position)
	{
		var slot = Array.IndexOf(_AxisSources, source);
		if (slot < 0)
		{
			return false;
		}

		_AxisValues[slot] = Read(source, position);
		return true;
	}

	/// <summary>Moves a joystick axis for every binding that reads it, whatever its mode.</summary>
	/// <param name="deviceId">The device of the bindings.</param>
	/// <param name="axis">Which axis.</param>
	/// <param name="travel">From -1 to 1 over the whole travel.</param>
	/// <returns>False if nothing reads this axis.</returns>
	public bool SetAxis(int deviceId, Axis axis, double travel)
	{
		var found = false;
		for (var slot = 0; slot < _AxisSources.Length; slot++)
		{
			if (_AxisSources[slot] is AxisBinding binding && binding.DeviceId == deviceId && binding.Axis == axis)
			{
				_AxisValues[slot] = Read(binding, travel);
				found = true;
			}
		}

		return found;
	}

	/// <returns>False if nothing reads this source.</returns>
	public bool SetButton(IButtonSource source, bool pressed)
	{
		var slot = Array.IndexOf(_ButtonSources, source);
		if (slot < 0)
		{
			return false;
		}

		_ButtonsPressed[slot] = pressed;
		return true;
	}

	/// <summary>The inputs that the modifiers read, besides the routes' own. For whoever offers controls for them.</summary>
	public ReadOnlySpan<IAxisSource> AxisSources => _AxisSources;

	/// <inheritdoc cref="AxisSources"/>
	public ReadOnlySpan<IButtonSource> ButtonSources => _ButtonSources;

	/// <summary>One real frame: time moves on, and every part works out its output and keeps its new state.</summary>
	/// <param name="position">
	/// The input of the first route, as in <see cref="SetAxis(IAxisSource,double)"/>, and so of every part that
	/// reads the same input. A part with another input keeps what was set for that.
	/// </param>
	/// <param name="elapsed">Since the frame before. A runtime that keeps ticking does so every 4 ms.</param>
	/// <param name="outputs">What each part sends to its output axis, from -1 to 1. One per part.</param>
	public void Step(double position, TimeSpan elapsed, Span<double> outputs)
	{
		if (outputs.Length < _Parts.Length)
		{
			throw new ArgumentException("One output per part is needed.", nameof(outputs));
		}

		_Clock.Now += elapsed.Ticks;
		var input = _Parts[0].Source.Index;
		_AxisValues[input] = Read(_AxisSources[input], position);

		for (var index = 0; index < _Parts.Length; index++)
		{
			outputs[index] = Apply(in _Parts[index], ApplyMode.Update);
		}
	}

	/// <summary>A frame of a route with one part.</summary>
	/// <returns>What it sends to its output axis.</returns>
	public double Step(double position, TimeSpan elapsed)
	{
		Span<double> outputs = stackalloc double[_Parts.Length];
		Step(position, elapsed, outputs);
		return outputs[0];
	}

	/// <summary>
	/// The output of one part for each of these positions of its input, as things are now. Changes nothing:
	/// no state, no time.
	/// </summary>
	/// <param name="positions">As in <see cref="SetAxis(IAxisSource,double)"/>.</param>
	/// <param name="outputs">One per position.</param>
	/// <param name="part">Which route.</param>
	public void Sweep(ReadOnlySpan<double> positions, Span<double> outputs, int part = 0)
	{
		if (outputs.Length < positions.Length)
		{
			throw new ArgumentException("One output per position is needed.", nameof(outputs));
		}

		ref readonly var swept = ref _Parts[part];
		var slot = swept.Source.Index;
		var source = _AxisSources[slot];
		var before = _AxisValues[slot];
		try
		{
			for (var index = 0; index < positions.Length; index++)
			{
				_AxisValues[slot] = Read(source, positions[index]);
				outputs[index] = Apply(in swept, ApplyMode.Peek);
			}
		}
		finally
		{
			_AxisValues[slot] = before;
		}
	}

	/// <summary>The value of one part at each stage for a position of its input, as things are now. Changes nothing.</summary>
	public AxisSimulatorStages Stages(double position, int part = 0)
	{
		ref readonly var probed = ref _Parts[part];
		var slot = probed.Source.Index;
		var before = _AxisValues[slot];
		try
		{
			var read = _AxisValues[slot] = Read(_AxisSources[slot], position);
			var scaled = AxisArithmetic.Route(read, probed.Scale, probed.Offset);
			var modified = probed.Modifier is { } modifier ? modifier.Apply(scaled, _Frame, ApplyMode.Peek) : scaled;
			return new(read, scaled, modified, AxisArithmetic.Output(modified));
		}
		finally
		{
			_AxisValues[slot] = before;
		}
	}

	private double Apply(in Part part, ApplyMode mode)
	{
		var value = AxisArithmetic.Route(_AxisValues[part.Source.Index], part.Scale, part.Offset);
		if (part.Modifier is { } modifier)
		{
			value = modifier.Apply(value, _Frame, mode);
		}

		return AxisArithmetic.Output(value);
	}

	private static double Read(IAxisSource source, double position)
	{
		switch (source)
		{
			case AxisBinding binding:
				return AxisArithmetic.Read(AxisArithmetic.FromTravel(position, binding.Mode), binding);
			// What works a computed axis out doesn't run here: the position is its value, in its range.
			case ComputedAxisBinding computed:
				var mode = computed.Source is IUncenteredComputedAxisSource ? AxisMode.Unsigned : AxisMode.Signed;
				return AxisArithmetic.Read(Math.Clamp(position, mode == AxisMode.Unsigned ? 0.0 : -1.0, 1.0), mode, computed.Invert, computed.Deadzone);
			case IComputedAxisSource:
				return Math.Clamp(position, source is IUncenteredComputedAxisSource ? 0.0 : -1.0, 1.0);
			default:
				return position;
		}
	}

	// ---- What the modifiers ask of a runtime --------------------------------------------------------

	public AxisSourceSlot RegisterAxisSource(IAxisSource source)
	{
		var registry = _AxisRegistry ?? throw RegistrationClosed();
		if (!registry.TryGetValue(source, out var slot))
		{
			registry.Add(source, slot = registry.Count);
		}

		return new(slot);
	}

	/// <summary>Move it with <see cref="SetAxis(IAxisSource,double)"/> and a <see cref="SimulatedValue"/> around it, to any number.</summary>
	public ValueSourceSlot RegisterValueSource(IComputedValueSource source) => new(RegisterAxisSource(new SimulatedValue(source)).Index);

	public ButtonSourceSlot RegisterButtonSource(IButtonSource source)
	{
		var registry = _ButtonRegistry ?? throw RegistrationClosed();
		if (!registry.TryGetValue(source, out var slot))
		{
			registry.Add(source, slot = registry.Count);
		}

		return new(slot);
	}

	private static InvalidOperationException RegistrationClosed() =>
		new("Input sources can only be registered while the simulator is being built.");

	public ITimeSource TimeSource => _Clock;

	private FrameRequest? _FrameRequest;
	FrameRequest? IRuntimeContext.FrameRequest => _FrameRequest ??= new();

	FrozenDictionary<int, int> IRuntimeContext.DeviceIndexesById => FrozenDictionary<int, int>.Empty;
	FrozenDictionary<int, JoystickDevice> IRuntimeContext<JoystickDevice>.DevicesById => FrozenDictionary<int, JoystickDevice>.Empty;
	ImmutableArray<JoystickDevice> IRuntimeContext<JoystickDevice>.Devices => [];
	IInputSynthesizer? IRuntimeContext.InputSynthesizer => null;
	OutputButtonStateIndex? IRuntimeContext.TryGetOutputStateIndex(OutputButtonBinding binding) => null;

	int IRuntimeContext.ResolveLayer(LayerReference layer) =>
		throw new NotSupportedException("A simulated axis has no layers.");

	void IRuntimeContext.ActivateLayer(int layerId)
	{
	}

	void IRuntimeContext.DeactivateLayer(int layerId)
	{
	}

	void IRuntimeContext.CycleLayers(ReadOnlySpan<int> layerIds)
	{
	}
}

/// <summary>The value of a simulated axis route at each step from the device to the output.</summary>
/// <param name="Read">After the binding's mode, invert and deadzone.</param>
/// <param name="Scaled">After the route's scale and offset. This goes into the modifier.</param>
/// <param name="Modified">What comes out of the modifier.</param>
/// <param name="Output">What the output axis shows of it.</param>
public readonly record struct AxisSimulatorStages(double Read, double Scaled, double Modified, double Output);
