using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.OutputAbstractions;

/// <summary>What Build does about a setup that may set itself off again and again.</summary>
public enum PossibleCircles
{
	/// <summary>Write it to the error output once and go on.</summary>
	Report,

	/// <summary>Fail, for example in a test.</summary>
	Throw,

	Ignore,
}

/// <summary>A state of an extension that an output with values shows while it reads it, such as a light that blinks.</summary>
/// <param name="Name">What its <see cref="INamesOutsideState"/> calls it.</param>
public sealed record OutsideState(string Name);

/// <summary>Something that a setup both sends and reads. See <c>BuildOptions.ReadBack</c>.</summary>
public union ReadBackControl(Key, OutputMouseButton, MouseAxis, OutputButtonBinding, OutputAxisBinding, OutputHatBinding, OutsideState)
{
	// Everybody writes keys by name, and C# doesn't go through Key on its own.
	public static implicit operator ReadBackControl(NamedKey key) => (Key)key;
}

/// <summary>What was read while a runtime was made: by a source from other ones, or by the modifier of a route.</summary>
internal sealed class SourceReads
{
	public List<(object Reader, object Read)> All { get; } = [];

	/// <summary>The one that is being made. Null for a route, whose own source is known anyway.</summary>
	public object? Reader { get; set; }

	public void Add(object read)
	{
		if (Reader is { } reader)
		{
			All.Add((reader, read));
		}
	}
}

/// <summary>
/// Finds setups that lead back to themselves. The profiles find the same in what they have stored, see the
/// validator there.
/// </summary>
internal sealed partial class SetupCircles
{
	/// <summary>The main one first.</summary>
	public required IReadOnlyList<Layer> Layers { get; init; }

	public required ImmutableArray<LayerCycleRoute> Cycles { get; init; }
	public required ImmutableArray<LayerHoldRoute> Holds { get; init; }
	public required ImmutableArray<LayerBackRoute> Backs { get; init; }

	/// <summary>The layer that is chosen at the start.</summary>
	public required int Start { get; init; }

	/// <summary>The layers that can be chosen, and not only held: one of them can be the one to go back to.</summary>
	private IEnumerable<int> Choosable() => Routes.Select(static entry => entry.Route).OfType<ButtonMacroRoute>().SelectMany(static macro => (ImmutableArray<IMacroAction>[])[macro.OnPress, macro.OnRelease])
		.Concat(Layers.SelectMany(static layer => (ImmutableArray<IMacroAction>[])[layer.OnActivated, layer.OnDeactivated]))
		.SelectMany(Steps).Where(static step => step.Kind is ModeStepKind.Activate or ModeStepKind.Cycle).SelectMany(static step => step.Modes)
		.Concat(Cycles.SelectMany(static cycle => cycle.Layers).Select(LayerId)).Append(Start).Distinct();

	/// <summary>All routes with the numbers of their layers.</summary>
	public required ImmutableArray<LayerRoute<IRoute>> Routes { get; init; }

	public required ImmutableArray<OutputRules> Outputs { get; init; }

	/// <summary>Null for an id that isn't connected.</summary>
	public required Func<int, JoystickDevice?> InputDevice { get; init; }

	public required ImmutableArray<uint> OutputDeviceIds { get; init; }

	/// <summary>What can be said before any output is opened: nothing in it depends on classes written by somebody else.</summary>
	public IEnumerable<FoundCircle> FindModesAndSelfRoutes()
	{
		foreach (var entry in Routes)
		{
			if (IsRouteToItself(entry, out var control))
			{
				yield return new() { Code = FoundCircle.RouteSelf, Text = CircleText.RouteSelf(control.Name), Ids = [control.Id] };
			}
		}

		foreach (var hold in Holds)
		{
			var held = LayerId(hold.Layer);
			if (HeldModes.Find(Layers[held].Name, Layers[held].Name, hold.Inverted ? HeldModes.Part.Not(PartOf(hold.Source, held)) : PartOf(hold.Source, held)) is { } circle)
			{
				yield return circle;
			}
		}

		var modes = ModeCircles.Find(
		[
			..Layers.Select((layer, index) => new CircleMode
			{
				Id = layer.Name, Name = layer.Name, Base = index == 0 ? -1 : LayerId(layer.BaseLayer ?? Layer.Main),
				OnEnter = [..Steps(layer.OnActivated)], OnLeave = [..Steps(layer.OnDeactivated)],
			}),
		]);
		foreach (var circle in modes)
		{
			yield return circle;
		}
	}

