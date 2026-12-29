using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>A modifier, made once and kept.</summary>
/// <remarks>
/// <see cref="Sweep"/> asks this same object with <see cref="ApplyMode.Peek"/>, so it is exact and leaves no
/// trace, if the type keeps the contract of that mode: derive from
/// <see cref="StatefulRuntimeInputModifier{TValue,TState}"/>, and pass the mode on to modifiers inside.
/// </remarks>
public sealed class SimulatedModifier : SimulatedPart
{
	/// <summary>The usual time between two frames.</summary>
	private static readonly long _FrameTicks = TimeSpan.FromMilliseconds(4).Ticks;

	private long _LastElapsed = _FrameTicks;

	private SimulatedModifier(LoadedProfile prepared, CustomKinds? customTypes) : base(customTypes)
	{
		_Current = Make(prepared);
	}

	/// <param name="prepared">From <see cref="ModifierSimulator.Prepare(LoadedProfile, ModifierDto)"/>.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <exception cref="ProfileException">The modifier has errors.</exception>
	public static new SimulatedModifier Open(LoadedProfile prepared, CustomKinds? customTypes = null) => new(prepared, customTypes);

	public override SimulatedKind Kind => SimulatedKind.Modifier;

	public override bool IsContinuous => Listener.Inner is IContinuousRuntimeModifier;

	private Probe Listener => (Probe)_Current.Probe!;

	private protected override SimulatedStep Step(SimulatedInputs inputs, long elapsedTicks)
	{
		if (inputs.Value is { } value)
		{
			var source = (DeviceAxisSourceDto)((AxisRouteDto)_Current.Profile.Document.Routes!.Value[0]).Source;
			Controls.SetAxis(source.Device, source.Axis, value);
		}

		_LastElapsed = elapsedTicks;
		var probe = Listener;
		probe.IsOn = true;
		_Current.Runtime.ProcessFrame();
		return new(probe.Output, (probe.Inner as IBlendingRuntimeModifier)?.Blend);
	}

	/// <summary>
	/// The curve that applies now: what the next frame would give for each input, as long after the last
	/// one as that one was. Changes nothing. Before the first step, each point is a first frame.
	/// </summary>
	/// <returns>The output for each input.</returns>
	public ImmutableArray<double> Sweep(double from, double to, int points, CancellationToken cancellation = default)
	{
		if (!ModifierSimulator.IsValid(from, to, points))
		{
			throw new ArgumentOutOfRangeException(nameof(points), $"A sweep goes from -1 to 1 in 2 to {ModifierSimulator.MaxPoints} points.");
		}

		var probe = Listener;
		if (_HasMouseMoved)
		{
			// The movement was over with its step. A frame without it, which the modifier doesn't see.
			_HasMouseMoved = false;
			probe.IsOn = false;
			_Current.Runtime.ProcessFrame();
		}

		var values = ImmutableArray.CreateBuilder<double>(points);
		var now = Controls.Now;
		Controls.Now += _LastElapsed;
		try
		{
			for (var point = 0; point < points; point++)
			{
				cancellation.ThrowIfCancellationRequested();
				var value = from + (to - from) * point / (points - 1);
				values.Add(probe.Inner?.Apply(value, probe.Frame!, ApplyMode.Peek) ?? value);
			}
		}
		finally
		{
			Controls.Now = now;
		}

		return values.MoveToImmutable();
	}

	private protected override JsonElement SettingsIn(RouteDto route, LoadedProfile prepared) =>
		JsonSerializer.SerializeToElement(((AxisRouteDto)route).Modifier!, ProfileJsonContext.Default.ModifierDto);

	private protected override (IConfigurableRoute Route, object? Probe) Listen(IConfigurableRoute route, LoadedProfile prepared, SimulatedSink sink)
	{
		var axis = (AxisRoute)route;
		var probe = new Probe(axis.Modifier);
		return (axis with { Modifier = probe }, probe);
	}

	/// <summary>Stands in the route in place of the modifier, and gives access to it and to the inputs of the last frame.</summary>
	private sealed class Probe(IAxisModifier? modifier) : IAxisModifier, IRuntimeAxisModifier
	{
		public IRuntimeAxisModifier? Inner { get; private set; }
		public InputFrame? Frame { get; private set; }
		public double Output { get; private set; }
		public bool IsOn { get; set; }

		public void FillDevices(ICollection<int> deviceIds) => modifier?.FillDevices(deviceIds);

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice
		{
			Inner = modifier?.CreateModifierRuntimeContext(context);
			return this;
		}

		public double Apply(double input, InputFrame frame, ApplyMode applyMode)
		{
			Frame = frame;
			return IsOn ? Output = Inner?.Apply(input, frame, applyMode) ?? input : input;
		}
	}
}
