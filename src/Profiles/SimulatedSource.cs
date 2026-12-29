using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>A computed input, made once and kept. Making it is its first frame, with everything at rest.</summary>
public sealed class SimulatedSource : SimulatedPart
{
	/// <param name="prepared">From <see cref="ModifierSimulator.PrepareSource"/>.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <exception cref="ProfileException">It has errors.</exception>
	internal SimulatedSource(LoadedProfile prepared, CustomKinds? customTypes) : base(customTypes)
	{
		_Current = Make(prepared);
	}

	public override SimulatedKind Kind => SimulatedKind.Source;

	// Nothing else in the profile could make the runtime ask for frames.
	public override bool IsContinuous => _Current.Runtime.ComputeWaitTimeoutMs() != Timeout.Infinite;

	private protected override SimulatedStep Step(SimulatedInputs inputs, long elapsedTicks)
	{
		if (_Current.Probe is not AxisProbe probe)
		{
			_Current.Runtime.ProcessFrame();
			return new(_Current.Sink.IsAnyButtonDown ? 1 : 0, null);
		}

		// The route is left out while the source gives no number.
		probe.Output = double.NaN;
		_Current.Runtime.ProcessFrame();
		return new(probe.Output, null);
	}

	/// <summary>Only who has the code knows whether it gives an axis or a button.</summary>
	private protected override LoadedProfile Complete(LoadedProfile prepared, CustomKinds? customTypes)
	{
		var route = (ButtonRouteDto)prepared.Document.Routes!.Value[0];
		var source = ((ComputedButtonSourceDto)route.Source).Source;
		var dto = prepared.Document.Computed![source];
		if (BuiltInSources.Find(dto.Type, dto.Package) is not null
		    || customTypes?.Find(dto.Type, dto.Package)?.Schema.Output != CustomOutputs.Axis)
		{
			return prepared;
		}

		return LoadedProfile.FromDocument(prepared.Document with
		{
			Devices = prepared.Devices,
			Routes =
			[
				new AxisRouteDto
				{
					Id = route.Id, Layer = route.Layer, Source = new ComputedAxisSourceDto { Source = source },
					Target = new() { Output = ((OutputButtonTargetDto)route.Target).Output, Axis = Axis.X },
				},
			],
		});
	}

	private protected override JsonElement SettingsIn(RouteDto route, LoadedProfile prepared) => SettingsOf(prepared.Document.Computed![route switch
	{
		AxisRouteDto { Source: ComputedAxisSourceDto axis } => axis.Source,
		_ => ((ComputedButtonSourceDto)((ButtonRouteDto)route).Source).Source,
	}]);

	private protected override (IConfigurableRoute Route, object? Probe) Listen(IConfigurableRoute route, LoadedProfile prepared, SimulatedSink sink)
	{
		if (route is not AxisRoute axis)
		{
			return (route, null);
		}

		var probe = new AxisProbe();
		return (axis with { Modifier = probe }, probe);
	}

	// What was switched on by the same button stays on.
	private protected override void Continue(Made before, IOutputRuntimeContext<SimulatedInput, SimulatedOutput> runtime) =>
		((ITraceableRuntime)runtime).ContinueFrom((ITraceableRuntime)before.Runtime);

	/// <summary>Hears the value of the source where a route would have its modifier.</summary>
	private sealed class AxisProbe : IAxisModifier, IRuntimeAxisModifier
	{
		public double Output { get; set; } = double.NaN;

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => this;

		public double Apply(double input, InputFrame frame, ApplyMode applyMode) => Output = input;
	}
}