	/// <param name="source">What holds a mode, or a part of it.</param>
	/// <param name="held">The mode.</param>
	private HeldModes.Part PartOf(IButtonSource source, int held) => source switch
	{
		LayerState state => LayerId(state.Layer) is > 0 and var layer
			? HeldModes.Part.Of(new HeldModes.Read(Layers[layer].Name, Layers[layer].Name, WithBases(held).Contains(layer)))
			: HeldModes.Part.Always,
		InvertedButton inverted => HeldModes.Part.Not(PartOf(inverted.Button, held)),
		// On and off together with what it is around, only later. All other ways to press need a new press.
		PressState { Kind: PressKind.HeldFor } press => PartOf(press.Button, held),
		CombinedState combined => HeldModes.Part.Of(combined.Kind, (combined.Parts.IsDefault ? [] : combined.Parts).Select(part => PartOf(part, held))),
		_ => HeldModes.Part.Of(source),
	};

	private int LayerId(LayerReference reference)
	{
		for (var index = 0; index < Layers.Count; index++)
		{
			if (LayerReference.LayerNameComparer.Equals(Layers[index], reference))
			{
				return index;
			}
		}

		throw new InvalidOperationException($"Unknown layer '{reference.LayerName}'.");
	}

	private IEnumerable<ModeStep> Steps(ImmutableArray<IMacroAction> actions)
	{
		foreach (var action in actions.IsDefault ? [] : actions)
		{
			switch (action)
			{
				case Macros.ActivateLayerAction activate:
					yield return new(ModeStepKind.Activate, [LayerId(activate.Layer)]);
					break;
				case Macros.DeactivateLayerAction deactivate:
					yield return new(ModeStepKind.Deactivate, [LayerId(deactivate.Layer)]);
					break;
				case Macros.CycleLayersAction cycle:
					yield return new(ModeStepKind.Cycle, [..cycle.Layers.Select(LayerId)]);
					break;
				case Macros.BackToPreviousLayerAction:
					yield return new(ModeStepKind.Back, []);
					break;
				case Macros.PressAction or Macros.ReleaseAction or Macros.KeyAction or Macros.MouseButtonAction
					or Macros.ScrollAction or Macros.MoveMouseAction or Macros.MoveMouseToAction
					or Macros.MoveAxisAction or Macros.CallAction { WaitsForEnd: false }:
					break;
				default:
					yield return new(ModeStepKind.Wait, []);
					break;
			}
		}
	}

	private static bool IsRouteToItself(LayerRoute<IRoute> entry, out CircleControl control)
	{
		control = null!;
		if (entry is not { LayerId: 0, Route: ButtonToTargetRoute { Source: KeyBinding or MouseButtonBinding } route })
		{
			return false;
		}

		if (route.Source switch
		    {
			    KeyBinding key => CircleControl.Of(key.Key),
			    MouseButtonBinding button => CircleControl.Of((OutputMouseButton)button.Button.Index),
			    _ => null,
		    } is not { } read
		    || SentBy(route.Target) is not { } sent || sent.Id != read.Id)
		{
			return false;
		}

		control = sent;
		return true;
	}

