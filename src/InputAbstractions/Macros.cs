using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.InputAbstractions;

public static partial class Macros
{
	// The action types are internal instead of private so that a script can be exported as a profile.
	public static IMacroAction Press(this OutputButtonBinding button) => new PressAction(button);
	public static IMacroAction Release(this OutputButtonBinding button) => new ReleaseAction(button);
	public static ImmutableArray<IMacroAction> PressFor(this OutputButtonBinding button, TimeSpan duration) => [
		button.Press(),
		WaitFor(duration), button.Release(),
	];

	/// <summary>
	/// Press any <see cref="ButtonTarget"/>, such as the output of an extension. It counts together with the routes to the
	/// same target, as for an output button.
	/// </summary>
	public static IMacroAction Press(this ButtonTarget target) =>
		target is OutputButtonBinding button ? button.Press() : new TargetAction(target, Down: true);

	/// <summary>Release what <see cref="Press(ButtonTarget)"/> has pressed.</summary>
	public static IMacroAction Release(this ButtonTarget target) =>
		target is OutputButtonBinding button ? button.Release() : new TargetAction(target, Down: false);

	/// <summary>Press for <see cref="MacroTimes.HeldMs"/>.</summary>
	/// <returns>a list of <see cref="IMacroAction"/></returns>
	public static ImmutableArray<IMacroAction> PressShortly(this OutputButtonBinding button) => [button.Press(), WaitWhileHolding(), button.Release()];

	public static IMacroAction WaitFor(TimeSpan duration) => new WaitAction(duration);
	public static IMacroAction ActivateLayer(LayerReference layer) => new ActivateLayerAction(layer);
	public static IMacroAction DeactivateLayer(LayerReference layer) => new DeactivateLayerAction(layer);
	public static IMacroAction CycleLayers(params ReadOnlySpan<LayerReference> layers) => new CycleLayersAction([..layers]);

	/// <inheritdoc cref="LayerRoutingExtensions.BackToPreviousLayer"/>
	public static IMacroAction BackToPreviousLayer() => new BackToPreviousLayerAction();

	/// <summary>Synthesize a key press. <paramref name="key"/> accepts <see cref="NamedKey"/> implicitly.</summary>
	public static IMacroAction PressKey(Key key) => new KeyAction(key, Down: true);

	/// <summary>Synthesize a key release.</summary>
	public static IMacroAction ReleaseKey(Key key) => new KeyAction(key, Down: false);

	/// <summary>Synthesize a mouse-button press.</summary>
	public static IMacroAction PressMouseButton(OutputMouseButton button) => new MouseButtonAction(button, Down: true);

	/// <summary>Synthesize a mouse-button release.</summary>
	public static IMacroAction ReleaseMouseButton(OutputMouseButton button) => new MouseButtonAction(button, Down: false);

	/// <summary>Synthesize a relative mouse move of (<paramref name="dx"/>, <paramref name="dy"/>) pixels.</summary>
	public static IMacroAction MoveMouse(int dx, int dy) => new MoveMouseAction(dx, dy);

	/// <summary>
	/// Synthesize an absolute mouse move to (<paramref name="x"/>, <paramref name="y"/>),
	/// normalized to <c>[0, 1]</c> over the screen ((0,0) top-left, (1,1) bottom-right).
	/// </summary>
	public static IMacroAction MoveMouseTo(double x, double y) => new MoveMouseToAction(x, y);

	/// <summary>Synthesize an absolute mouse move to the center of the screen.</summary>
	public static IMacroAction CenterMouse() => new MoveMouseToAction(0.5, 0.5);

	/// <summary>Synthesize a scroll-wheel increment of <paramref name="amount"/> in <paramref name="direction"/>.</summary>
	public static IMacroAction Scroll(
		ScrollDirection direction, int amount = 1, MouseScrollUnit unit = MouseScrollUnit.Notch)
	{
		var (axis, signed) = ScrollDirectionMap.Resolve(direction, amount);
		return new ScrollAction(axis, signed, unit);
	}

	private static IInputSynthesizer GetSynthesizerOrThrow(IRuntimeContext runtimeContext) =>
		runtimeContext.InputSynthesizer ?? throw new InvalidOperationException(
			"A keyboard/mouse macro action was used, but no IInputSynthesizer was provided to the runtime.");

