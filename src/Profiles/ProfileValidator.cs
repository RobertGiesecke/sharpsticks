using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>
/// Checks a profile without opening a device. Reports every problem instead of stopping at the
/// first, so an editor can mark them all.
/// </summary>
public static partial class ProfileValidator
{
	/// <param name="profile">The profile and its devices.</param>
	/// <param name="customTypes">The custom types the calling program contains, or has the descriptions of.</param>
	public static ImmutableArray<ProfileProblem> Validate(LoadedProfile profile, CustomKinds? customTypes = null) =>
		new Walker(profile, customTypes ?? CustomKinds.Empty).Run();

	private sealed partial class Walker(LoadedProfile profile, CustomKinds customTypes)
	{
		private const int MaxIdLength = 64;

		private readonly ImmutableArray<ProfileProblem>.Builder _Problems = ImmutableArray.CreateBuilder<ProfileProblem>();
		private readonly ProfileDocument _Document = profile.Document;

		private readonly ImmutableArray<LayerDto> _Layers = profile.Document.Layers.OrEmpty();
		private readonly ImmutableArray<RouteDto> _Routes = profile.Document.Routes.OrEmpty();

		private readonly ImmutableSortedDictionary<string, OutputDto> _Outputs =
			profile.Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty;

		private readonly ImmutableSortedDictionary<string, ModifierDto> _Curves =
			profile.Document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty;

		public ImmutableArray<ProfileProblem> Run()
		{
			CheckIds();
			CheckActivation();
			CheckPackages();
			CheckDevices();
			CheckOutputs();
			CheckLayers();
			CheckCurves();
			CheckComputedSources();
			CheckLayerControls();
			for (var index = 0; index < _Routes.Length; index++)
			{
				CheckRoute(_Routes[index], $"routes[{index}]");
			}

			CheckReplaces();
			CheckAxisTargets();
			CheckCircles();
			CheckModes();
			CheckCascades();
			CheckCustomCode();
			return _Problems.ToImmutable();
		}

		private void Error(string code, string path, string message) => Add(ProblemSeverity.Error, code, path, message);
		private void Warning(string code, string path, string message) => Add(ProblemSeverity.Warning, code, path, message);

		private void Add(ProblemSeverity severity, string code, string path, string message) =>
			_Problems.Add(new() { Severity = severity, Code = code, Path = path, Message = message, Ids = IdsAt(path) });