	/// <summary>What goes through something that is sent and read again.</summary>
	/// <param name="reads">What the runtime saw while it was made.</param>
	/// <param name="readBack">What is meant to be read again.</param>
	public List<FoundCircle> FindCascades(SourceReads reads, ImmutableArray<ReadBackControl> readBack)
	{
		using var check = new CascadeCheck();
		var parts = new Dictionary<object, int>();
		HashSet<object> readers = [..reads.All.Select(static read => read.Reader)];

		// Nearly all setups end here: they read nothing that they could send.
		var sources = Routes.Select(static entry => SourceOf(entry.Route)).Concat(reads.All.Select(static read => read.Read))
			.Concat(Cycles.Select(static cycle => cycle.Source)).Concat(Holds.Select(static hold => hold.Source)).Concat(Backs.Select(static back => back.Source))
			.Concat(Outputs.SelectMany(static output => Enumerable.Range(0, output.Count).SelectMany(rule => (object?[])[output[rule].When.Value, output[rule].Along])));
		if (!sources.Any(CanBeSent))
		{
			return [];
		}

		int[] modes = [..Layers.Select(layer => check.AddMode(layer.Name, layer.Name))];
		// The runtime merges routes that are equal, so they are found by that.
		var readsOfRoutes = new Dictionary<object, List<object>>();
		foreach (var (reader, read) in reads.All)
		{
			if (reader is IRoute)
			{
				(readsOfRoutes.TryGetValue(reader, out var list) ? list : readsOfRoutes[reader] = []).Add(read);
				continue;
			}

			foreach (var node in NodesOf(read))
			{
				check.Reads(PartOf(reader), node);
			}
		}

		foreach (var cycle in Cycles)
		{
			foreach (var layer in cycle.Layers)
			{
				Switch(cycle.Source, LayerId(layer));
			}
		}

		foreach (var hold in Holds)
		{
			Switch(hold.Source, LayerId(hold.Layer));
		}

		foreach (var back in Backs)
		{
			foreach (var layer in Choosable())
			{
				Switch(back.Source, layer);
			}
		}

		// The main one is always on, so its steps run only once.
		for (var layer = 1; layer < Layers.Count; layer++)
		{
			var mode = layer;
			if (LayerId(Layers[mode].BaseLayer ?? Layer.Main) is > 0 and var parent)
			{
				check.Includes(modes[mode], modes[parent]);
			}

			AddSteps(Layers[mode].OnActivated, isLeaving: false);
			AddSteps(Layers[mode].OnDeactivated, isLeaving: true);

			void AddSteps(ImmutableArray<IMacroAction> actions, bool isLeaving) =>
				AddActions(actions, control => check.Sends(modes[mode], control, isLeaving), (other, isOn) =>
				{
					if (isOn && other != mode)
					{
						check.Enters(modes[mode], modes[other]);
					}
				});
		}

		foreach (var entry in Routes)
		{
			if (IsRouteToItself(entry, out _))
			{
				continue;
			}

			int[] from = [..readsOfRoutes.GetValueOrDefault(entry.Route, []).Prepend(SourceOf(entry.Route)).SelectMany(NodesOf)];
			if (from.Length == 0)
			{
				continue;
			}

			switch (entry.Route)
			{
				case ButtonToTargetRoute { Target: MouseMoveTarget target }:
					SendMoves(target);
					break;
				case AxisZoneRoute { Target: MouseMoveTarget target }:
					SendMoves(target);
					break;
				case ButtonToTargetRoute route when SentBy(route.Target) is { } control:
					Send(check.AddControl(control));
					break;
				case AxisZoneRoute route when SentBy(route.Target) is { } control:
					Send(check.AddControl(control));
					break;
				case AxisRoute route:
					Send(check.AddControl(CircleControl.OfOutput($"{route.OutputBinding.OutputDeviceId}", $"output {route.OutputBinding.OutputDeviceId}", route.OutputBinding.Axis)));
					break;
				case AxisToMouseRoute route:
					Send(check.AddControl(CircleControl.Of(route.Direction)));
					break;
				case AxisToScrollRoute route when CircleControl.Of(route.Axis) is { } control:
					Send(check.AddControl(control));
					break;
				case ButtonMacroRoute route:
					AddActions(route.OnPress, Send, SwitchFromRoute);
					AddActions(route.OnRelease, Send, SwitchFromRoute);
					break;
			}

			void SendMoves(MouseMoveTarget target)
			{
				foreach (var control in MovesOf(target))
				{
					Send(check.AddControl(control));
				}
			}

			void Send(int control)
			{
				foreach (var source in from)
				{
					check.Sends(source, control);
				}
			}

			void SwitchFromRoute(int layer, bool isOn)
			{
				foreach (var source in from)
				{
					check.Switches(source, modes[layer], isOn);
					// It only runs while its own layer is on, so that one ends.
					if (isOn && entry.LayerId != 0 && entry.LayerId != layer)
					{
						check.Switches(source, modes[entry.LayerId], isOn: false);
					}
				}
			}
		}

		foreach (var output in Outputs)
		{
			for (var index = 0; index < output.Count; index++)
			{
				var rule = output[index];
				// The main layer is always on, so nothing switches it. What a value follows counts like a condition.
				int[] nodes =
				[
					..rule.When.Value is Layer layer ? LayerId(layer) is > 0 and var mode ? [modes[mode]] : [] : NodesOf(rule.When.Value),
					..NodesOf(rule.Along),
				];
				// On the way from one end to the other, it is still the same state that it sets.
				foreach (var state in rule.Values.Select(output.Of.OutsideOf).OfType<CircleControl>().Distinct())
				{
					foreach (var node in nodes)
					{
						check.Shows(node, check.AddControl(state));
					}
				}
			}
		}

		return [..check.Find([..readBack.Select(static control => ControlOf(control).Id)], out _).Select(static found => found.Circle)];

		int PartOf(object source)
		{
			if (!parts.TryGetValue(source, out var part))
			{
				var name = source.ToString() ?? source.GetType().Name;
				part = check.AddPart(name, name);
				parts.Add(source, part);
			}

			return part;
		}

		IEnumerable<int> NodesOf(object? source)
		{
			switch (source)
			{
				case KeyBinding key:
					return [check.AddControl(CircleControl.Of(key.Key))];
				case MouseButtonBinding button:
					return [check.AddControl(CircleControl.Of((OutputMouseButton)button.Button.Index))];
				case MouseAxisBinding mouse:
					return [check.AddControl(CircleControl.Of(mouse.Axis)), ..NodesOf(mouse.Recenter)];
				case ButtonBinding button when OutputOf(button.DeviceId) is { } output:
					return [check.AddControl(CircleControl.OfOutput($"{output}", $"output {output}", button.ButtonNumber))];
				case HatBinding hat when OutputOf(hat.DeviceId) is { } output:
					return [check.AddControl(CircleControl.OfOutputHat($"{output}", $"output {output}", hat.HatNumber))];
				case AxisBinding axis when OutputOf(axis.DeviceId) is { } output:
					return [check.AddControl(CircleControl.OfOutput($"{output}", $"output {output}", axis.Axis))];
				case ComputedAxisBinding binding:
					return NodesOf(binding.Source);
				case LayerState active:
					// The main one is always on, so nothing changes it.
					return LayerId(active.Layer) is > 0 and var mode ? [modes[mode]] : [];
				case IComputedAxisSource or IComputedValueSource or IComputedButtonSource or AxisZoneState or ToggleState or InvertedButton or CombinedState or ComparedState or RangeState or PressState:
					return
					[
						..readers.Contains(source) ? [PartOf(source)] : Array.Empty<int>(),
						..CircleControl.OfOutside(source) is { } state ? [check.AddControl(state)] : Array.Empty<int>(),
					];
				default:
					return [];
			}
		}

		void Switch(object source, int layer)
		{
			foreach (var node in NodesOf(source))
			{
				check.Switches(node, modes[layer]);
			}
		}

		void AddActions(ImmutableArray<IMacroAction> actions, Action<int> send, Action<int, bool> switchLayer)
		{
			foreach (var action in actions.IsDefault ? [] : actions)
			{
				foreach (var control in SentBy(action))
				{
					send(check.AddControl(control));
				}

				switch (action)
				{
					case Macros.ActivateLayerAction activate:
						switchLayer(LayerId(activate.Layer), true);
						break;
					case Macros.DeactivateLayerAction deactivate:
						switchLayer(LayerId(deactivate.Layer), false);
						break;
					case Macros.CycleLayersAction cycle:
						foreach (var layer in cycle.Layers)
						{
							switchLayer(LayerId(layer), true);
						}

						break;
					case Macros.BackToPreviousLayerAction:
						foreach (var layer in Choosable())
						{
							switchLayer(layer, true);
						}

						break;
				}
			}
		}
	}

