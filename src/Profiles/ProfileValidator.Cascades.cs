using System.Text.Json;
using Collections.Pooled;

namespace SharpSticks.Profiles;

// Modes that switch to each other, and what the profile sends and reads back itself.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		private const string UnusedMark = "This is marked as read back, but nothing leads back through it. Remove the mark.";

		private readonly ImmutableArray<ReadBackDto> _ReadBack = profile.Document.ReadBack.OrEmpty();

		/// <param name="Mode">The place in <see cref="_Layers"/>, or null for one that doesn't exist.</param>
		private sealed record ModeActions(int Mode, ImmutableArray<MacroActionDto> Actions, bool IsLeaving, string Path);

		private IEnumerable<ModeActions> ActionsOfModes()
		{
			for (var index = 0; index < _Layers.Length; index++)
			{
				yield return new(index, _Layers[index].OnActivated.OrEmpty(), false, $"layers[{index}].onActivated");
				yield return new(index, _Layers[index].OnDeactivated.OrEmpty(), true, $"layers[{index}].onDeactivated");
			}
		}

		private int ModeOf(string? id)
		{
			if (_LayerPlaces is null)
			{
				_LayerPlaces = new(_Layers.Length, ProfileIds.Comparer);
				for (var index = 0; index < _Layers.Length; index++)
				{
					_LayerPlaces.TryAdd(_Layers[index].Id, index);
				}
			}

			return id is not null && _LayerPlaces.TryGetValue(id, out var place) ? place : -1;
		}

		private void CheckModes()
		{
			// Their bases have to be fine to follow them.
			if (_Problems.Any(static problem => problem.Severity == ProblemSeverity.Error && problem.Code.StartsWith("layer.", StringComparison.Ordinal)))
			{
				return;
			}

			// The main one is the first there, wherever the file has it.
			var main = ModeOf(LayerDto.MainId);
			int[] order = [main, ..Enumerable.Range(0, _Layers.Length).Where(index => index != main)];
			var found = ModeCircles.Find(
			[
				..order.Select(index => new CircleMode
				{
					Id = _Layers[index].Id, Name = NameOf(_Layers[index]),
					Base = index == main ? -1 : Number(_Layers[index].Base ?? LayerDto.MainId),
					OnEnter = [..Steps(_Layers[index].OnActivated.OrEmpty())],
					OnLeave = [..Steps(_Layers[index].OnDeactivated.OrEmpty())],
				}),
			]);
			foreach (var circle in found)
			{
				Report(circle, $"layers[{ModeOf(circle.Ids[0])}]");
			}

			var controls = _Document.LayerControls.OrEmpty();
			for (var index = 0; index < controls.Length; index++)
			{
				if (controls[index] is HoldLayerDto hold && ModeOf(hold.Layer) is >= 0 and var held && !ProfileIds.IsMain(hold.Layer)
				    && HeldModes.Find(_Layers[held].Id, NameOf(_Layers[held]), hold.Inverted == true ? HeldModes.Part.Not(PartOf(hold.Source, held)) : PartOf(hold.Source, held)) is { } circle)
				{
					Report(circle, $"layerControls[{index}]");
				}
			}

			int Number(string id) => Array.IndexOf(order, ModeOf(id));

			IEnumerable<ModeStep> Steps(ImmutableArray<MacroActionDto> actions)
			{
				foreach (var action in actions)
				{
					switch (action)
					{
						case ActivateLayerDto activate:
							yield return new(ModeStepKind.Activate, [Number(activate.Layer)]);
							break;
						case DeactivateLayerDto deactivate:
							yield return new(ModeStepKind.Deactivate, [Number(deactivate.Layer)]);
							break;
						case CycleLayersActionDto cycle:
							yield return new(ModeStepKind.Cycle, [..cycle.Layers.Select(Number)]);
							break;
						case PreviousLayerActionDto:
							yield return new(ModeStepKind.Back, []);
							break;
						case WaitDto or WaitHeldDto or WaitForPressDto or WaitForReleaseDto or PlaySoundDto { WaitForEnd: true } or SayDto { WaitForEnd: true } or CustomActionDto:
							yield return new(ModeStepKind.Wait, []);
							break;
					}
				}
			}
		}

		/// <summary>What holds a mode, also through states.</summary>
		/// <param name="source">What the profile has for it.</param>
		/// <param name="held">The mode.</param>
		private HeldModes.Part PartOf(ButtonSourceDto source, int held)
		{
			// Null while it is being made: a state that contains itself is reported elsewhere.
			var states = new Dictionary<string, HeldModes.Part?>(ProfileIds.Comparer);
			return Of(source);

			HeldModes.Part Of(ButtonSourceDto part)
			{
				switch (part)
				{
					case LayerSourceDto mode when ProfileIds.IsMain(mode.Layer):
						return HeldModes.Part.Always;
					case LayerSourceDto mode when ModeOf(mode.Layer) is >= 0 and var place:
						return HeldModes.Part.Of(new HeldModes.Read(_Layers[place].Id, NameOf(_Layers[place]), WithBases(held).Contains(place)));
					case NotSourceDto not:
						return HeldModes.Part.Not(Of(not.Source));
					// On and off together with what it is around, only later. All other ways to press need a new press.
					case PressSourceDto { How: PressHow.HeldFor } press:
						return Of(press.Source);
					case GroupSourceDto group:
						return HeldModes.Part.Of(group.Of, group.Parts.OrEmpty().Select(Of));
					case ComputedButtonSourceDto computed when _Computed.TryGetValue(computed.Source, out var state):
						if (states.TryGetValue(computed.Source, out var known))
						{
							return known ?? HeldModes.Part.Of(computed);
						}

						states[computed.Source] = null;
						var inner = state is { Type: BuiltInSources.Expression, Package: null } ? BuiltInSources.ConditionIn(state) : BuiltInSources.Underlying(state);
						var made = inner is null ? HeldModes.Part.Of(computed) : state.Inverted == true ? HeldModes.Part.Not(Of(inner)) : Of(inner);
						states[computed.Source] = made;
						return made;
					default:
						return HeldModes.Part.Of(part);
				}
			}
		}

		private void Report(FoundCircle circle, string path) =>
			_Problems.Add(new()
			{
				Severity = circle.IsCertain ? ProblemSeverity.Error : ProblemSeverity.Warning, Code = circle.Code, Path = path,
				Message = circle.Text, Ids = circle.Ids,
			});

		/// <summary>A route of the main mode that keeps its own key or mouse button pressed. In another mode it can end with the mode.</summary>
		private bool IsRouteToItself(RouteDto route, out CircleControl control)
		{
			control = null!;
			if (route is not ButtonRouteDto button || !ProfileIds.IsMain(button.Layer))
			{
				return false;
			}

			// Not for an output: the device that is read may be another program's.
			var source = BuiltInSources.Resolve(button.Source, _Computed);
			if (source is not (KeySourceDto or MouseButtonSourceDto) || ReadBy(source) is not { } read || SentBy(button.Target) is not { } sent || read.Id != sent.Id)
			{
				return false;
			}

			control = sent;
			return true;
		}

		private void CheckCascades()
		{
			for (var index = 0; index < _Routes.Length; index++)
			{
				if (IsRouteToItself(_Routes[index], out var control))
				{
					Error(FoundCircle.RouteSelf, $"routes[{index}]", CircleText.RouteSelf(control.Name));
				}
			}

			var readBack = new List<(string Id, string Path)>();
			for (var index = 0; index < _ReadBack.Length; index++)
			{
				if (ControlOf(_ReadBack[index], $"readBack[{index}]") is { } control)
				{
					readBack.Add((control.Id, $"readBack[{index}]"));
				}
			}

			// Nearly all profiles end here: they read nothing that they could send.
			var readsOutputs = profile.Devices.Keys.Any(alias => OutputOf(alias) is not null);
			var sendsInput = _Routes.Any(SendsInput) || ActionsOfModes().Any(static steps => steps.Actions.Any(IsInput));
			if (!readsOutputs && !sendsInput && readBack.Count == 0)
			{
				return;
			}

			using var check = Cascades();
			var found = check.Find([..readBack.Select(static entry => entry.Id)], out var unused);
			foreach (var (circle, at) in found)
			{
				Report(circle, at);
			}

			foreach (var (id, path) in readBack)
			{
				if (unused.Contains(id))
				{
					Warning(ReadBackMarks.UnusedCode, path, UnusedMark);
				}
			}

			static bool SendsInput(RouteDto route) => route switch
			{
				AxisToMouseRouteDto or AxisToScrollRouteDto => true,
				ButtonRouteDto button => button.Target is not (OutputButtonTargetDto or OutputHatTargetDto or CustomButtonTargetDto),
				ZonesRouteDto zones => zones.Bound.Any(static zone => zone.Target is not (OutputButtonTargetDto or OutputHatTargetDto or CustomButtonTargetDto)),
				StepsRouteDto steps => ((ButtonTargetDto?[])[steps.More, steps.Less]).Any(static target => target is not (null or OutputButtonTargetDto or OutputHatTargetDto or CustomButtonTargetDto)),
				MacroRouteDto macro => macro.OnPress.OrEmpty().Any(IsInput) || macro.OnRelease.OrEmpty().Any(IsInput),
				_ => false,
			};

			static bool IsInput(MacroActionDto action) => action is PressKeyDto or PressMouseButtonDto or MoveMouseDto or MoveMouseToDto or ScrollDto;
		}

		private CascadeCheck Cascades()
		{
			var check = new CascadeCheck();
			var walker = new CascadeWalker(this, check);
			walker.AddParts();
			for (var index = 0; index < _Routes.Length; index++)
			{
				if (!IsRouteToItself(_Routes[index], out _))
				{
					walker.Add(_Routes[index], $"routes[{index}]");
				}
			}

			return check;
		}

		/// <summary>
		/// The output whose controls an input device reads. Only if that is certain: every vJoy device looks the same as
		/// an input, so with two outputs nobody knows which one it is.
		/// </summary>
		private string? OutputOf(string alias)
		{
			foreach (var identity in profile.Devices.GetValueOrDefault(alias)?.Identities?.Values ?? [])
			{
				if (identity.ProductGuid is { } product
				    && VirtualOutputProducts.TryGetOutput(product, [.._Outputs.Values.Select(static output => output.DeviceId)], out var deviceId))
				{
					return _Outputs.First(output => output.Value.DeviceId == deviceId).Key;
				}
			}

			return null;
		}

		private CircleControl OutputControl(string output, int button) => CircleControl.OfOutput(output, OutputName(output), button);
		private CircleControl OutputControl(string output, Axis axis) => CircleControl.OfOutput(output, OutputName(output), axis);
		private string OutputName(string output) => _Outputs.GetValueOrDefault(output)?.Name is { Length: > 0 } name ? name : output;

		private CircleControl? ReadBy(ButtonSourceDto source) => source switch
		{
			KeySourceDto key => CircleControl.Of(key.Key),
			MouseButtonSourceDto button => CircleControl.Of((OutputMouseButton)button.Button.Index),
			DeviceButtonSourceDto button when OutputOf(button.Device) is { } output => OutputControl(output, button.Button),
			HatSourceDto hat when OutputOf(hat.Device) is { } output => HatControl(output, hat.Hat, hat.Direction),
			_ => null,
		};

		private CircleControl? ReadBy(AxisSourceDto source) => source switch
		{
			MouseAxisSourceDto mouse => CircleControl.Of(mouse.Axis),
			DeviceAxisSourceDto axis when OutputOf(axis.Device) is { } output => OutputControl(output, axis.Axis),
			_ => null,
		};

		/// <summary>Also for a target that is several controls at once.</summary>
		private IEnumerable<CircleControl> AllSentBy(ButtonTargetDto target) => target switch
		{
			OutputHatTargetDto hat => HatControls(hat.Output, hat.Hat, hat.Direction),
			MouseMoveTargetDto move => MouseControls(move),
			_ => SentBy(target) is { } control ? [control] : [],
		};

		private CircleControl? SentBy(ButtonTargetDto target) => target switch
		{
			KeyTargetDto key => CircleControl.Of(key.Key),
			MouseButtonTargetDto button => CircleControl.Of(button.Button),
			OutputButtonTargetDto button => OutputControl(button.Output, button.Button),
			ScrollTargetDto scroll => CircleControl.Of(ScrollDirectionMap.Resolve(scroll.Direction, 1).Axis),
			CustomButtonTargetDto custom => _OutsideSet.GetValueOrDefault(custom),
			_ => null,
		};

		/// <summary>What a step presses or moves. One that lets go of something starts nothing.</summary>
		private IEnumerable<CircleControl> SentBy(MacroActionDto action)
		{
			switch (action)
			{
				case PressDto press:
					yield return OutputControl(press.Output, press.Button);
					break;
				case PressHatDto hat:
					foreach (var control in HatControls(hat.Output, hat.Hat, hat.Direction))
					{
						yield return control;
					}

					break;
				case MoveAxisDto move:
					yield return OutputControl(move.Output, move.Axis);
					break;
				case PressKeyDto key:
					yield return CircleControl.Of(key.Key);
					break;
				case PressMouseButtonDto button:
					yield return CircleControl.Of(button.Button);
					break;
				case ScrollDto scroll when CircleControl.Of(ScrollDirectionMap.Resolve(scroll.Direction, 1).Axis) is { } wheel:
					yield return wheel;
					break;
				case MoveMouseToDto:
					yield return CircleControl.Of(MouseAxis.X);
					yield return CircleControl.Of(MouseAxis.Y);
					break;
				case PressCustomDto press when _OutsideSet.TryGetValue(press.Target, out var state):
					yield return state;
					break;
				case CustomActionDto custom when _OutsideSetBySteps.TryGetValue(custom, out var states):
					foreach (var state in states)
					{
						yield return state;
					}

					break;
				case MoveMouseDto move:
					if (move.Dx != 0)
					{
						yield return CircleControl.Of(MouseAxis.X);
					}

					if (move.Dy != 0)
					{
						yield return CircleControl.Of(MouseAxis.Y);
					}

					break;
			}
		}

		private CircleControl? ControlOf(ReadBackDto entry, string path)
		{
			switch (entry)
			{
				case ReadBackKeyDto key:
					return CircleControl.Of(key.Key);
				case ReadBackMouseButtonDto button:
					return CircleControl.Of(button.Button);
				case ReadBackMouseAxisDto mouse:
					return CircleControl.Of(mouse.Axis);
				case ReadBackOutputButtonDto button:
					CheckOutputButton(button.Output, button.Button, path);
					return OutputControl(button.Output, button.Button);
				case ReadBackOutputAxisDto axis:
					CheckTarget(new AxisTargetDto { Output = axis.Output, Axis = axis.Axis }, path);
					return OutputControl(axis.Output, axis.Axis);
				case ReadBackOutputHatDto hat:
					CheckOutputHat(hat.Output, hat.Hat, hat.Direction, path);
					return HatControl(hat.Output, hat.Hat, hat.Direction);
				default:
					return null;
			}
		}

		/// <summary>Tells the check what leads to what. The links go from what is pressed to what that does.</summary>
		private sealed class CascadeWalker(Walker walker, CascadeCheck check)
		{
			private readonly Dictionary<string, int> _Computed = [];
			private readonly Dictionary<string, int> _Curves = [];
			private int[] _Modes = [];

			/// <summary>Everything but the routes.</summary>
			public void AddParts()
			{
				foreach (var (id, source) in walker._Computed)
				{
					_Computed.Add(id, check.AddPart(id, string.IsNullOrWhiteSpace(source.Name) ? id : source.Name));
				}

				foreach (var (id, curve) in walker._Curves)
				{
					_Curves.Add(id, check.AddPart(id, string.IsNullOrWhiteSpace(curve.Name) ? id : curve.Name));
				}

				_Modes = [..walker._Layers.Select(layer => check.AddMode(layer.Id, NameOf(layer)))];
				foreach (var (id, source) in walker._Computed)
				{
					foreach (var read in ReadsOf(CustomValueJson.ToElement(source.Settings)))
					{
						check.Reads(_Computed[id], read, $"computed.{id}");
					}

					if (walker._OutsideRead.TryGetValue(id, out var state))
					{
						check.Reads(_Computed[id], check.AddControl(state), $"computed.{id}");
					}
				}

				foreach (var (id, curve) in walker._Curves)
				{
					foreach (var read in ReadsOf(JsonSerializer.SerializeToElement(curve, ProfileJsonContext.Default.ModifierDto)))
					{
						check.Reads(_Curves[id], read, $"curves.{id}");
					}
				}

				for (var index = 0; index < walker._ValueOutputs.Length; index++)
				{
					if (walker._OutsideShown.TryGetValue(walker._ValueOutputs[index], out var states))
					{
						AddRules(walker._ValueOutputs[index].Rules.OrEmpty(), states, $"valueOutputs[{index}]");
					}
				}

				var controls = walker._Document.LayerControls.OrEmpty();
				for (var index = 0; index < controls.Length; index++)
				{
					ImmutableArray<string> modes = controls[index] switch
					{
						HoldLayerDto hold => [hold.Layer],
						CycleLayersDto cycle => cycle.Layers.OrEmpty(),
						_ => [],
					};
					foreach (var source in SourcesOf(controls[index].Source))
					{
						foreach (var mode in modes.Select(walker.ModeOf).Where(static mode => mode >= 0))
						{
							check.Switches(source, _Modes[mode], at: $"layerControls[{index}]");
						}
					}
				}

				for (var index = 0; index < walker._Layers.Length; index++)
				{
					// The main mode is always on.
					if (walker.ModeOf(walker._Layers[index].Base) is >= 0 and var mode && mode != index && !ProfileIds.IsMain(walker._Layers[mode].Id))
					{
						check.Includes(_Modes[index], _Modes[mode], $"layers[{index}]");
					}
				}

				foreach (var (mode, actions, isLeaving, path) in walker.ActionsOfModes())
				{
					// Its steps only run once.
					if (ProfileIds.IsMain(walker._Layers[mode].Id))
					{
						continue;
					}

					AddActions(actions, path, control => check.Sends(_Modes[mode], control, isLeaving, path), (other, isOn) =>
					{
						if (isOn && other != mode)
						{
							check.Enters(_Modes[mode], _Modes[other], path);
						}
					});
				}
			}

			private void AddRules(ImmutableArray<OutputRuleDto> rules, CircleControl?[] states, string path)
			{
				for (var rule = 0; rule < rules.Length; rule++)
				{
					if (states[rule] is not { } state)
					{
						continue;
					}

					IEnumerable<int> from = rules[rule].When switch
					{
						InputConditionDto input => SourcesOf(input.Source),
						// The main mode is always on.
						LayerConditionDto mode when !ProfileIds.IsMain(mode.Layer) && walker.ModeOf(mode.Layer) is >= 0 and var place => [_Modes[place]],
						_ => [],
					};
					if (rules[rule].Along is { } along)
					{
						from = from.Concat(ReadsOf(JsonSerializer.SerializeToElement(along, ProfileJsonContext.Default.AxisSourceDto)));
					}

					foreach (var node in from)
					{
						check.Shows(node, check.AddControl(state), $"{path}.rules[{rule}]");
					}
				}
			}

			public void Add(RouteDto route, string path)
			{
				var sources = route switch
				{
					ButtonRouteDto button => SourcesOf(button.Source),
					// Its outputs have other names than "target".
					StepsRouteDto steps => ReadsOf(ToJson(steps.Source)),
					// Everything it reads, with its modifiers. What it writes to has another shape, except for these.
					_ => ReadsOf(JsonSerializer.SerializeToElement(route, ProfileJsonContext.Default.RouteDto), isRoute: true),
				};
				if (sources.Count == 0)
				{
					return;
				}

				var home = walker.ModeOf(route.Layer);
				foreach (var control in ControlsOf(route))
				{
					Send(check.AddControl(control));
				}

				if (route is not MacroRouteDto macro)
				{
					return;
				}

				foreach (var actions in new[] { macro.OnPress.OrEmpty(), macro.OnRelease.OrEmpty() })
				{
					AddActions(actions, path, Send, (mode, isOn) =>
					{
						foreach (var source in sources)
						{
							check.Switches(source, _Modes[mode], isOn, path);
							// It only runs while its own mode is on, so that one ends.
							if (isOn && home >= 0 && home != mode && !ProfileIds.IsMain(route.Layer))
							{
								check.Switches(source, _Modes[home], isOn: false, path);
							}
						}
					});
				}

				void Send(int control)
				{
					foreach (var source in sources)
					{
						check.Sends(source, control, at: path);
					}
				}
			}

			private IEnumerable<CircleControl> ControlsOf(RouteDto route)
			{
				switch (route)
				{
					case ButtonRouteDto button:
						return walker.AllSentBy(button.Target);
					case ZonesRouteDto zones:
						return zones.Bound.SelectMany(zone => walker.AllSentBy(zone.Target!));
					case StepsRouteDto steps:
						return ((ButtonTargetDto?[])[steps.More, steps.Less]).OfType<ButtonTargetDto>().SelectMany(walker.AllSentBy);
					case AxisToMouseRouteDto mouse:
						return [CircleControl.Of(mouse.Direction)];
					case AxisToScrollRouteDto scroll when CircleControl.Of(scroll.Axis) is { } wheel:
						return [wheel];
					default:
						return AxisTargets(route).Select(target => walker.OutputControl(target.Target.Output, target.Target.Axis));
				}
			}

			private void AddActions(ImmutableArray<MacroActionDto> actions, string path, Action<int> send, Action<int, bool> switchMode)
			{
				foreach (var action in actions)
				{
					foreach (var control in walker.SentBy(action))
					{
						send(check.AddControl(control));
					}

					switch (action)
					{
						case ActivateLayerDto activate:
							Switch(activate.Layer, isOn: true);
							break;
						case DeactivateLayerDto deactivate:
							Switch(deactivate.Layer, isOn: false);
							break;
						case CycleLayersActionDto cycle:
							foreach (var layer in cycle.Layers.OrEmpty())
							{
								Switch(layer, isOn: true);
							}

							break;
					}
				}

				void Switch(string layer, bool isOn)
				{
					if (walker.ModeOf(layer) is >= 0 and var mode)
					{
						switchMode(mode, isOn);
					}
				}
			}

			private List<int> SourcesOf(ButtonSourceDto source) =>
				ReadsOf(JsonSerializer.SerializeToElement(source, ProfileJsonContext.Default.ButtonSourceDto));

			/// <summary>
			/// Every input and curve in there. Looks at the JSON, because the settings of a custom type can have them anywhere.
			/// </summary>
			private List<int> ReadsOf(JsonElement value, bool isRoute = false)
			{
				var reads = new List<int>();
				Walk(value, isRoute);
				return reads;

				void Walk(JsonElement element, bool isOutermost)
				{
					CircleWork.Steps++;
					switch (element.ValueKind)
					{
						case JsonValueKind.Array:
							foreach (var item in element.EnumerateArray())
							{
								Walk(item, false);
							}

							break;
						case JsonValueKind.Object:
							if (!isOutermost)
							{
								AddRead(element);
							}

							foreach (var property in element.EnumerateObject())
							{
								// Targets look like sources.
								if (!isRoute || property.Name != "target")
								{
									Walk(property.Value, false);
								}
							}

							break;
					}
				}

				void AddRead(JsonElement element)
				{
					if (StringIn(element, "curve") is { } reference && _Curves.TryGetValue(reference, out var curve))
					{
						reads.Add(curve);
					}

					switch (StringIn(element, ProfileJson.Discriminator))
					{
						case ComputedSourceDto.Kind when StringIn(element, "source") is { } id && _Computed.TryGetValue(id, out var source):
							reads.Add(source);
							break;
						// The main mode is always on.
						case LayerSourceDto.Kind when StringIn(element, "layer") is { } layer && !ProfileIds.IsMain(layer) && walker.ModeOf(layer) is >= 0 and var mode:
							reads.Add(_Modes[mode]);
							break;
						case "key" or "mouseButton" or "button" or "hat" when Read(ProfileJsonContext.Default.ButtonSourceDto) is { } button && walker.ReadBy(button) is { } control:
							reads.Add(check.AddControl(control));
							break;
						case "axis" or "mouseAxis" when Read(ProfileJsonContext.Default.AxisSourceDto) is { } axis && walker.ReadBy(axis) is { } control:
							reads.Add(check.AddControl(control));
							break;
					}

					T? Read<T>(System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
					{
						try
						{
							return CustomValueJson.Read(element, type);
						}
						catch (Exception exception) when (exception is JsonException or ProfileException)
						{
							// It only looks like a source, or it is reported where it is.
							return null;
						}
					}
				}
			}
		}

		/// <summary>A text in an object. Null if there is none.</summary>
		private static string? StringIn(JsonElement value, string name) =>
			value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
	}
}