		/// <summary>The id of the part a path starts in. Every path begins with one of these lists or maps.</summary>
		private ImmutableArray<string> IdsAt(string path)
		{
			var end = path.AsSpan().IndexOfAny('.', '[');
			if (end < 0)
			{
				return [];
			}

			var rest = path.AsSpan(end + 1);
			if (path[end] == '.')
			{
				// Ids contain neither dots nor brackets, so the key ends at the next one.
				var keyEnd = rest.IndexOfAny('.', '[');
				var key = (keyEnd < 0 ? rest : rest[..keyEnd]).ToString();
				return path.AsSpan(0, end) is "curves" or "computed" or "devices" or "outputs" && key.Length > 0 ? [key] : [];
			}

			var close = rest.IndexOf(']');
			if (close < 0 || !int.TryParse(rest[..close], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
			{
				return [];
			}

			var id = path.AsSpan(0, end) switch
			{
				"routes" when index < _Routes.Length => _Routes[index].Id,
				"layers" when index < _Layers.Length => _Layers[index].Id,
				"layerControls" when _Document.LayerControls.OrEmpty() is var controls && index < controls.Length =>
					controls[index].Id,
				_ => null,
			};
			return string.IsNullOrEmpty(id) ? [] : [id];
		}

		private void CheckSupported(object? dto, string path)
		{
			if (dto is IUnsupportedDto unsupported)
			{
				Error("unsupported", path,
					$"'{unsupported.Description}' could not be exported from the script. Replace or delete it.");
			}
		}

		private void CheckIds()
		{
			// One set for everything: an id alone has to be enough to name a part of the profile.
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			CheckIdText(_Document.Id, "id");
			for (var index = 0; index < _Layers.Length; index++)
			{
				CheckId(_Layers[index].Id, $"layers[{index}].id");
			}

			foreach (var id in _Curves.Keys)
			{
				CheckId(id, $"curves.{id}");
			}

			foreach (var id in _Computed.Keys)
			{
				CheckId(id, $"computed.{id}");
			}

			var controls = _Document.LayerControls.OrEmpty();
			for (var index = 0; index < controls.Length; index++)
			{
				CheckId(controls[index].Id, $"layerControls[{index}].id");
			}

			for (var index = 0; index < _Routes.Length; index++)
			{
				CheckId(_Routes[index].Id, $"routes[{index}].id");
				if (_Routes[index] is not ZonesRouteDto { Zones: { IsDefault: false } zones })
				{
					continue;
				}

				for (var zone = 0; zone < zones.Length; zone++)
				{
					CheckId(zones[zone].Id, $"routes[{index}].zones[{zone}].id");
				}
			}

			return;

			void CheckId(string id, string path)
			{
				CheckIdText(id, path);
				if (!seen.Add(id))
				{
					Error("id.duplicate", path, $"The id '{id}' is used more than once.");
				}
			}

			void CheckIdText(string id, string path)
			{
				if (id.Length is 0 or > MaxIdLength
				    || id.Any(static c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
				{
					Error("id.invalid", path, $"An id has 1 to {MaxIdLength} letters, digits, '_' or '-'.");
				}
			}
		}

		private void CheckActivation()
		{
			if (_Document.Activation?.Programs.OrEmpty() is not { Length: > 0 } programs)
			{
				return;
			}

			for (var index = 0; index < programs.Length; index++)
			{
				CheckProgram(programs[index], $"activation.programs[{index}]");
				for (var earlier = 0; earlier < index; earlier++)
				{
					if (ProgramNames.AreEqual(programs[earlier], programs[index]))
					{
						Warning("program.duplicate", $"activation.programs[{index}]", $"'{programs[index]}' is listed twice.");
						break;
					}
				}
			}
		}

		private void CheckProgram(string program, string path)
		{
			if (string.IsNullOrWhiteSpace(program) || program.AsSpan().IndexOfAny("/\\") >= 0)
			{
				Error("program.name", path, "A program is a file name without a path, such as Game.exe.");
			}
		}

		private void CheckDevices()
		{
			CheckCase(profile.Devices.Keys, "devices", "device");
			foreach (var (alias, device) in profile.Devices)
			{
				var path = $"devices.{alias}";
				if (device.Identities is null or { IsEmpty: true })
				{
					Warning("device.no-identity", path, $"'{device.Name ?? alias}' is not assigned to a device.");
				}

				foreach (var (name, axis) in device.Axes ?? ImmutableSortedDictionary<string, DeviceAxisDto>.Empty)
				{
					if (!ControlNames.TryParseAxis(name, out _))
					{
						Error("axis.unknown", $"{path}.axes.{name}", $"There is no axis '{name}'.");
					}

					if (axis.Neutral is { } neutral)
					{
						CheckNeutral(neutral, $"{path}.axes.{name}.neutral");
					}
				}

				CheckNumbers(device.Buttons?.Keys, $"{path}.buttons", "button");
				CheckNumbers(device.Hats?.Keys, $"{path}.hats", "hat");
				foreach (var (number, hat) in device.Hats ?? ImmutableSortedDictionary<string, HatDto>.Empty)
				{
					foreach (var direction in hat.Directions?.Keys ?? [])
					{
						if (!HatDto.TryParseDirection(direction, out _))
						{
							Error("hat.direction", $"{path}.hats.{number}.directions.{direction}", $"A hat has no direction '{direction}'.");
						}
					}
				}
			}
		}

		private void CheckCase(IEnumerable<string> ids, string path, string what)
		{
			var seen = new HashSet<string>(ProfileIds.Comparer);
			foreach (var id in ids)
			{
				if (!seen.Add(id))
				{
					Error("id.duplicate", $"{path}.{id}", $"There is another {what} '{id}' that differs only in upper and lower case.");
				}
			}
		}

		private void CheckPackages()
		{
			var packages = _Document.Packages.OrEmpty();
			var seen = new HashSet<string>(ProfileIds.Comparer);
			for (var index = 0; index < packages.Length; index++)
			{
				var package = packages[index];
				var path = $"packages[{index}]";
				if (!IsPackageText(package.Id, "._-"))
				{
					Error("package.id", $"{path}.id", $"'{package.Id}' is not the id of a NuGet package.");
				}
				else if (!seen.Add(package.Id))
				{
					Error("id.duplicate", $"{path}.id", $"The package '{package.Id}' is listed more than once.");
				}

				if (!IsPackageText(package.Version, ".-+") || !char.IsAsciiDigit(package.Version[0]))
				{
					Error("package.version", $"{path}.version", "A package needs one exact version, such as 1.2.3.");
				}
			}

			return;

			// Both end up in a generated project file, so nothing else may get through.
			static bool IsPackageText(string text, string punctuation) =>
				text.Length is > 0 and <= 100 && text.All(c => char.IsAsciiLetterOrDigit(c) || punctuation.Contains(c));
		}

		private void CheckNeutral(NeutralDto neutral, string path)
		{
			switch (neutral)
			{
				case { Kind: NeutralKind.Value, Value: null }:
					Error("value.missing", path, "A neutral position of kind value needs a value.");
					break;
				case { Kind: NeutralKind.Value, Value: { } value }:
					CheckRange(value, -1, 1, $"{path}.value");
					break;
				case { Value: not null }:
					Error("value.unexpected", path, "Only a neutral position of kind value has a value.");
					break;
			}
		}

		private void CheckNumbers(IEnumerable<string>? names, string path, string what)
		{
			foreach (var name in names ?? [])
			{
				if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1)
				{
					Error($"{what}.number", $"{path}.{name}", $"A {what} is a number starting at 1.");
				}
			}
		}

		private void CheckOutputs()
		{
			CheckCase(_Outputs.Keys, "outputs", "output device");
			var slots = new HashSet<uint>();
			foreach (var (id, output) in _Outputs)
			{
				var path = $"outputs.{id}";
				if (output.DeviceId < 1)
				{
					Error("output.device-id", $"{path}.deviceId", "Output devices are numbered from 1.");
				}
				else if (!slots.Add(output.DeviceId))
				{
					Error("output.duplicate", $"{path}.deviceId", $"Output device {output.DeviceId} is listed twice.");
				}

				if (output.ButtonCount is < 0)
				{
					Error("value.range", $"{path}.buttonCount", "The number of buttons can't be negative.");
				}

				CheckNumbers(output.ButtonNames?.Keys, $"{path}.buttonNames", "button");
				foreach (var name in output.AxisNames?.Keys ?? [])
				{
					if (!ControlNames.TryParseAxis(name, out _))
					{
						Error("axis.unknown", $"{path}.axisNames.{name}", $"There is no axis '{name}'.");
					}
				}

				foreach (var (name, paused) in output.WhilePaused ?? ImmutableSortedDictionary<string, PausedAxisDto>.Empty)
				{
					var pausedPath = $"{path}.whilePaused.{name}";
					if (!ControlNames.TryParseAxis(name, out _))
					{
						Error("axis.unknown", pausedPath, $"There is no axis '{name}'.");
					}

					switch (paused)
					{
						case { Output: BlockedAxisBehavior.Value, Value: null }:
							Error("value.missing", pausedPath, "An axis with a custom value while paused needs that value.");
							break;
						case { Output: BlockedAxisBehavior.Value, Value: { } value }:
							CheckRange(value, -1, 1, $"{pausedPath}.value");
							break;
						case { Value: not null }:
							Error("value.unexpected", $"{pausedPath}.value", "Only a custom value while paused has a value.");
							break;
					}
				}
			}
		}

		private void CheckLayers()
		{
			if (!_Layers.Any(static layer => ProfileIds.IsMain(layer.Id)))
			{
				Error("layer.no-main", "layers", $"The layer '{LayerDto.MainId}' is missing.");
			}

			for (var index = 0; index < _Layers.Length; index++)
			{
				var layer = _Layers[index];
				var path = $"layers[{index}]";
				if (layer.Base is not null)
				{
					if (ProfileIds.IsMain(layer.Id))
					{
						Error("layer.main-base", $"{path}.base", "The main layer has no base.");
					}
					else
					{
						CheckLayer(layer.Base, $"{path}.base");
					}

					if (IsInBaseCycle(layer))
					{
						Error("layer.cycle", $"{path}.base", $"The base layers of '{layer.Name ?? layer.Id}' lead back to it.");
					}
				}

				CheckBlocks(layer, path);

				CheckActions(layer.OnActivated, $"{path}.onActivated");
				CheckActions(layer.OnDeactivated, $"{path}.onDeactivated");
			}
		}

		private LayerDto? FindLayer(string? id) =>
			_Layers.FirstOrDefault(layer => ProfileIds.Comparer.Equals(layer.Id, id));

		private bool IsInBaseCycle(LayerDto layer)
		{
			var next = FindLayer(layer.Base);
			for (var steps = 0; next is not null && steps <= _Layers.Length; steps++)
			{
				if (ReferenceEquals(next, layer))
				{
					return true;
				}

				next = FindLayer(next.Base);
			}

			return false;
		}

		private void CheckLayer(string id, string path)
		{
			if (FindLayer(id) is null)
			{
				Error("layer.unknown", path, $"There is no layer '{id}'.");
			}
		}

		private void CheckLayerList(ImmutableArray<string> layers, string path)
		{
			if (layers.IsDefaultOrEmpty)
			{
				Error("layer.cycle-empty", path, "Switching through layers needs at least one.");
				return;
			}

			for (var index = 0; index < layers.Length; index++)
			{
				CheckLayer(layers[index], $"{path}[{index}]");
			}
		}

		private void CheckLayerControls()
		{
			var controls = _Document.LayerControls.OrEmpty();
			for (var index = 0; index < controls.Length; index++)
			{
				var path = $"layerControls[{index}]";
				CheckSource(controls[index].Source, $"{path}.source");
				switch (controls[index])
				{
					case HoldLayerDto hold:
						CheckLayer(hold.Layer, $"{path}.layer");
						break;
					case CycleLayersDto cycle:
						CheckLayerList(cycle.Layers, $"{path}.layers");
						break;
				}
			}
		}

		private void CheckCurves()
		{
			foreach (var (id, curve) in _Curves)
			{
				CheckModifier(curve, $"curves.{id}");
				if (Refers(curve, id, new(ProfileIds.Comparer)))
				{
					Error("curve.cycle", $"curves.{id}", $"The curve '{curve.Name ?? id}' refers to itself.");
				}
			}
		}

		private bool Refers(ModifierDto? modifier, string id, HashSet<string> visited) => modifier switch
		{
			CurveReferenceDto reference => ProfileIds.Comparer.Equals(reference.Curve, id)
			                               || (visited.Add(reference.Curve)
			                                   && _Curves.TryGetValue(reference.Curve, out var next)
			                                   && Refers(next, id, visited)),
			BlendedCurveDto blended => Refers(blended.Normal, id, visited)
			                           || Refers(blended.Precision, id, visited)
			                           || Refers(blended.FactorCurve, id, visited)
			                           || blended.Factors.OrEmpty().Any(factor => Refers(factor, id, visited)),
			WhenPressedDto whenPressed => Refers(whenPressed.Pressed, id, visited)
			                              || Refers(whenPressed.NotPressed, id, visited),
			AxisValueDto axisValue => Refers(axisValue.Modifier, id, visited),
			CustomModifierDto custom => ModifiersIn(custom).Any(inner => Refers(inner, id, visited)),
			_ => false,
		};

		private void CheckRoute(RouteDto route, string path)
		{
			CheckLayer(route.Layer, $"{path}.layer");
			CheckSupported(route, path);
			switch (route)
			{
				case ButtonRouteDto button:
					CheckSource(button.Source, $"{path}.source");
					CheckTarget(button.Target, $"{path}.target");
					break;
				case AxisRouteDto axis:
					CheckSource(axis.Source, $"{path}.source");
					CheckTarget(axis.Target, $"{path}.target");
					CheckFinite(axis.Scale, $"{path}.scale");
					CheckFinite(axis.Offset, $"{path}.offset");
					CheckModifier(axis.Modifier, $"{path}.modifier");
					break;
				case ZonesRouteDto zones:
					CheckSource(zones.Source, $"{path}.source");
					CheckZones(zones.Zones, $"{path}.zones");
					break;
				case AxisToMouseRouteDto mouse:
					CheckSource(mouse.Source, $"{path}.source");
					CheckFinite(mouse.Sensitivity, $"{path}.sensitivity");
					CheckModifier(mouse.Modifier, $"{path}.modifier");
					break;
				case AxisToScrollRouteDto scroll:
					CheckSource(scroll.Source, $"{path}.source");
					CheckFinite(scroll.Sensitivity, $"{path}.sensitivity");
					CheckModifier(scroll.Modifier, $"{path}.modifier");
					break;
				case MacroRouteDto macro:
					CheckSource(macro.Source, $"{path}.source");
					CheckActions(macro.OnPress, $"{path}.onPress");
					CheckActions(macro.OnRelease, $"{path}.onRelease");
					break;
				case MergedAxisRouteDto merged:
					CheckMergedInput(merged.First, $"{path}.first");
					CheckMergedInput(merged.Second, $"{path}.second");
					CheckTarget(merged.Target, $"{path}.target");
					break;
				case FineAxisRouteDto fine:
					CheckFineAxis(fine, path);
					break;
				case AbsoluteRelativeRouteDto relative:
					CheckAbsoluteRelative(relative, path);
					break;
			}

			CheckReadings(route, path);
		}

		private void CheckReadings(RouteDto route, string path)
		{
			foreach (var input in AxisReading.SourcesOf(route))
			{
				CheckReading(input.Source, input.HasRouteSettings, $"{path}.{input.Path}", "route");
			}

			if (route is FineAxisRouteDto fine)
			{
				foreach (var input in AxisReading.SwitchAxesOf(fine))
				{
					// One with settings of its own is reported with the modifier.
					if (!AxisReading.InModifier(profile.Devices, input.Source).IsChoiceMissing)
					{
						CheckReading(input.Source, input.HasRouteSettings, $"{path}.{input.Path}", "switch");
					}
				}
			}
		}

		private void CheckReading(AxisSourceDto source, bool hasSettings, string path, string user)
		{
			if (source is DeviceAxisSourceDto axis
			    && AxisReading.Of(profile.Devices, axis, hasSettings) is { IsChoiceMissing: true, RestsAt: { } end })
			{
				Error("source.base.missing", $"{path}.base",
					$"{InputName(axis)} rests at its {(end == AxisEnd.Low ? "low" : "high")} end, and this {user} has settings of its own. Choose how it reads the axis.");
			}
		}

		/// <summary>A blend whose lever moves nothing in half of its travel. That can be meant, so it is no error.</summary>
		private void CheckLever(ModifierDto factor, string path)
		{
			if (factor is AxisValueDto { Modifier: null, Source: DeviceAxisSourceDto source }
			    && AxisReading.InModifier(profile.Devices, source).DeadPartOfLever is var (from, _))
			{
				Warning("lever.half-dead", $"{path}.source",
					$"{InputName(source)} is read from -1 to 1 as a lever, so the {(from == 0.0 ? "first" : "second")} half of its pull does nothing.");
			}
		}

		private string InputName(DeviceAxisSourceDto source)
		{
			var device = profile.Devices[source.Device];
			return AxisReading.Entry(device, source.Axis)?.Name is { Length: > 0 } name
				? name
				: $"{source.Axis.ToStringFast()} of '{device.Name ?? source.Device}'";
		}

		private void CheckMergedInput(MergedInputDto input, string path)
		{
			CheckSource(input.Source, $"{path}.source");
			CheckFinite(input.Scale, $"{path}.scale");
			CheckFinite(input.Offset, $"{path}.offset");
			CheckModifier(input.Modifier, $"{path}.modifier");
		}

		private void CheckZones(ImmutableArray<ZoneDto> zones, string path)
		{
			for (var index = 0; index < zones.OrEmpty().Length; index++)
			{
				var zone = zones[index];
				var zonePath = $"{path}[{index}]";
				CheckFinite(zone.Min, $"{zonePath}.min");
				CheckFinite(zone.Max, $"{zonePath}.max");
				if (zone.Max < zone.Min)
				{
					Error("zone.order", zonePath, $"The zone ends at {Text(zone.Max)}, before it starts at {Text(zone.Min)}.");
				}

				CheckTarget(zone.Target, $"{zonePath}.target");
				CheckDuration(zone.PulseMs, $"{zonePath}.pulseMs", allowZero: zone.Mode != AxisZoneTriggerMode.Pulse);
			}
		}

		private void CheckFineAxis(FineAxisRouteDto fine, string path)
		{
			CheckDeviceAxisOnly(fine.Source, $"{path}.source");
			CheckTarget(fine.Coarse, $"{path}.coarse");
			CheckTarget(fine.Fine, $"{path}.fine");
			if (SameTarget(fine.Coarse, fine.Fine))
			{
				Error("fine-axis.same-target", $"{path}.fine", "Coarse and fine need different output axes.");
			}

			CheckRange(fine.FineScale, 0, 1, $"{path}.fineScale", includeMin: false);
			CheckRange(fine.SwitchThreshold, 0, 1, $"{path}.switchThreshold", includeMin: false);
			CheckRange(fine.Hysteresis, 0, 1, $"{path}.hysteresis", includeMax: false);
			CheckRange(fine.FineDeadzone, 0, 1, $"{path}.fineDeadzone", includeMax: false);
			CheckFinite(fine.Scale, $"{path}.scale");
			CheckFinite(fine.Offset, $"{path}.offset");
			CheckModifier(fine.Modifier, $"{path}.modifier");
			CheckModifiers(fine.SwitchAxes.OrEmpty(), $"{path}.switchAxes");
		}

		private void CheckAbsoluteRelative(AbsoluteRelativeRouteDto route, string path)
		{
			CheckDeviceAxisOnly(route.Source, $"{path}.source");
			CheckTarget(route.Increase, $"{path}.increase");
			CheckTarget(route.Decrease, $"{path}.decrease");
			CheckFinite(route.SourceInputMinimum, $"{path}.sourceInputMinimum");
			CheckFinite(route.SourceInputMaximum, $"{path}.sourceInputMaximum");
			CheckFinite(route.IncreaseRestPosition, $"{path}.increaseRestPosition");
			CheckFinite(route.DecreaseRestPosition, $"{path}.decreaseRestPosition");
			CheckFinite(route.Minimum, $"{path}.minimum");
			CheckFinite(route.Maximum, $"{path}.maximum");
			CheckFinite(route.InitialValue, $"{path}.initialValue");
			CheckFinite(route.Gain, $"{path}.gain");
			CheckFinite(route.TargetVelocityFeedForward, $"{path}.targetVelocityFeedForward");
			CheckFinite(route.TargetVelocityDeadband, $"{path}.targetVelocityDeadband");
			CheckRange(route.IncreaseResponseDeadzone, 0, 1, $"{path}.increaseResponseDeadzone", includeMax: false);
			CheckRange(route.DecreaseResponseDeadzone, 0, 1, $"{path}.decreaseResponseDeadzone", includeMax: false);
			CheckPositive(route.IncreaseResponseExponent, $"{path}.increaseResponseExponent");
			CheckPositive(route.DecreaseResponseExponent, $"{path}.decreaseResponseExponent");
			CheckRange(route.MaxOutput, 0, 1, $"{path}.maxOutput");
			CheckRange(route.MinOutput, 0, 1, $"{path}.minOutput");
			CheckFinite(route.ErrorTolerance, $"{path}.errorTolerance");
			CheckDuration(route.ResumeDelayAfterMinimumMs, $"{path}.resumeDelayAfterMinimumMs");
			CheckDuration(route.TargetVelocitySmoothingMs, $"{path}.targetVelocitySmoothingMs");
			CheckDuration(route.TargetPositionSmoothingMs, $"{path}.targetPositionSmoothingMs");
			CheckDuration(route.DirectionReversalBoostMs, $"{path}.directionReversalBoostMs");
			CheckDuration(route.IncreaseResponseMs, $"{path}.increaseResponseMs");
			CheckDuration(route.DecreaseResponseMs, $"{path}.decreaseResponseMs");
			CheckDuration(route.IncreaseEdgeHoldMs, $"{path}.increaseEdgeHoldMs");
			CheckDuration(route.DecreaseEdgeHoldMs, $"{path}.decreaseEdgeHoldMs");
			CheckDuration(route.OutputRiseMs, $"{path}.outputRiseMs");
			CheckDuration(route.OutputFallMs, $"{path}.outputFallMs");
			CheckDuration(route.IncreaseTimeToFullMs, $"{path}.increaseTimeToFullMs");
			CheckDuration(route.DecreaseTimeToFullMs, $"{path}.decreaseTimeToFullMs");
		}

		private void CheckDeviceAxisOnly(AxisSourceDto source, string path)
		{
			CheckSource(source, path);
			if (source is not DeviceAxisSourceDto and not IUnsupportedDto)
			{
				Error("source.device-axis", path, "Only the axis of a device works here.");
			}
		}

		private void CheckSource(AxisSourceDto source, string path)
		{
			CheckSupported(source, path);
			switch (source)
			{
				case DeviceAxisSourceDto axis:
					if (CheckDevice(axis.Device, $"{path}.device") is { } device && !HasAxis(device, axis.Axis))
					{
						Warning("axis.missing", $"{path}.axis",
							$"'{device.Name ?? axis.Device}' has no axis {axis.Axis.ToStringFast()} on this system.");
					}

					if (axis is { Base: AxisBase.Axis, Mode: not null })
					{
						Error("source.base.mode", $"{path}.mode",
							"This follows the axis, so the axis gives the range. Remove the mode, or ignore the axis' setting.");
					}

					CheckRange(axis.Deadzone, 0, 1, $"{path}.deadzone", includeMax: false);
					break;
				case MouseAxisSourceDto mouse:
					CheckPositive(mouse.CountsPerUnit, $"{path}.countsPerUnit");
					if (mouse.Recenter is { } recenter)
					{
						CheckSource(recenter, $"{path}.recenter");
						if (recenter is ComputedButtonSourceDto)
						{
							Error("computed.recenter", $"{path}.recenter", "A computed button can't recenter the mouse. Use the button itself.");
						}
					}

					break;
				case ComputedAxisSourceDto computed:
					CheckComputed(computed.Source, CustomOutputs.Axis, path);
					CheckRange(computed.Deadzone, 0, 1, $"{path}.deadzone", includeMax: false);
					break;
			}
		}

		private void CheckSource(ButtonSourceDto source, string path)
		{
			CheckSupported(source, path);
			switch (source)
			{
				case DeviceButtonSourceDto button:
					if (button.Button < 1)
					{
						Error("button.number", $"{path}.button", "Buttons are numbered from 1.");
					}

					if (CheckDevice(button.Device, $"{path}.device") is { } device
					    && Identity(device)?.ButtonCount is { } count && button.Button > count)
					{
						Warning("button.missing", $"{path}.button",
							$"'{device.Name ?? button.Device}' has only {count} buttons on this system.");
					}

					break;
				case HatSourceDto hat:
					if (hat.Hat is < 1 or > HatStates.MaxHats)
					{
						Error("hat.number", $"{path}.hat", $"Hats are numbered from 1 to {HatStates.MaxHats}.");
					}

					if (!Enum.IsDefined(hat.Direction))
					{
						Error("hat.direction", $"{path}.direction", "A hat has eight directions.");
					}

					if (CheckDevice(hat.Device, $"{path}.device") is { } hatDevice
					    && Identity(hatDevice)?.HatCount is { } hats && hat.Hat > hats)
					{
						Warning("hat.missing", $"{path}.hat", hats == 0
							? $"'{hatDevice.Name ?? hat.Device}' has no hat on this system."
							: $"'{hatDevice.Name ?? hat.Device}' has only {(hats == 1 ? "1 hat" : $"{hats} hats")} on this system.");
					}

					break;
				case ProcessSourceDto process:
					CheckProgram(process.Program, $"{path}.program");
					break;
				case ComputedButtonSourceDto computed:
					CheckComputed(computed.Source, CustomOutputs.Button, path);
					break;
			}
		}

		private DeviceDto? CheckDevice(string alias, string path)
		{
			if (profile.Devices.TryGetValue(alias, out var device))
			{
				return device;
			}

			Error("device.unknown", path, $"There is no device '{alias}'.");
			return null;
		}

		private static DeviceIdentityDto? Identity(DeviceDto device) =>
			DeviceMatching.CurrentPlatform is { } platform ? device.Identities?.GetValueOrDefault(platform) : null;

		private static bool HasAxis(DeviceDto device, Axis axis) =>
			Identity(device)?.Axes is not { } axes || axes.Contains(axis);

		private void CheckTarget(AxisTargetDto target, string path)
		{
			if (CheckOutput(target.Output, $"{path}.output") is { Axes: { } axes } output && !axes.Contains(target.Axis))
			{
				Error("output.axis", $"{path}.axis",
					$"'{output.Name ?? target.Output}' has no axis {target.Axis.ToStringFast()}.");
			}
		}

		private void CheckTarget(ButtonTargetDto target, string path)
		{
			CheckSupported(target, path);
			switch (target)
			{
				case OutputButtonTargetDto button:
					CheckOutputButton(button.Output, button.Button, path);
					break;
				case ScrollTargetDto { Amount: < 1 }:
					Error("value.range", $"{path}.amount", "Scrolling needs an amount of at least 1.");
					break;
			}
		}

		private void CheckOutputButton(string id, int button, string path)
		{
			if (button < 1)
			{
				Error("button.number", $"{path}.button", "Buttons are numbered from 1.");
			}

			if (CheckOutput(id, $"{path}.output") is { ButtonCount: { } count } output && button > count)
			{
				Error("output.button", $"{path}.button", $"'{output.Name ?? id}' has only {count} buttons.");
			}
		}

		private OutputDto? CheckOutput(string id, string path)
		{
			if (_Outputs.TryGetValue(id, out var output))
			{
				return output;
			}

			Error("output.unknown", path, $"There is no output device '{id}'.");
			return null;
		}

		private void CheckModifiers(ImmutableArray<ModifierDto> modifiers, string path)
		{
			for (var index = 0; index < modifiers.Length; index++)
			{
				CheckModifier(modifiers[index], $"{path}[{index}]");
			}
		}

		private void CheckModifier(ModifierDto? modifier, string path)
		{
			CheckSupported(modifier, path);
			switch (modifier)
			{
				case CurveReferenceDto reference:
					if (!_Curves.ContainsKey(reference.Curve))
					{
						Error("curve.unknown", $"{path}.curve", $"There is no curve '{reference.Curve}'.");
					}

					break;
				case CurveDto curve:
					CheckFinite(curve.Max, $"{path}.max");
					CheckPositive(curve.Exponent, $"{path}.exponent");
					CheckRange(curve.LinearShare, 0, 1, $"{path}.linearShare");
					CheckRange(curve.Saturation, 0, 1, $"{path}.saturation", includeMin: false);
					break;
				case BlendedCurveDto blended:
					CheckModifier(blended.Normal, $"{path}.normal");
					CheckModifier(blended.Precision, $"{path}.precision");
					CheckModifier(blended.FactorCurve, $"{path}.factorCurve");
					if (blended.Factors.IsDefaultOrEmpty)
					{
						Error("blend.no-factor", $"{path}.factors", "A blended curve needs an axis that controls it.");
					}

					CheckModifiers(blended.Factors.OrEmpty(), $"{path}.factors");
					for (var index = 0; index < blended.Factors.OrEmpty().Length; index++)
					{
						CheckLever(blended.Factors[index], $"{path}.factors[{index}]");
					}

					CheckFinite(blended.FactorLow, $"{path}.factorLow");
					CheckFinite(blended.FactorHigh, $"{path}.factorHigh");
					CheckFinite(blended.RestThreshold, $"{path}.restThreshold");
					CheckFinite(blended.OffsetFadeStart, $"{path}.offsetFadeStart");
					CheckFinite(blended.OffsetFadeEnd, $"{path}.offsetFadeEnd");
					CheckDuration(blended.OffsetDecayMs, $"{path}.offsetDecayMs");
					CheckDuration(blended.LeverSmoothingMs, $"{path}.leverSmoothingMs");
					break;
				case WhenPressedDto whenPressed:
					if (whenPressed.Buttons.IsDefaultOrEmpty)
					{
						Error("when-pressed.no-button", $"{path}.buttons", "This needs at least one button.");
					}

					for (var index = 0; index < whenPressed.Buttons.OrEmpty().Length; index++)
					{
						CheckSource(whenPressed.Buttons[index], $"{path}.buttons[{index}]");
					}

					CheckModifier(whenPressed.Pressed, $"{path}.pressed");
					CheckModifier(whenPressed.NotPressed, $"{path}.notPressed");
					break;
				case AxisValueDto axisValue:
					CheckDeviceAxisOnly(axisValue.Source, $"{path}.source");
					CheckReading(axisValue.Source, false, $"{path}.source", "lever");
					CheckModifier(axisValue.Modifier, $"{path}.modifier");
					break;
				case CustomModifierDto custom:
					CheckCustom(custom, CustomCategories.Modifier, path);
					break;
			}
		}

		private void CheckActions(ImmutableArray<MacroActionDto>? actions, string path)
		{
			for (var index = 0; index < actions.OrEmpty().Length; index++)
			{
				CheckAction(actions.OrEmpty()[index], $"{path}[{index}]");
			}
		}

		private void CheckAction(MacroActionDto action, string path)
		{
			CheckSupported(action, path);
			switch (action)
			{
				case PressDto press:
					CheckOutputButton(press.Output, press.Button, path);
					break;
				case ReleaseDto release:
					CheckOutputButton(release.Output, release.Button, path);
					break;
				case WaitDto wait:
					CheckDuration(wait.DurationMs, $"{path}.durationMs");
					break;
				case MoveMouseToDto move:
					CheckRange(move.X, 0, 1, $"{path}.x");
					CheckRange(move.Y, 0, 1, $"{path}.y");
					break;
				case ScrollDto { Amount: < 1 }:
					Error("value.range", $"{path}.amount", "Scrolling needs an amount of at least 1.");
					break;
				case ActivateLayerDto activate:
					CheckLayer(activate.Layer, $"{path}.layer");
					break;
				case DeactivateLayerDto deactivate:
					CheckLayer(deactivate.Layer, $"{path}.layer");
					break;
				case CycleLayersActionDto cycle:
					CheckLayerList(cycle.Layers, $"{path}.layers");
					break;
				case CustomActionDto custom:
					CheckCustom(custom, CustomCategories.MacroAction, path);
					break;
			}
		}

		private static bool SameTarget(AxisTargetDto a, AxisTargetDto b) =>
			a.Axis == b.Axis && ProfileIds.Comparer.Equals(a.Output, b.Output);

		private static ImmutableArray<(AxisTargetDto Target, string Path)> AxisTargets(RouteDto route) => route switch
		{
			AxisRouteDto axis => [(axis.Target, "target")],
			MergedAxisRouteDto merged => [(merged.Target, "target")],
			FineAxisRouteDto fine => [(fine.Coarse, "coarse"), (fine.Fine, "fine")],
			// Both directions on one axis are a single route.
			AbsoluteRelativeRouteDto relative when SameTarget(relative.Increase, relative.Decrease) =>
				[(relative.Increase, "increase")],
			AbsoluteRelativeRouteDto relative => [(relative.Increase, "increase"), (relative.Decrease, "decrease")],
			_ => [],
		};

		private void CheckAxisTargets()
		{
			var claimed = new Dictionary<(string Layer, string Output, Axis Axis), RouteDto>();
			for (var index = 0; index < _Routes.Length; index++)
			{
				foreach (var (target, name) in AxisTargets(_Routes[index]))
				{
					var key = (ProfileIds.Normalize(_Routes[index].Layer), ProfileIds.Normalize(target.Output), target.Axis);
					if (claimed.TryGetValue(key, out var other))
					{
						if (!ReferenceEquals(other, _Routes[index]))
						{
							Error("axis.claimed", $"routes[{index}].{name}",
								$"The route '{other.Id}' already drives this output axis in the same layer.");
						}
					}
					else
					{
						claimed.Add(key, _Routes[index]);
					}
				}
			}

			CheckAxisPairs();
		}

		/// <summary>
		/// The two halves of a fine axis share one evaluation, so a layer has to take over both or none.
		/// </summary>
		private void CheckAxisPairs()
		{
			var pairs = _Routes
				.Where(static route => route is FineAxisRouteDto or AbsoluteRelativeRouteDto && AxisTargets(route).Length == 2)
				.ToArray();
			if (pairs.Length == 0)
			{
				return;
			}

			var halved = _Layers.Select(layer => FindHalved(layer, pairs)).ToArray();
			for (var index = 0; index < _Layers.Length; index++)
			{
				var layer = _Layers[index];
				var inherited = FindLayer(layer.Base ?? LayerDto.MainId) is { } parent && !ProfileIds.IsMain(layer.Id)
					? halved[_Layers.IndexOf(parent)]
					: [];
				foreach (var pair in halved[index].Except(inherited))
				{
					Error("axis.half-override", $"layers[{index}]",
						$"The layer '{layer.Name ?? layer.Id}' replaces only one of the two output axes of '{pair.Id}'. Replace both or none.");
				}
			}
		}

		private void CheckFinite(double? value, string path)
		{
			if (value is { } number && !double.IsFinite(number))
			{
				Error("value.finite", path, "This is not a usable number.");
			}
		}

		private void CheckPositive(double? value, string path)
		{
			if (value is { } number && !(number > 0 && double.IsFinite(number)))
			{
				Error("value.range", path, $"{Text(number)} is not above 0.");
			}
		}

		private void CheckRange(double? value, double min, double max, string path,
			bool includeMin = true, bool includeMax = true)
		{
			if (value is not { } number)
			{
				return;
			}

			var aboveMin = includeMin ? number >= min : number > min;
			var belowMax = includeMax ? number <= max : number < max;
			if (!aboveMin || !belowMax)
			{
				Error("value.range", path,
					$"{Text(number)} is not between {Text(min)}{(includeMin ? "" : " (excluded)")} and {Text(max)}{(includeMax ? "" : " (excluded)")}.");
			}
		}

		private void CheckDuration(double? milliseconds, string path, bool allowZero = true)
		{
			// TimeSpan throws far above this, and no setting needs more than a day.
			const double max = 24 * 60 * 60 * 1000;
			CheckRange(milliseconds, 0, max, path, includeMin: allowZero);
		}

		private static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);
	}
}