	private bool CanBeSent(object? source) => source switch
	{
		KeyBinding or MouseButtonBinding or MouseAxisBinding or INamesOutsideState => true,
		ComputedAxisBinding binding => CanBeSent(binding.Source),
		InputBinding binding => OutputOf(binding.DeviceId) is not null,
		_ => false,
	};

	private uint? OutputOf(int deviceId) =>
		InputDevice(deviceId) is { } device && VirtualOutputProducts.TryGetOutput(device.ProductGuid, OutputDeviceIds, out var output) ? output : null;

	private static object? SourceOf(IRoute route) => route switch
	{
		ButtonToTargetRoute button => button.Source,
		AxisRoute axis => axis.Source,
		AxisZoneRoute zone => zone.Source,
		AxisToMouseRoute mouse => mouse.Source,
		AxisToScrollRoute scroll => scroll.Source,
		ButtonMacroRoute macro => macro.Binding,
		_ => null,
	};

	private static CircleControl ControlOf(ReadBackControl control) => control switch
	{
		Key key => CircleControl.Of(key),
		OutputMouseButton button => CircleControl.Of(button),
		MouseAxis axis => CircleControl.Of(axis),
		OutputButtonBinding button => Of(button),
		OutputAxisBinding axis => CircleControl.OfOutput($"{axis.OutputDeviceId}", $"output {axis.OutputDeviceId}", axis.Axis),
		OutputHatBinding hat => Of(hat),
		OutsideState state => CircleControl.OfOutside(state.Name.Trim()),
	};

