using System.Collections.Frozen;

namespace SharpSticks.Profiles;

/// <summary>
/// A step of a macro, made once and kept. It is the only step of its macro, which <see cref="SimulatedInputs.Run"/>
/// starts. What it sends only goes into <see cref="SimulatedStep.Sent"/>.
/// </summary>
public sealed class SimulatedAction : SimulatedPart
{
	/// <param name="prepared">From <see cref="ModifierSimulator.PrepareAction"/>.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <exception cref="ProfileException">It has errors.</exception>
	internal SimulatedAction(LoadedProfile prepared, CustomKinds? customTypes) : base(customTypes)
	{
		_Current = Make(prepared);
	}

	public override SimulatedKind Kind => SimulatedKind.Action;

	/// <summary>Only while it runs, which each step says.</summary>
	public override bool IsContinuous => false;

	private DeviceButtonSourceDto Trigger => (DeviceButtonSourceDto)((MacroRouteDto)_Current.Profile.Document.Routes!.Value[0]).Source;

	/// <summary>The trigger stays down until the next run: letting it go would cancel this one.</summary>
	private bool _IsTriggered;

	private protected override SimulatedStep Step(SimulatedInputs inputs, long elapsedTicks)
	{
		var (sink, probe) = (_Current.Sink, (Probe)_Current.Probe!);
		if (inputs.Run)
		{
			if (_IsTriggered)
			{
				SetTrigger(false);
				_Current.Runtime.ProcessFrame();
			}

			probe.Reset();
			SetTrigger(true);
		}

		probe.WasAsked = false;
		_Current.Runtime.ProcessFrame();
		var waits = probe.Deadline is { } deadline && deadline > Controls.Now ? deadline - Controls.Now : (long?)null;
		return new(double.NaN, null)
		{
			IsRunning = waits is not null || probe is { WasAsked: true, WantsMore: true },
			WaitMs = waits / (double)TimeSpan.TicksPerMillisecond,
			Sent = sink.Take(),
		};
	}

	/// <summary>Gives it other settings. A run ends with that, and lets go of what it holds.</summary>
	/// <exception cref="ProfileException">The new settings have errors. The old ones stay then, and the run goes on.</exception>
	public override SimulatedState Set(LoadedProfile prepared)
	{
		var wasTriggered = _IsTriggered;
		SetTrigger(false);
		try
		{
			return base.Set(prepared);
		}
		catch
		{
			SetTrigger(wasTriggered);
			throw;
		}
	}

	private void SetTrigger(bool isDown)
	{
		_IsTriggered = isDown;
		Controls.SetButton(Trigger.Device, Trigger.Button, isDown);
	}

	private protected override (IConfigurableRoute Route, object? Probe) Listen(IConfigurableRoute route, LoadedProfile prepared, SimulatedSink sink)
	{
		var macro = (ButtonMacroRoute)route;
		var probe = new Probe(macro.OnPress[0], sink);
		return (macro with { OnPress = [probe] }, probe);
	}

	/// <summary>Stands in the macro in place of the step.</summary>
	private sealed class Probe(IMacroAction action, SimulatedSink sink) : IMacroAction, IRuntimeMacroAction
	{
		private IRuntimeMacroAction _Inner = null!;

		public bool WasAsked { get; set; }
		public bool WantsMore { get; private set; }

		/// <summary>When the macro goes on.</summary>
		public long? Deadline { get; private set; }

		public void Reset() => (WantsMore, Deadline) = (false, null);

		public void FillOutputs(ICollection<OutputButtonBinding> outputs) => action.FillOutputs(outputs);

		public void FillTargets(ICollection<ButtonTarget> targets) => action.FillTargets(targets);

		public void FillAxes(ICollection<OutputAxisBinding> axes) => action.FillAxes(axes);

		public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext)
		{
			_Inner = action.CreateRuntimeAction(new LayerListener(runtimeContext, sink));
			return this;
		}

		public MacroStatus Step(MacroContext ctx)
		{
			var status = _Inner.Step(ctx);
			WasAsked = true;
			WantsMore = status.Kind == MacroStatusKind.RunAgainNextFrame;
			Deadline = status.Kind == MacroStatusKind.WaitUntil ? status.DeadlineTicks : null;
			return status;
		}
	}

	/// <summary>The real runtime, and what the step does with the layers is written down.</summary>
	private sealed class LayerListener(IRuntimeContext inner, SimulatedSink sink) : IRuntimeContext
	{
		private readonly Dictionary<int, string> _Names = [];

		public FrozenDictionary<int, int> DeviceIndexesById => inner.DeviceIndexesById;
		public ValueSourceSlot RegisterValueSource(IComputedValueSource source) => inner.RegisterValueSource(source);
		public ITimeSource TimeSource => inner.TimeSource;
		public IInputSynthesizer? InputSynthesizer => inner.InputSynthesizer;
		public CurveTuning? LiveTuning => inner.LiveTuning;
		public FrameRequest? FrameRequest => inner.FrameRequest;
		public OutputButtonStateIndex? TryGetOutputStateIndex(OutputButtonBinding binding) => inner.TryGetOutputStateIndex(binding);
		public OutputButtonStateIndex? TryGetTargetStateIndex(ButtonTarget target) => inner.TryGetTargetStateIndex(target);
		public AxisSourceSlot RegisterAxisSource(IAxisSource source) => inner.RegisterAxisSource(source);
		public ButtonSourceSlot RegisterButtonSource(IButtonSource source) => inner.RegisterButtonSource(source);
		public FollowedSettings<T> Follow<T>(T? chosen = null) where T : SharedSettings<T>, new() => inner.Follow(chosen);
		public IOutputAxisMover? TryGetAxisMover(OutputAxisBinding axis) => inner.TryGetAxisMover(axis);

		public int ResolveLayer(LayerReference layer)
		{
			var id = inner.ResolveLayer(layer);
			_Names[id] = layer.LayerName;
			return id;
		}

		public void ActivateLayer(int layerId)
		{
			inner.ActivateLayer(layerId);
			sink.Add(new ActivateLayerDto { Layer = NameOf(layerId) });
		}

		public void DeactivateLayer(int layerId)
		{
			inner.DeactivateLayer(layerId);
			sink.Add(new DeactivateLayerDto { Layer = NameOf(layerId) });
		}

		public void CycleLayers(ReadOnlySpan<int> layerIds)
		{
			inner.CycleLayers(layerIds);
			var layers = ImmutableArray.CreateBuilder<string>(layerIds.Length);
			foreach (var layerId in layerIds)
			{
				layers.Add(NameOf(layerId));
			}

			sink.Add(new CycleLayersActionDto { Layers = layers.MoveToImmutable() });
		}

		public void BackToPreviousLayer()
		{
			inner.BackToPreviousLayer();
			sink.Add(new PreviousLayerActionDto());
		}

		private string NameOf(int layerId) => _Names.GetValueOrDefault(layerId, LayerDto.MainId);
	}
}
