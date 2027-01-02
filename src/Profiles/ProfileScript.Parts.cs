using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

// Routes and what they are made of. Each part does what ProfileCompiler makes of it.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private IEnumerable<string> Route(RouteDto route)
		{
			string[] routes = [..Unlayered(route)];
			string[]? replaces = route.Replaces is null ? null : [..route.Replaces.OrEmpty().SelectMany(References)];
			var bound = (route as ZonesRouteDto)?.Bound ?? [];
			for (var index = 0; index < routes.Length; index++)
			{
				var id = bound.IsEmpty ? route.Id : bound[index].Id;
				var isNamed = _NamedRoutes.Contains(route.Id) || _NamedRoutes.Contains(id);
				var isMain = ProfileIds.IsMain(route.Layer);
				if (isMain && !isNamed)
				{
					yield return routes[index];
					continue;
				}

				yield return routes[index] + $".In({(isMain ? "Layer.Main" : LayerVariable(route.Layer))})"
					+ (replaces is null ? null : $".Replacing({string.Join(", ", replaces)})")
					+ (isNamed ? $" with {{ Id = {ScriptNames.Literal(id)} }}" : null);
			}
		}

		/// <summary>What else the zones of a route are: states, also if nothing uses them. Of one that is nothing yet, a comment has the edges.</summary>
		private IEnumerable<string> Zones(RouteDto route)
		{
			foreach (var zone in (route as ZonesRouteDto)?.Zones.OrEmpty() ?? [])
			{
				if (zone.State is { } state && _Document.Computed?.ContainsKey(state) == true)
				{
					foreach (var problem in Try(() => { Computed(state); return []; }, $"the state “{state}”"))
					{
						yield return problem!;
					}
				}
				else if (zone.Target is null)
				{
					var note = $"The zone from {ScriptNames.Number(zone.Min)} to {ScriptNames.Number(zone.Max)} of the route “{route.Id}” has no output yet, so the script has nothing for it.";
					_Notes.Add(note);
					yield return "//TODO: " + ScriptNames.Comment(note);
				}
			}
		}

		private IEnumerable<string> Unlayered(RouteDto route) => route switch
		{
			ButtonRouteDto button => [$"{Source(button.Source)}.RouteTo({Target(button.Target)})"],
			AxisRouteDto axis =>
			[
				Call(Source(axis.Source, AxisReading.HasSettings(axis.Scale, axis.Offset)) + ".RouteTo", Target(axis.Target),
					Argument("scale", axis.Scale), Argument("offset", axis.Offset), Argument("modifier", Modifier(axis.Modifier))),
			],
			ZonesRouteDto zones => zones.Bound.Select(zone => Zone(zones.Source, zone, zone.Target!)),
			AxisToMouseRouteDto mouse =>
			[
				Call(Source(mouse.Source, hasRouteSettings: false) + ".RouteToMouse", $"MouseDirection.{mouse.Direction}",
					Argument("sensitivity", mouse.Sensitivity), Argument("modifier", Modifier(mouse.Modifier))),
			],
			AxisToScrollRouteDto scroll =>
			[
				Call(Source(scroll.Source, hasRouteSettings: false) + ".RouteToScroll", $"ScrollAxis.{scroll.Axis}",
					scroll.Unit is { } unit ? $"unit: MouseScrollUnit.{unit}" : null,
					Argument("sensitivity", scroll.Sensitivity), Argument("modifier", Modifier(scroll.Modifier))),
			],
			MacroRouteDto macro =>
			[
				Create("ButtonMacroRoute",
					[
						Setting("Name", macro.Name is { } name ? ScriptNames.Literal(name) : null),
						Setting("Binding", Source(macro.Source)),
						Setting("OnPress", ActionList(macro.OnPress)),
						Setting("OnRelease", ActionList(macro.OnRelease)),
						Option("Reentry", macro.Reentry),
						..MacroMore(macro),
					]),
			],
			MergedAxisRouteDto merged =>
			[
				Source(merged.First) + $".MergeWith({Source(merged.Second)}, new()" + Braces(
					Setting("OutputBinding", Target(merged.Target)),
					Setting("First", AxisOptions(merged.First)),
					Setting("Second", AxisOptions(merged.Second)),
					Option("Mode", merged.Mode),
					Setting("Modifier", Modifier(merged.Modifier))) + ")",
			],
			FineAxisRouteDto fine => [FineAxis(fine)],
			AbsoluteRelativeRouteDto relative => [AbsoluteRelative(relative)],
			SplitAxisRouteDto split => split.SendsNothing() ? [] : [Split(split)],
			StepsRouteDto steps => steps.SendsNothing() ? [] : [Steps(steps)],
			// Its note is at the start of the script.
			UnsupportedRouteDto { Why: not null } => [],
			_ => throw Unknown(route),
		};

		private string Zone(AxisSourceDto source, ZoneDto zone, ButtonTargetDto target)
		{
			var options = Braces(
				Setting("IncludeMax", zone.IncludeMax),
				Setting("Inverted", zone.Inverted),
				Option("Mode", zone.Mode),
				Duration("PulseDuration", zone.PulseMs),
				Setting("Settings", ChosenSettings(zone.Settings)),
				Entry(zone));
			return Call(Source(source, hasRouteSettings: true) + ".RouteWhenInRange", ScriptNames.Number(zone.Min), ScriptNames.Number(zone.Max),
				Target(target), options.Length > 0 ? "new()" + options : null);
		}

		private string Source(MergedInputDto input) => Source(input.Source, AxisReading.HasSettings(input.Scale, input.Offset));

		private string? AxisOptions(MergedInputDto input) => Braces(
			Setting("Scale", input.Scale),
			Setting("Offset", input.Offset),
			Setting("Modifier", Modifier(input.Modifier))) is { Length: > 0 } settings ? "new()" + settings : null;

		private string FineAxis(FineAxisRouteDto fine) => Source(fine.Source, AxisReading.HasSettings(fine.Scale, fine.Offset))
			+ ".RouteWithFineAxis(new()" + Braces(
				Setting("CoarseAxis", Target(fine.Coarse)),
				Setting("FineAxis", Target(fine.Fine)),
				Setting("FineAxisScale", fine.FineScale),
				Setting("SwitchAxes", ModifierList(fine.SwitchAxes.OrEmpty())),
				Setting("SwitchThreshold", fine.SwitchThreshold),
				Option("Overflow", fine.Overflow),
				Setting("FineDeadzone", fine.FineDeadzone),
				Setting("Hysteresis", fine.Hysteresis),
				Setting("Scale", fine.Scale),
				Setting("Offset", fine.Offset),
				Setting("Modifier", Modifier(fine.Modifier))) + ")";

		private string Split(SplitAxisRouteDto split) => Source(split.Source, split.HasPositions)
			+ ".SplitIntoHalves(new()" + Braces(
				Setting("Lower", Half(split.Lower)),
				Setting("Upper", Half(split.Upper)),
				Setting("SplitAt", split.SplitAt),
				Setting("Gap", split.Gap),
				Option("Travel", split.Travel)) + ")";

		private string? Half(SplitHalfDto half) => half.Target is not { } target ? null : "new()" + Braces(
			Setting("OutputBinding", Target(target)),
			Setting("Modifier", Modifier(half.Modifier)),
			Setting("Invert", half.Invert));

		/// <summary>A half that moves nothing yet is no part of a script, so a comment says that there is one.</summary>
		private IEnumerable<string> HalvesWithoutOutput(SplitAxisRouteDto split)
		{
			foreach (var (half, name) in ((SplitHalfDto, string)[])[(split.Lower, "lower"), (split.Upper, "upper")])
			{
				if (half.Target is null)
				{
					var note = $"The {name} half of the route “{split.Id}” has no output yet, so the script has nothing for it.";
					_Notes.Add(note);
					yield return "//TODO: " + ScriptNames.Comment(note);
				}
			}
		}

		private string AbsoluteRelative(AbsoluteRelativeRouteDto dto) => Source(dto.Source, hasRouteSettings: false)
			+ ".RouteAbsoluteRelative(new()" + Braces(
				Setting("IncreaseAxis", Target(dto.Increase)),
				Setting("DecreaseAxis", Target(dto.Decrease)),
				Setting("SourceInputMinimum", dto.SourceInputMinimum),
				Setting("SourceInputMaximum", dto.SourceInputMaximum),
				Setting("ResetWhileInputAtMinimum", dto.ResetWhileInputAtMinimum),
				Duration("ResumeDelayAfterMinimum", dto.ResumeDelayAfterMinimumMs),
				Setting("IncreaseRestPosition", dto.IncreaseRestPosition),
				Setting("DecreaseRestPosition", dto.DecreaseRestPosition),
				Setting("Minimum", dto.Minimum),
				Setting("Maximum", dto.Maximum),
				Setting("InitialValue", dto.InitialValue),
				Setting("Gain", dto.Gain),
				Setting("TargetVelocityFeedForward", dto.TargetVelocityFeedForward),
				Duration("TargetVelocitySmoothingTimeConstant", dto.TargetVelocitySmoothingMs),
				Setting("TargetVelocityDeadband", dto.TargetVelocityDeadband),
				Duration("TargetPositionSmoothingTimeConstant", dto.TargetPositionSmoothingMs),
				Setting("SuppressOpposingPulseUntilSourceReverses", dto.SuppressOpposingPulseUntilSourceReverses),
				Duration("DirectionReversalBoostTime", dto.DirectionReversalBoostMs),
				Setting("IncreaseResponseDeadzone", dto.IncreaseResponseDeadzone),
				Setting("DecreaseResponseDeadzone", dto.DecreaseResponseDeadzone),
				Setting("IncreaseResponseExponent", dto.IncreaseResponseExponent),
				Setting("DecreaseResponseExponent", dto.DecreaseResponseExponent),
				Duration("IncreaseResponseTimeConstant", dto.IncreaseResponseMs),
				Duration("DecreaseResponseTimeConstant", dto.DecreaseResponseMs),
				Setting("MaxOutput", dto.MaxOutput),
				Setting("MinOutput", dto.MinOutput),
				Setting("ErrorTolerance", dto.ErrorTolerance),
				Duration("IncreaseEdgeHoldTime", dto.IncreaseEdgeHoldMs),
				Duration("DecreaseEdgeHoldTime", dto.DecreaseEdgeHoldMs),
				Duration("OutputRiseTime", dto.OutputRiseMs),
				Duration("OutputFallTime", dto.OutputFallMs),
				Duration("IncreaseTimeToFull", dto.IncreaseTimeToFullMs),
				Duration("DecreaseTimeToFull", dto.DecreaseTimeToFullMs)) + ")";

		private static string Call(string method, params ReadOnlySpan<string?> arguments)
		{
			var given = new List<string>();
			foreach (var argument in arguments)
			{
				if (argument is not null)
				{
					given.Add(argument);
				}
			}

			return $"{method}({string.Join(", ", given)})";
		}

		private static string? Argument(string name, string? value) => value is null ? null : $"{name}: {value}";
		private static string? Argument(string name, double? value) => value is { } number ? Argument(name, ScriptNames.Number(number)) : null;

		// ---- Inputs and outputs -----------------------------------------------------------------

		/// <summary>What the routes call an input or output. The same expression gets the same name.</summary>
		private string Shared(ScriptDevice device, string group, string expression, string name)
		{
			if (!_Controls.TryGetValue(expression, out var reference))
			{
				reference = device.Add(group, name, expression);
				_Controls.Add(expression, reference);
			}

			return reference;
		}

		private string Source(AxisSourceDto source, bool hasRouteSettings) => source switch
		{
			DeviceAxisSourceDto axis => Axis(axis, AxisReading.Of(profile.Devices, axis, hasRouteSettings)),
			MouseAxisSourceDto mouse => Create("MouseAxisBinding",
				Setting("Axis", $"MouseAxis.{mouse.Axis}"),
				Option("Mode", mouse.Mode),
				Setting("CountsPerUnit", mouse.CountsPerUnit),
				Setting("Invert", mouse.Invert),
				Setting("Recenter", mouse.Recenter is { } recenter ? Source(recenter) : null)),
			ComputedAxisSourceDto { Invert: null or false, Deadzone: null or 0 } computed => Computed(computed.Source),
			ComputedAxisSourceDto computed => Create("ComputedAxisBinding",
				Setting("Source", Computed(computed.Source)),
				Setting("Invert", computed.Invert),
				Setting("Deadzone", computed.Deadzone)),
			_ => throw Unknown(source),
		};

		private string ModifierAxis(AxisSourceDto source) => source is DeviceAxisSourceDto axis
			? Axis(axis, AxisReading.InModifier(profile.Devices, axis))
			: Source(source, hasRouteSettings: false);

		private string Axis(DeviceAxisSourceDto source, AxisReading reading)
		{
			var device = Device(source.Device);
			var entry = AxisReading.Entry(profile.Devices[source.Device], source.Axis);
			var expression = $"{device.Inner}.BindAxis(Axis.{source.Axis.ToStringFast()})"
				+ (reading.Mode == AxisMode.Signed ? null : $".WithMode(AxisMode.{reading.Mode})")
				+ (reading.Invert ? ".Invert()" : null)
				+ (source.Deadzone is { } deadzone and not 0 ? $".WithDeadzone({ScriptNames.Number(deadzone)})" : null)
				+ Ends(entry)
				+ entry?.Neutral switch
				{
					null => null,
					{ Kind: NeutralKind.Value } neutral => $".FallbackTo({ScriptNames.Number(neutral.Value ?? 0)})",
					var neutral => $".FallbackTo(AxisDefault.{neutral.Kind})",
				};
			return Shared(device, ScriptDevice.Axes, expression, entry?.Name ?? source.Axis.ToStringFast());
		}

		private ScriptDevice Device(string alias) => _Devices.GetValueOrDefault(alias) ?? throw Unknown($"the device “{alias}”");
		private ScriptDevice Output(string id) => _Outputs.GetValueOrDefault(id) ?? throw Unknown($"the output “{id}”");

		private string Source(ButtonSourceDto source) => source switch
		{
			DeviceButtonSourceDto button when Device(button.Device) is var device =>
				Shared(device, ScriptDevice.Buttons, string.Create(Invariant, $"{device.Inner}.BindButton({button.Button})"), NameOf(profile.Devices[button.Device].Buttons, button.Button)),
			HatSourceDto hat when Device(hat.Device) is var device =>
				Shared(device, ScriptDevice.Hats, string.Create(Invariant, $"{device.Inner}.BindHat({hat.Hat}, HatDirection.{hat.Direction})"), NameOf(profile.Devices[hat.Device].Hats, hat)),
			KeySourceDto key => $"Keyboard.Key({Key(key.Key)})",
			MouseButtonSourceDto mouse => ((NamedMouseButton)mouse.Button.Index).TryGetEnumName() is { } name ? $"Mouse.{name}" : $"Mouse.Button({Button(mouse.Button)})",
			ProcessSourceDto process => $"ProcessEvents.For({ScriptNames.Literal(process.Program)}).{process.Condition}",
			ComputedButtonSourceDto computed => Computed(computed.Source),
			ExpressionSourceDto expression => Expression(expression),
			PressSourceDto press => Press(press),
			_ => throw Unknown(source),
		};

		/// <summary>
		/// With operators. C# joins them from the left, so a group that starts with one of its own kind would become a part of it. Such
		/// a group is written with its name, as one with a single part is.
		/// </summary>
		private string Expression(ExpressionSourceDto expression)
		{
			switch (expression)
			{
				case GroupSourceDto { Parts: var parts } group:
					var isAll = group.Of is CombinationKind.All or CombinationKind.NotAll;
					if (parts.OrEmpty() is { Length: > 1 } several && !(several[0] is GroupSourceDto first && first.Of == (isAll ? CombinationKind.All : CombinationKind.Any)))
					{
						var joined = string.Join(isAll ? " & " : " | ", several.Select(part => part is GroupSourceDto { Of: CombinationKind.All or CombinationKind.Any } ? Bracketed(Source(part)) : Source(part)));
						return group.Of is CombinationKind.All or CombinationKind.Any ? joined : $"!({joined})";
					}

					return $"State.{group.Of}Of({string.Join(", ", parts.OrEmpty().Select(Source))})";
				case CompareSourceDto compare:
					var sign = compare.Sign switch
					{
						CompareSign.Less => "<", CompareSign.LessOrEqual => "<=", CompareSign.Greater => ">", CompareSign.GreaterOrEqual => ">=",
						// C# has == between two of them for itself.
						CompareSign.Equal when compare.Other is null => "==", CompareSign.NotEqual when compare.Other is null => "!=",
						CompareSign.Equal or CompareSign.NotEqual => "EqualTo",
						_ => throw new NotWrittenException("An axis can’t be compared like this."),
					};
					if (sign == "EqualTo")
					{
						return $"{(compare.Sign == CompareSign.NotEqual ? "!" : null)}{ModifierAxis(compare.Value)}.EqualTo({ModifierAxis(compare.Other!)})";
					}

					return $"{ModifierAxis(compare.Value)} {sign} {(compare.Other is { } other ? ModifierAxis(other) : ScriptNames.Number(compare.Number ?? 0.0))}";
				case RangeSourceDto range:
					return $"{ModifierAxis(range.Value)}.InRange({End(range.Lower)}, {End(range.Upper)}{(range.Lower.IsIncluded ? "" : ", includeLower: false")}{(range.Upper.IsIncluded ? "" : ", includeUpper: false")})";
				case LayerSourceDto mode:
					// What several places share comes before the modes.
					return ProfileIds.IsMain(mode.Layer) ? "Layer.Main.IsActive" : _DefinitionDepth > 0 ? $"new LayerState({LayerTitle(mode.Layer)})" : LayerVariable(mode.Layer) + ".IsActive";
				case NotSourceDto not:
					return "!" + Bracketed(Source(not.Source));
				default:
					throw Unknown(expression);
			}

			string End(RangeLimitDto limit) => limit.Other is { } other ? ModifierAxis(other) : ScriptNames.Number(limit.Number ?? 0.0);

			static string Bracketed(string code) => IsJoined(code) ? $"({code})" : code;
		}

		/// <summary>Whether something behind it, such as a method, would only be for its last part.</summary>
		private static bool IsJoined(string code)
		{
			var depth = 0;
			for (var index = 0; index < code.Length; index++)
			{
				switch (code[index])
				{
					case '"':
						for (index++; index < code.Length && code[index] != '"'; index++)
						{
							index += code[index] == '\\' ? 1 : 0;
						}

						break;
					case '(' or '[' or '{':
						depth++;
						break;
					case ')' or ']' or '}':
						depth--;
						break;
					case '&' or '|' or '<' or '>' or '=' or '!' when depth == 0 && index > 0 && code[index - 1] == ' ':
						return true;
					case '!' when index == 0:
						return true;
				}
			}

			return false;
		}

		private static string NameOf(ImmutableSortedDictionary<string, NamedControlDto>? names, int number)
		{
			var key = number.ToString(Invariant);
			return names?.GetValueOrDefault(key)?.Name is { Length: > 0 } name ? name : "button " + key;
		}

		private static string NameOf(ImmutableSortedDictionary<string, HatDto>? hats, HatSourceDto source) => NameOf(hats, source.Hat, source.Direction);

		private static string NameOf(ImmutableSortedDictionary<string, HatDto>? hats, int number, HatDirection direction)
		{
			var key = number.ToString(Invariant);
			var hat = hats?.GetValueOrDefault(key);
			return hat?.Directions?.GetValueOrDefault(HatDto.Key(direction))?.Name is { Length: > 0 } own ? own
				: $"{(hat?.Name is { Length: > 0 } name ? name : "hat " + key)} {direction}";
		}

		private static string Key(Key key) => ((NamedKey)key.Code).TryGetEnumName() is { } name
			? $"NamedKey.{name}"
			: string.Create(Invariant, $"new Key(0x{key.Code:X})");

		private static string Button(MouseButton button) => ((NamedMouseButton)button.Index).TryGetEnumName() is { } name
			? $"NamedMouseButton.{name}"
			: string.Create(Invariant, $"new MouseButton({button.Index})");

		private string Target(AxisTargetDto target)
		{
			var output = Output(target.Output);
			var name = _Document.Outputs![target.Output].AxisNames?.FirstOrDefault(entry =>
				ControlNames.TryParseAxis(entry.Key, out var axis) && axis == target.Axis).Value;
			return Shared(output, ScriptDevice.Axes, $"{output.Inner}.BindAxis(Axis.{target.Axis.ToStringFast()})", name ?? target.Axis.ToStringFast());
		}

		private string OutputButton(string id, int number)
		{
			var key = number.ToString(Invariant);
			var output = Output(id);
			return Shared(output, ScriptDevice.Buttons, $"{output.Inner}.BindButton({key})", _Document.Outputs![id].ButtonNames?.GetValueOrDefault(key) ?? "button " + key);
		}

		private string Target(ButtonTargetDto target) => target switch
		{
			OutputButtonTargetDto button => OutputButton(button.Output, button.Button),
			KeyTargetDto key => $"new KeyTarget({Key(key.Key)})",
			MouseButtonTargetDto mouse => $"new MouseButtonTarget {{ Button = OutputMouseButton.{mouse.Button} }}",
			ScrollTargetDto scroll => "ScrollTarget.Towards" + Scroll(scroll.Direction, scroll.Amount, scroll.Unit),
			OutputHatTargetDto hat => OutputHat(hat.Output, hat.Hat, hat.Direction),
			MouseMoveTargetDto move => MouseMove(move),
			CustomButtonTargetDto custom => Custom(custom),
			_ => throw Unknown(target),
		};

		private string ReadBack(ReadBackDto entry) => entry switch
		{
			ReadBackKeyDto key => Key(key.Key),
			ReadBackMouseButtonDto button => $"OutputMouseButton.{button.Button}",
			ReadBackMouseAxisDto axis => $"MouseAxis.{axis.Axis}",
			ReadBackOutputButtonDto button => OutputButton(button.Output, button.Button),
			ReadBackOutputAxisDto axis => Target(new AxisTargetDto { Output = axis.Output, Axis = axis.Axis }),
			ReadBackOutputHatDto hat => OutputHat(hat.Output, hat.Hat, hat.Direction),
			ReadBackOutsideDto outside => $"new OutsideState({ScriptNames.Literal(outside.State)})",
			_ => throw Unknown(entry),
		};

		private static string Scroll(ScrollDirection direction, int? amount, MouseScrollUnit? unit) =>
			string.Create(Invariant, $"(ScrollDirection.{direction}, {amount ?? 1}, MouseScrollUnit.{unit ?? MouseScrollUnit.Notch})");

		// ---- Modifiers --------------------------------------------------------------------------

		private string? Modifier(ModifierDto? modifier) => modifier switch
		{
			null => null,
			CurveReferenceDto reference => Curve(reference.Curve),
			CurveDto curve => Create("AxisCurve",
				Setting("Max", curve.Max),
				Setting("Exponent", curve.Exponent),
				Setting("LinearShare", curve.LinearShare),
				Setting("Saturation", curve.Saturation)),
			BlendedCurveDto blended => Create("BlendedAxisCurve",
				Setting("NormalCurve", Modifier(blended.Normal)),
				Setting("PrecisionCurve", Modifier(blended.Precision)),
				Setting("ModifierAxes", ModifierList(blended.Factors)),
				Setting("BlendFactorCurve", Modifier(blended.FactorCurve)),
				Setting("FactorLow", blended.FactorLow),
				Setting("FactorHigh", blended.FactorHigh),
				Setting("Stateful", blended.Stateful),
				Setting("RestThreshold", blended.RestThreshold),
				Duration("OffsetDecayTime", blended.OffsetDecayMs),
				Setting("OffsetFadeStart", blended.OffsetFadeStart),
				Setting("OffsetFadeEnd", blended.OffsetFadeEnd),
				Duration("LeverSmoothingTimeConstant", blended.LeverSmoothingMs)),
			SmoothingDto smoothing => Create("Smoothing",
				Duration("IgnoreSpikes", smoothing.IgnoreSpikesMs),
				Duration("Over", smoothing.OverMs),
				Setting("FollowFastMoves", smoothing.FollowFastMoves),
				Duration("Falling", smoothing.FallingMs),
				Duration("FullTravel", NoLimit(smoothing.FullTravelMs))),
			WhenPressedDto whenPressed => Create("WhenButtonPressedAxisModifier",
				Setting("Buttons", List(whenPressed.Buttons.OrEmpty().Select(Source))),
				Setting("WhenPressed", Modifier(whenPressed.Pressed)),
				Setting("WhenNotPressed", Modifier(whenPressed.NotPressed)),
				Option("Stateful", whenPressed.Stateful)),
			// The axis of a device is a modifier itself. A computed one is not.
			AxisValueDto { Modifier: null, Source: DeviceAxisSourceDto } value => ModifierAxis(value.Source),
			AxisValueDto value => Create("AxisBindingWithModifier",
				Setting("SourceAxis", ModifierAxis(value.Source)),
				Setting("Modifier", Modifier(value.Modifier) ?? "null")),
			ModifierChainDto chain => Create("ModifierChain", Setting("Steps", List(chain.Steps.OrEmpty().Select(step => Modifier(step)!)))),
			PointCurveDto points => Points(points),
			RoundDeadzoneDto deadzone => RoundDeadzone(deadzone),
			TrimDto trim => Trim(trim),
			CustomModifierDto custom => Custom(custom),
			_ => throw Unknown(modifier),
		};

		private static double? NoLimit(double? milliseconds) => milliseconds is 0.0 ? null : milliseconds;

		/// <summary>The call that smooths an axis.</summary>
		private static string Smoothed(SmoothingDto? smoothing) => smoothing is null ? "" : Call(".Smoothed",
			Time("over", smoothing.OverMs),
			Time("ignoreSpikes", smoothing.IgnoreSpikesMs),
			smoothing.FollowFastMoves is { } share ? Argument("followFastMoves", ScriptNames.Number(share)) : null,
			Time("falling", smoothing.FallingMs),
			Time("fullTravel", NoLimit(smoothing.FullTravelMs)));

		private static string? Time(string name, double? milliseconds) => milliseconds is { } value ? Argument(name, ScriptNames.Duration(value)) : null;

		private string? ModifierList(ImmutableArray<ModifierDto> modifiers) =>
			modifiers.OrEmpty() is { Length: > 0 } some ? List(some.Select(modifier => Modifier(modifier)!)) : null;

		/// <summary>Something that several places use. A state is in the group of them, and has a variable too if something before that group uses it.</summary>
		private sealed class Common
		{
			public required string Expression { get; init; }

			/// <summary>Null without a need for one.</summary>
			public string? Variable { get; set; }

			/// <summary>What a state is called in the group.</summary>
			public string? Member { get; init; }

			/// <summary>What everything calls a zone that is at its device.</summary>
			public string? Reference { get; init; }

			/// <summary>It uses nothing else, and something at a device may use it.</summary>
			public bool IsBeforeDevices { get; init; }
		}

		private readonly ScriptNames _StateNames = new();

		private string Curve(string id) => Definition("curve " + id.ToUpperInvariant(), $"the curve “{id}”", "curve", () =>
			_Document.Curves?.GetValueOrDefault(id) is { } curve
				? (Modifier(curve)!, curve.Name ?? id)
				: throw Unknown($"the curve “{id}”"));

		private string Computed(string id)
		{
			var source = _Document.Computed?.GetValueOrDefault(id) ?? throw Unknown($"the source “{id}”");
			var builtIn = BuiltInSources.Find(source.Type, source.Package)?.Schema;
			var schema = builtIn ?? customTypes.Find(source.Type, source.Package)?.Schema;
			// It has no place of its own in the profile, so the script has one only for several that read the same.
			if (DirectSources.IsDirect(id) && DirectSources.Uses(_Document, id) < 2)
			{
				return Custom(source);
			}

			return Definition("source " + id.ToUpperInvariant(), $"the source “{id}”", "source", () =>
				(Named(Listed(Inverted(builtIn is not null ? State(builtIn, source) : Custom(source), source), source),
					// The name of a button or a program is that of the state that it only stands for, and nothing would find it again.
					BuiltInSources.Underlying(source) is null ? source.Name : null), source.Name ?? WordsFor(source) ?? DirectSources.EntryOf(schema, source.Settings)?.Name ?? DirectSources.NameOf(id, source)),
				isState: schema?.Output == CustomOutputs.Button, ZoneOf(source));
		}

		private static string Listed(string code, ComputedSourceDto source) => BuiltInSources.IsZone(source) && source.IsListed != false ? $"{(IsJoined(code) ? $"({code})" : code)}.ListedAsState()" : code;

		/// <summary>What the variable of a zone without a name is called after. Null for everything else.</summary>
		private string? WordsFor(ComputedSourceDto source)
		{
			if (!BuiltInSources.IsZone(source) || BuiltInSources.AxisIn(source) is not { } axis)
			{
				return null;
			}

			var isValue = source.Type == BuiltInSources.ValueZone;
			return $"{NameOf(axis)} {End(BuiltInSources.Settings.Min)} to {End(BuiltInSources.Settings.Max)}";

			string End(string setting) => source.Settings[setting] is JsonValue json && CustomValueJson.ToElement(json) is { ValueKind: JsonValueKind.Number } number
				? string.Create(Invariant, $"{(isValue ? number.GetDouble() : Math.Round(number.GetDouble() * 100.0, 1))}{(isValue ? null : "%")}") : "?";

			string NameOf(AxisSourceDto of) => of switch
			{
				DeviceAxisSourceDto device => profile.Devices.GetValueOrDefault(device.Device) is { } known && AxisReading.Entry(known, device.Axis)?.Name is { Length: > 0 } name ? name : device.Axis.ToStringFast(),
				MouseAxisSourceDto mouse => $"Mouse {mouse.Axis}",
				ComputedAxisSourceDto { Source: var id } when _Document.Computed?.GetValueOrDefault(id) is { } computed =>
					computed.Name ?? DirectSources.EntryOf(customTypes.Find(computed.Type, computed.Package)?.Schema, computed.Settings)?.Name ?? DirectSources.NameOf(id, computed),
				_ => "Zone",
			};
		}

		/// <summary>The axis of a device that a state is a zone of. Null for every other state, also for a zone of something computed.</summary>
		private (ScriptDevice Device, string Axis)? ZoneOf(ComputedSourceDto source)
		{
			if (source.Type != BuiltInSources.AxisZone || source.Package is not null || source.Settings[BuiltInSources.Settings.Axis] is not { } json)
			{
				return null;
			}

			try
			{
				return CustomValueJson.Read(CustomValueJson.ToElement(json), ProfileJsonContext.Default.AxisSourceDto) is DeviceAxisSourceDto axis ? (Device(axis.Device), ModifierAxis(axis)) : null;
			}
			catch (Exception exception) when (IsWrongValue(exception))
			{
				// Whoever writes the state says what is wrong.
				return null;
			}
		}

		private static string Inverted(string code, ComputedSourceDto source) => source.Inverted != true ? code : (IsJoined(code) ? $"({code})" : code) + ".Inverted()";

		private static string Named(string code, string? name) => string.IsNullOrWhiteSpace(name) ? code : $"{(IsJoined(code) ? $"({code})" : code)}.Named({ScriptNames.Literal(name)})";

		private string State(CustomSchema schema, ComputedSourceDto state)
		{
			return state.Type switch
			{
				BuiltInSources.AxisZone => Call(Setting(BuiltInSources.Settings.Axis) + ".InZone", Setting(BuiltInSources.Settings.Min), Setting(BuiltInSources.Settings.Max),
					state.Settings.ContainsKey(BuiltInSources.Settings.Margin) ? Argument("margin", Setting(BuiltInSources.Settings.Margin)) : null,
					state.Settings.ContainsKey(BuiltInSources.Settings.Shared) ? Argument("settings", Setting(BuiltInSources.Settings.Shared)) : null,
					Argument("entry", BuiltInSources.EntryOf(state).ToEntry() is { } entry ? $"{nameof(ZoneEntry)}.{entry}" : null)),
				BuiltInSources.ValueZone => Call(Setting(BuiltInSources.Settings.Value) + ".InZone", Setting(BuiltInSources.Settings.Min), Setting(BuiltInSources.Settings.Max)),
				BuiltInSources.Program => $"ProcessEvents.For({Setting(BuiltInSources.Settings.Program)}).{(Is(BuiltInSources.Settings.When, BuiltInSources.Settings.Running) ? "Running" : "Focused")}",
				BuiltInSources.ButtonState => Setting(BuiltInSources.Settings.Button) + (Is(BuiltInSources.Settings.How, BuiltInSources.Settings.Toggle) ? ".Toggled()" : null),
				BuiltInSources.Expression => Setting(BuiltInSources.Settings.Condition),
				BuiltInSources.ValueAxis or BuiltInSources.CenteredValueAxis => ValueAxis(),
				BuiltInSources.MovedAxis => MovedAxis(state),
				_ => throw Unknown(state),
			};

			// Only the numbers if there is nothing but the ends and the center.
			string ValueAxis()
			{
				var points = BuiltInSources.PointsIn(state) ?? throw new NotWrittenException($"“{BuiltInSources.Settings.Points}” has a value that doesn’t fit.");
				var isCentered = state.Type == BuiltInSources.CenteredValueAxis;
				var isPlain = points.Select(static point => point.At).SequenceEqual(isCentered ? [-1.0, 0.0, 1.0] : [0.0, 1.0]);
				return Call($"{Setting(BuiltInSources.Settings.Value)}.{(isCentered ? "AsCenteredAxis" : "AsAxis")}",
					[..points.Select(point => isPlain ? ScriptNames.Number(point.Number) : $"new({ScriptNames.Number(point.Number)}, {ScriptNames.Number(point.At)})")]) + Smoothed(BuiltInSources.SmoothingIn(state));
			}

			string Setting(string name) => Read(name, json => Single(schema.Find(name)!, json));
			bool Is(string name, string option) => Read(name, Text) == option;

			string Read(string name, Func<JsonElement, string> read)
			{
				try
				{
					return state.Settings[name] is { } json ? read(CustomValueJson.ToElement(json)) : throw new NotWrittenException($"“{name}” is missing.");
				}
				catch (Exception exception) when (IsWrongValue(exception))
				{
					throw new NotWrittenException($"“{name}” has a value that doesn’t fit.");
				}
			}
		}

		private static bool IsWrongValue(Exception exception) => exception is JsonException or FormatException or InvalidOperationException or ProfileException;

		/// <summary>Above 0 while something is written that several places share.</summary>
		private int _DefinitionDepth;

		/// <summary>The variable of something with an id. It is written when it is needed for the first time, so after what it uses itself.</summary>
		/// <returns>What to call it here. That is another name in something that comes before the group of states.</returns>
		private string Definition(string key, string what, string kind, Func<(string Expression, string Name)> write, bool isState = false, (ScriptDevice Device, string Axis)? zone = null)
		{
			if (_SharedNames.TryGetValue(key, out var known))
			{
				return Name(known ?? throw new NotWrittenException($"{char.ToUpperInvariant(what[0])}{what[1..]} uses itself."), null);
			}

			_SharedNames.Add(key, null);
			_DefinitionDepth++;
			try
			{
				var (expression, name) = write();
				var shared = new Common
				{
					Expression = expression,
					Member = isState && zone is null ? _StateNames.Member(name, "State") : null,
					IsBeforeDevices = kind == SettingsKind,
					Reference = zone is var (device, axis) ? device.AddZone(axis, name, expression[axis.Length..], _Names) : null,
				};
				if (zone is null)
				{
					_Shared.Add(shared);
				}

				_SharedNames[key] = shared;
				_DefinitionDepth--;
				return Name(shared, name);
			}
			catch
			{
				_DefinitionDepth--;
				throw;
			}
			finally
			{
				if (_SharedNames[key] is null)
				{
					_SharedNames.Remove(key);
				}
			}

			string Name(Common shared, string? name)
			{
				if (shared.Reference is { } reference)
				{
					return reference;
				}

				if (_DefinitionDepth == 0 && shared.Member is { } member)
				{
					return $"{StatesVariable}.{member}";
				}

				return shared.Variable ??= _Names.Unique(name ?? shared.Member, kind);
			}
		}

		// ---- Actions ----------------------------------------------------------------------------

		/// <param name="mode">The mode that they belong to. Null in a macro.</param>
		private string? ActionList(ImmutableArray<MacroActionDto>? actions, LayerDto? mode = null) =>
			// What an importer only noted doesn't run. The start of the script says it.
			actions.OrEmpty().RemoveAll(static action => action is UnsupportedActionDto { Why: not null }) is { Length: > 0 } some ? List(some.Select(action => Action(mode is null ? action : MacroStepEdits.WithText(action, mode)))) : null;

		private string Action(MacroActionDto action) => action switch
		{
			PressDto press => OutputButton(press.Output, press.Button) + ".Press()",
			ReleaseDto release => OutputButton(release.Output, release.Button) + ".Release()",
			WaitDto wait => $"WaitFor({ScriptNames.Duration(wait.DurationMs)})",
			PressKeyDto key => $"PressKey({Key(key.Key)})",
			ReleaseKeyDto key => $"ReleaseKey({Key(key.Key)})",
			PressMouseButtonDto mouse => $"PressMouseButton(OutputMouseButton.{mouse.Button})",
			ReleaseMouseButtonDto mouse => $"ReleaseMouseButton(OutputMouseButton.{mouse.Button})",
			MoveMouseDto move => string.Create(Invariant, $"MoveMouse({move.Dx}, {move.Dy})"),
			MoveMouseToDto move => $"MoveMouseTo({ScriptNames.Number(move.X)}, {ScriptNames.Number(move.Y)})",
			ScrollDto scroll => "Scroll" + Scroll(scroll.Direction, scroll.Amount, scroll.Unit),
			// By name: an action of a layer can be about one that is defined after it.
			ActivateLayerDto activate => $"ActivateLayer({LayerTitle(activate.Layer)})",
			DeactivateLayerDto deactivate => $"DeactivateLayer({LayerTitle(deactivate.Layer)})",
			CycleLayersActionDto cycle => $"CycleLayers({string.Join(", ", cycle.Layers.OrEmpty().Select(LayerTitle))})",
			CustomActionDto custom => Custom(custom),
			PressCustomDto press => Custom(press) + ".Press()",
			ReleaseCustomDto release => Custom(release) + ".Release()",
			PressHatDto hat => OutputHat(hat.Output, hat.Hat, hat.Direction) + ".Press()",
			ReleaseHatDto hat => OutputHat(hat.Output, hat.Hat, hat.Direction) + ".Release()",
			PreviousLayerActionDto => PreviousLayerStep(),
			_ => MacroStep(action),
		};

		// ---- Custom types -----------------------------------------------------------------------

		/// <summary>A package from before the names of the code were in its description only has those for profiles.</summary>
		private string Custom(ICustomDto custom)
		{
			if (customTypes.Find(custom.Type, custom.Package)?.Schema is not { } schema)
			{
				throw new NotWrittenException($"The code of “{custom.Type}” is not known here.");
			}

			return Create(TypeOf(schema, custom.Type, custom.Package), custom.Values.Where(value => schema.Find(value.Key)?.Value != CustomValueKinds.Connection).Select(value =>
			{
				var setting = schema.Find(value.Key) ?? throw new NotWrittenException($"“{custom.Type}” has no setting “{value.Key}”.");
				try
				{
					return Setting(setting.PropertyCode ?? ScriptNames.Pascal(setting.Name, "Setting"), Value(setting, value.Value is { } json ? CustomValueJson.ToElement(json) : default));
				}
				catch (Exception exception) when (IsWrongValue(exception))
				{
					throw new NotWrittenException($"“{value.Key}” of “{custom.Type}” has a value that doesn’t fit.");
				}
			}).Concat(ConnectionsOf(schema, custom)));
		}

		/// <summary>The class of a type that isn't the library's own. What has to be done for it is a note.</summary>
		private string TypeOf(CustomSchema schema, string name, string? package)
		{
			var type = schema.Code ?? ScriptNames.Pascal(name[(name.LastIndexOf('.') + 1)..], "CustomType");
			if (package is null)
			{
				_Notes.Add($"Add the class with [DeriveConfig({ScriptNames.Literal(name)})] to this script. It is called {type} here{(schema.Code is null ? ", and its properties like its settings" : null)}.");
			}
			else if (schema.Code is null)
			{
				_Notes.Add($"“{name}” is taken as the class {type} of the package {package}, and its properties as called like its settings. Where they aren't, change it here.");
			}

			return type;
		}

		private string ValueOutput(ValueOutputDto output)
		{
			var target = Custom(output);
			if (customTypes.Find(output, CustomCategories.ValueOutput)?.Schema.Shown is not { } shown)
			{
				throw new NotWrittenException($"What “{output.Type}” shows is not known here.");
			}

			var rules = output.Rules.OrEmpty();
			return Named(rules switch
			{
				[] => throw new NotWrittenException("It has no rules."),
				[{ Along: null } only] => $"{target}.ShowWhile({Inner(only)})",
				[var only] => $"{target}.ShowAlong({Inner(only)}{(only.When is { } when ? $", onlyWhile: {Condition(when)}" : null)})",
				_ => $"{target}.Show(\n\t{string.Join(",\n\t", rules.Select(rule => $"new({Indent(Inner(rule))}){(rule is { Along: not null, When: { } when } ? $" {{ OnlyWhile = {Condition(when)} }}" : null)}"))})",
			}, output.Name);

			string Inner(OutputRuleDto rule) => rule.Along is { } along
				? rule.Zones.OrEmpty() is { IsEmpty: false } zones
					? $"{ModifierAxis(along)}, [{string.Join(", ", zones.Select(zone => $"new({ScriptNames.Number(zone.From)}, {ScriptNames.Number(zone.To)}, {Shown(zone.Value)}){(zone.FadeTo is { } to ? $" {{ FadeTo = {Shown(to)} }}" : null)}"))}]"
					: $"{ModifierAxis(along)}, lowEnd: {Shown(rule.Value)}, highEnd: {Shown(rule.HighEnd ?? rule.Value)}"
				: $"{Condition(rule.When ?? throw new NotWrittenException("A rule says neither when it counts nor which axis it follows."))}, {Shown(rule.Value)}";

			string Shown(JsonNode? value)
			{
				if (value is null)
				{
					throw new NotWrittenException("A rule doesn’t say what it shows.");
				}

				try
				{
					return Value(shown, CustomValueJson.ToElement(value));
				}
				catch (Exception exception) when (IsWrongValue(exception))
				{
					throw new NotWrittenException($"A value of “{output.Type}” is of another kind.");
				}
			}
		}

		private string Condition(OutputConditionDto condition) => condition switch
		{
			InputConditionDto input => Source(input.Source),
			LayerConditionDto mode => LayerVariable(mode.Layer),
			_ => throw Unknown(condition),
		};

		/// <summary>A value of several parts. Its type is known from where it is.</summary>
		private string Parts(CustomSettingSchema setting, JsonElement json)
		{
			return "new()" + Braces(json.EnumerateObject().Select(value =>
			{
				var part = setting.Parts.OrEmpty().FirstOrDefault(part => part.Name == value.Name) ?? throw new FormatException();
				return Setting(part.PropertyCode ?? ScriptNames.Pascal(part.Name, "Part"), Value(part, value.Value));
			}));
		}

		private string Value(CustomSettingSchema setting, JsonElement json)
		{
			if (json.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
			{
				return "null";
			}

			return setting.List ? List(json.EnumerateArray().Select(item => Single(setting, item))) : Single(setting, json);
		}

		private string Single(CustomSettingSchema setting, JsonElement json) => setting.Value switch
		{
			CustomValueKinds.Boolean => json.GetBoolean() ? "true" : "false",
			CustomValueKinds.Duration when setting.Holds == CustomHeldValues.Number => ScriptNames.Number(json.GetDouble()),
			CustomValueKinds.Duration => ScriptNames.Duration(json.GetDouble()),
			CustomValueKinds.Text or CustomValueKinds.Process => ScriptNames.Literal(Text(json)),
			CustomValueKinds.Enum => EnumValue(setting, Text(json)),
			CustomValueKinds.Key => Key(CustomValueJson.Read(json, ProfileJsonContext.Default.Key)),
			CustomValueKinds.MouseButton => Button(CustomValueJson.Read(json, ProfileJsonContext.Default.MouseButton)),
			CustomValueKinds.InputDevice when setting.Holds == CustomHeldValues.Text => $"{Device(Text(json)).Self}.Identity.ProductName",
			CustomValueKinds.InputDevice when setting.Holds == CustomHeldValues.Number => $"{Device(Text(json)).Self}.DeviceId",
			CustomValueKinds.InputDevice => Device(Text(json)).Self,
			CustomValueKinds.OutputDevice when setting.Holds == CustomHeldValues.Text => ScriptNames.Literal(Text(json)),
			CustomValueKinds.OutputDevice => Held(setting, $"{Output(Text(json)).Self}.DeviceId"),
			CustomValueKinds.Layer => LayerTitle(Text(json)),
			CustomValueKinds.Modifier => Modifier(CustomValueJson.Read(json, ProfileJsonContext.Default.ModifierDto))!,
			CustomValueKinds.MacroAction => Action(CustomValueJson.Read(json, ProfileJsonContext.Default.MacroActionDto)),
			CustomValueKinds.AxisSource or CustomValueKinds.ValueSource => ModifierAxis(CustomValueJson.Read(json, ProfileJsonContext.Default.AxisSourceDto)),
			CustomValueKinds.ButtonSource => Source(CustomValueJson.Read(json, ProfileJsonContext.Default.ButtonSourceDto)),
			CustomValueKinds.SharedSettings => ChosenSettings(Text(json))!,
			CustomValueKinds.Parts => Parts(setting, json),
			CustomValueKinds.ButtonTarget => Target(CustomValueJson.Read(json, ProfileJsonContext.Default.ButtonTargetDto)),
			// Every other kind is a number, also one that a newer library added. Anything else throws.
			_ => ScriptNames.Number(json.GetDouble()),
		};

		private static string Held(CustomSettingSchema setting, string number) => setting.Holds == CustomHeldValues.Number ? number : $"new({number})";
		private static string Text(JsonElement json) => json.GetString() ?? throw new FormatException();

		private string EnumValue(CustomSettingSchema setting, string value)
		{
			var index = setting.Options.OrEmpty().IndexOf(value);
			if (index < 0)
			{
				throw new FormatException();
			}

			var option = index < setting.OptionCodes.OrEmpty().Length ? setting.OptionCodes[index] : ScriptNames.Pascal(value, "None");
			if (setting.Code is { } code)
			{
				return $"{code}.{option}";
			}

			// Most are called like their property. The code has to say it if not.
			var type = ScriptNames.Pascal(setting.Name, "Option");
			_Notes.Add($"“{value}” is taken as a value of an enum {type}. If the enum has another name, change it here.");
			return $"{type}.{option}";
		}
	}
}