	private static CircleControl Of(OutputButtonBinding button) =>
		CircleControl.OfOutput($"{button.OutputDeviceId}", $"output {button.OutputDeviceId}", button.ButtonNumber);

	private static CircleControl Of(OutputHatBinding hat) =>
		CircleControl.OfOutputHat($"{hat.OutputDeviceId}", $"output {hat.OutputDeviceId}", hat.HatNumber);

	private static CircleControl? SentBy(ButtonTarget target) => target switch
	{
		KeyTarget key => CircleControl.Of(key.Key),
		MouseButtonTarget button => CircleControl.Of(button.Button),
		OutputButtonBinding button => Of(button),
		OutputHatBinding hat => Of(hat),
		ScrollTarget scroll => CircleControl.Of(scroll.Axis),
		_ => CircleControl.OfOutside(target),
	};

	private static IEnumerable<CircleControl> MovesOf(MouseMoveTarget target)
	{
		var (x, y) = target.Velocity;
		return [..x == 0 ? [] : new[] { CircleControl.Of(MouseAxis.X) }, ..y == 0 ? [] : new[] { CircleControl.Of(MouseAxis.Y) }];
	}

	/// <summary>What a step presses or moves. One that lets go of something starts nothing.</summary>
	private static IEnumerable<CircleControl> SentBy(IMacroAction action)
	{
		switch (action)
		{
			case Macros.PressAction press:
				return [Of(press.Button)];
			case Macros.KeyAction { Down: true } key:
				return [CircleControl.Of(key.Key)];
			case Macros.MouseButtonAction { Down: true } button:
				return [CircleControl.Of(button.Button)];
			case Macros.ScrollAction scroll when CircleControl.Of(scroll.Axis) is { } wheel:
				return [wheel];
			case Macros.MoveMouseAction move:
				return [..move.Dx == 0 ? [] : new[] { CircleControl.Of(MouseAxis.X) }, ..move.Dy == 0 ? [] : new[] { CircleControl.Of(MouseAxis.Y) }];
			case Macros.MoveMouseToAction:
				return [CircleControl.Of(MouseAxis.X), CircleControl.Of(MouseAxis.Y)];
			case Macros.MoveAxisAction { Axis: var axis }:
				return [CircleControl.OfOutput($"{axis.OutputDeviceId}", $"output {axis.OutputDeviceId}", axis.Axis)];
			case Macros.TargetAction { Down: true, Target: MouseMoveTarget target }:
				return MovesOf(target);
			case Macros.TargetAction { Down: true } press:
				return SentBy(press.Target) is { } sent ? [sent] : [];
			case Macros.TargetAction or Macros.ReleaseAction or Macros.KeyAction or Macros.MouseButtonAction or Macros.ScrollAction:
				return [];
			default:
				// A step written by somebody else at least says which output buttons it uses.
				var outputs = new List<OutputButtonBinding>();
				action.FillOutputs(outputs);
				var targets = new List<ButtonTarget>();
				action.FillTargets(targets);
				return outputs.Select(Of).Concat(targets.Select(SentBy).OfType<CircleControl>()).Concat(CircleControl.OfOutside(action) is { } set ? [set] : []);
		}
	}
}

/// <summary>Remembers what was opened, so that a Build that fails can close it.</summary>
internal sealed class TrackingHostInput(IHostInputFactory hostInput) : IHostInputFactory, IDisposable
{
	private readonly List<IDisposable> _Opened = [];

	public MouseDevice? OpenMouse() => Track(hostInput.OpenMouse());

	public KeyboardDevice? OpenKeyboard() => Track(hostInput.OpenKeyboard());

	public IRuntimeCondition? OpenProcessCondition(ProcessCondition condition) => Track(hostInput.OpenProcessCondition(condition));

	public IRuntimeCondition? OpenProcessCondition(ProcessCondition condition, EventWaitHandle changed) =>
		Track(hostInput.OpenProcessCondition(condition, changed));

	public bool KnowsWindowInFront => hostInput.KnowsWindowInFront;

	private T? Track<T>(T? opened) where T : class, IDisposable
	{
		if (opened is not null)
		{
			_Opened.Add(opened);
		}

		return opened;
	}

	/// <summary>Only for a Build that fails. After one that doesn't, all of it belongs to the runtime.</summary>
	public void Dispose()
	{
		foreach (var opened in _Opened)
		{
			opened.Dispose();
		}
	}
}