	private static OutputButtonStateIndex GetOutputStateIndexOrThrow(IRuntimeContext runtimeContext, OutputButtonBinding button)
	{
		return runtimeContext.TryGetOutputStateIndex(button) ?? throw new InvalidOperationException($"Could not find output state for button {button}");
	}

	internal sealed class PressAction(OutputButtonBinding button) : IMacroAction, IMergeableObject<PressAction>
	{
		public OutputButtonBinding Button => button;

		public void FillOutputs(ICollection<OutputButtonBinding> outputs) => outputs.Add(button);

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) =>
			new RuntimeAction(GetOutputStateIndexOrThrow(runtimeContext, button));


		sealed class RuntimeAction : IRuntimeMacroAction
		{
			private readonly OutputButtonStateIndex _OutputStateIndex;

			public RuntimeAction(OutputButtonStateIndex outputStateIndex)
			{
				_OutputStateIndex = outputStateIndex;
			}
			public MacroStatus Step(MacroContext ctx)
			{
				ctx.Press(_OutputStateIndex);
				return MacroStatus.Done;
			}
		}

		public PressAction Merge(MergeObjectContext context)
		{
			var hasChanges = false;
			var x1 = button.MergeOrGet(context, ref hasChanges);

			return !hasChanges
				? this
				: new(x1);
		}
	}

	internal sealed class ReleaseAction(OutputButtonBinding button) : IMacroAction, IMergeableObject<ReleaseAction>
	{
		public OutputButtonBinding Button => button;

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) => 
			new RuntimeAction(GetOutputStateIndexOrThrow(runtimeContext, button));

		sealed class RuntimeAction : IRuntimeMacroAction
		{
			private readonly OutputButtonStateIndex _OutputStateIndex;

			public RuntimeAction(OutputButtonStateIndex outputStateIndex)
			{
				_OutputStateIndex = outputStateIndex;
			}

			public MacroStatus Step(MacroContext ctx)
			{
				ctx.Release(_OutputStateIndex);
				return MacroStatus.Done;
			}
		}

		public void FillOutputs(ICollection<OutputButtonBinding> outputs) => outputs.Add(button);
		public ReleaseAction Merge(MergeObjectContext context)
		{
			var hasChanges = false;
			var x1 = button.MergeOrGet(context, ref hasChanges);

			return !hasChanges
				? this
				: new(x1);
		}
	}

	internal sealed record TargetAction(ButtonTarget Target, bool Down) : IMacroAction, IMergeableObject<TargetAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		public void FillTargets(ICollection<ButtonTarget> targets) => targets.Add(Target);

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) => new RuntimeAction(
			runtimeContext.TryGetTargetStateIndex(Target) ?? throw new InvalidOperationException($"Could not find output state for {Target}"), Down);

		public TargetAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(OutputButtonStateIndex target, bool down) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				if (down)
				{
					ctx.Press(target);
				}
				else
				{
					ctx.Release(target);
				}

				return MacroStatus.Done;
			}
		}
	}

	internal sealed class WaitAction(TimeSpan duration) : IMacroAction, IMergeableObject<WaitAction>
	{
		public TimeSpan Duration => duration;

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext)
		{
			return new RuntimeAction(duration);
		}

		sealed class RuntimeAction : IRuntimeMacroAction
		{
			private readonly TimeSpan _Duration;

			public RuntimeAction(TimeSpan duration)
			{
				_Duration = duration;
			}

			public MacroStatus Step(MacroContext ctx) => 
				MacroStatus.WaitUntil(ctx.DeadlineFromNow(_Duration));
		}
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		public WaitAction Merge(MergeObjectContext context) => this;
	}

	internal sealed record ActivateLayerAction(LayerReference Layer) : IMacroAction, IMergeableObject<ActivateLayerAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) =>
			new RuntimeAction(runtimeContext, runtimeContext.ResolveLayer(Layer));

		public ActivateLayerAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(IRuntimeContext runtimeContext, int layerId) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				runtimeContext.ActivateLayer(layerId);
				return MacroStatus.Done;
			}
		}
	}

	internal sealed record DeactivateLayerAction(LayerReference Layer) : IMacroAction, IMergeableObject<DeactivateLayerAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) =>
			new RuntimeAction(runtimeContext, runtimeContext.ResolveLayer(Layer));

		public DeactivateLayerAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(IRuntimeContext runtimeContext, int layerId) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				runtimeContext.DeactivateLayer(layerId);
				return MacroStatus.Done;
			}
		}
	}

	internal sealed record CycleLayersAction(ImmutableArray<LayerReference> Layers)
		: IMacroAction, IMergeableObject<CycleLayersAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext)
		{
			if (Layers.IsDefaultOrEmpty)
				throw new InvalidOperationException("A layer cycle must have at least one layer.");

			var layerIds = new int[Layers.Length];
			for (var index = 0; index < Layers.Length; index++)
				layerIds[index] = runtimeContext.ResolveLayer(Layers[index]);
			return new RuntimeAction(runtimeContext, layerIds);
		}

		public CycleLayersAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(IRuntimeContext runtimeContext, int[] layerIds) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				runtimeContext.CycleLayers(layerIds);
				return MacroStatus.Done;
			}
		}
	}

	internal sealed record BackToPreviousLayerAction : IMacroAction, IMergeableObject<BackToPreviousLayerAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) => new RuntimeAction(runtimeContext);

		public BackToPreviousLayerAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(IRuntimeContext runtimeContext) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				runtimeContext.BackToPreviousLayer();
				return MacroStatus.Done;
			}
		}
	}

	// Keyboard/mouse actions drive the OS synthesizer directly — they never touch
	// the vJoy output-button refcount path, so FillOutputs is empty (no output
	// device to open) and they hold no mergeable sub-objects.
	internal sealed record KeyAction(Key Key, bool Down) : IMacroAction, IMergeableObject<KeyAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) =>
			new RuntimeAction(GetSynthesizerOrThrow(runtimeContext), Key, Down);

		public KeyAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(IInputSynthesizer synthesizer, Key key, bool down) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				if (down)
				{
					synthesizer.KeyDown(key);
				}
				else
				{
					synthesizer.KeyUp(key);
				}

				return MacroStatus.Done;
			}
		}
	}

	internal sealed record MouseButtonAction(OutputMouseButton Button, bool Down)
		: IMacroAction, IMergeableObject<MouseButtonAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) =>
			new RuntimeAction(GetSynthesizerOrThrow(runtimeContext), Button, Down);

		public MouseButtonAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(IInputSynthesizer synthesizer, OutputMouseButton button, bool down)
			: IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				if (down)
				{
					synthesizer.MouseButtonDown(button);
				}
				else
				{
					synthesizer.MouseButtonUp(button);
				}

				return MacroStatus.Done;
			}
		}
	}

	internal sealed record ScrollAction(ScrollAxis Axis, int Amount, MouseScrollUnit Unit)
		: IMacroAction, IMergeableObject<ScrollAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) =>
			new RuntimeAction(GetSynthesizerOrThrow(runtimeContext), Axis, Amount, Unit);

		public ScrollAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(IInputSynthesizer synthesizer, ScrollAxis axis, int amount, MouseScrollUnit unit)
			: IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				var (vertical, horizontal) = axis == ScrollAxis.Vertical ? (amount, 0) : (0, amount);
				synthesizer.Scroll(vertical, horizontal, unit);
				return MacroStatus.Done;
			}
		}
	}

	internal sealed record MoveMouseAction(int Dx, int Dy) : IMacroAction, IMergeableObject<MoveMouseAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) =>
			new RuntimeAction(GetSynthesizerOrThrow(runtimeContext), Dx, Dy);

		public MoveMouseAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(IInputSynthesizer synthesizer, int dx, int dy) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				synthesizer.MoveMouseRelative(dx, dy);
				return MacroStatus.Done;
			}
		}
	}

	internal sealed record MoveMouseToAction(double X, double Y) : IMacroAction, IMergeableObject<MoveMouseToAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) =>
			new RuntimeAction(GetSynthesizerOrThrow(runtimeContext), X, Y);

		public MoveMouseToAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(IInputSynthesizer synthesizer, double x, double y) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				synthesizer.MoveMouseAbsolute(x, y);
				return MacroStatus.Done;
			}
		}
	}
}
