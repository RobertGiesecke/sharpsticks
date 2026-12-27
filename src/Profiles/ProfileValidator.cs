using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>
/// Checks a profile without opening a device. Reports every problem instead of stopping at the
/// first, so an editor can mark them all.
/// </summary>
public static class ProfileValidator
{
	/// <param name="profile">The profile and its devices.</param>
	/// <param name="customTypes">The custom modifiers the calling program contains.</param>
	public static ImmutableArray<ProfileProblem> Validate(LoadedProfile profile,
		IReadOnlySet<string>? customTypes = null) =>
		new Walker(profile, customTypes).Run();

	private sealed class Walker(LoadedProfile profile, IReadOnlySet<string>? customTypes)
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
			CheckLayerControls();
			for (var index = 0; index < _Routes.Length; index++)
			{
				CheckRoute(_Routes[index], $"routes[{index}]");
			}

			CheckAxisTargets();
			return _Problems.ToImmutable();
		}

		private void Error(string code, string path, string message) => Add(ProblemSeverity.Error, code, path, message);
		private void Warning(string code, string path, string message) => Add(ProblemSeverity.Warning, code, path, message);

		private void Add(ProblemSeverity severity, string code, string path, string message) =>
			_Problems.Add(new() { Severity = severity, Code = code, Path = path, Message = message });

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

			Warning("activation.unsupported", "activation", "Programs can't start a profile yet. Start it by hand.");
			for (var index = 0; index < programs.Length; index++)
			{
				CheckProgram(programs[index], $"activation.programs[{index}]");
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
						Warning("neutral.unsupported", $"{path}.axes.{name}.neutral",
							"The neutral position is stored, but not used yet when the device is unplugged.");
						CheckNeutral(neutral, $"{path}.axes.{name}.neutral");
					}
				}

				CheckNumbers(device.Buttons?.Keys, $"{path}.buttons", "button");
				CheckNumbers(device.Hats?.Keys, $"{path}.hats", "hat");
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

			if (!packages.IsEmpty)
			{
				Warning("packages.unsupported", "packages", "Extension packages are stored, but not used yet.");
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

				if (layer.Blocks.OrEmpty().Length > 0)
				{
					Error("block.unsupported", $"{path}.blocks", "Blocking inherited routes is not supported yet.");
				}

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
			_ => false,
		};

		private void CheckRoute(RouteDto route, string path)
		{
			CheckLayer(route.Layer, $"{path}.layer");
			if (route.Replaces is not null)
			{
				Error("replaces.unsupported", $"{path}.replaces", "Overriding single inherited routes is not supported yet.");
			}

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

					CheckRange(axis.Deadzone, 0, 1, $"{path}.deadzone", includeMax: false);
					break;
				case MouseAxisSourceDto mouse:
					CheckPositive(mouse.CountsPerUnit, $"{path}.countsPerUnit");
					if (mouse.Recenter is { } recenter)
					{
						CheckSource(recenter, $"{path}.recenter");
					}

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
					CheckDevice(hat.Device, $"{path}.device");
					Error("hat.unsupported", path, "Hat switches are not supported yet.");
					break;
				case ProcessSourceDto process:
					CheckProgram(process.Program, $"{path}.program");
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
					CheckModifier(axisValue.Modifier, $"{path}.modifier");
					break;
				case CustomModifierDto custom:
					if (customTypes?.Contains(custom.Type) != true)
					{
						Error("modifier.custom.unknown", path, custom.Package is null
							? $"This needs the custom modifier '{custom.Type}'."
							: $"This needs the custom modifier '{custom.Type}' from the package '{custom.Package}'.");
					}

					if (custom.Package is { } id
					    && !_Document.Packages.OrEmpty().Any(package => ProfileIds.Comparer.Equals(package.Id, id)))
					{
						Error("package.unknown", $"{path}.package", $"The package '{id}' is not in the profile's list.");
					}

					break;
			}
		}

		private void CheckActions(ImmutableArray<MacroActionDto>? actions, string path)
		{
			for (var index = 0; index < actions.OrEmpty().Length; index++)
			{
				var actionPath = $"{path}[{index}]";
				CheckSupported(actions.OrEmpty()[index], actionPath);
				switch (actions.OrEmpty()[index])
				{
					case PressDto press:
						CheckOutputButton(press.Output, press.Button, actionPath);
						break;
					case ReleaseDto release:
						CheckOutputButton(release.Output, release.Button, actionPath);
						break;
					case WaitDto wait:
						CheckDuration(wait.DurationMs, $"{actionPath}.durationMs");
						break;
					case MoveMouseToDto move:
						CheckRange(move.X, 0, 1, $"{actionPath}.x");
						CheckRange(move.Y, 0, 1, $"{actionPath}.y");
						break;
					case ScrollDto { Amount: < 1 }:
						Error("value.range", $"{actionPath}.amount", "Scrolling needs an amount of at least 1.");
						break;
					case ActivateLayerDto activate:
						CheckLayer(activate.Layer, $"{actionPath}.layer");
						break;
					case DeactivateLayerDto deactivate:
						CheckLayer(deactivate.Layer, $"{actionPath}.layer");
						break;
					case CycleLayersActionDto cycle:
						CheckLayerList(cycle.Layers, $"{actionPath}.layers");
						break;
				}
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
								$"The route '{other.Name ?? other.Id}' already drives this output axis in the same layer.");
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
						$"The layer '{layer.Name ?? layer.Id}' replaces only one of the two output axes of '{pair.Name ?? pair.Id}'. Replace both or none.");
				}
			}
		}

		/// <summary>The pairs of which one half works in a layer. Follows the rules of the runtime's routing table.</summary>
		private HashSet<RouteDto> FindHalved(LayerDto layer, RouteDto[] pairs)
		{
			var hiddenSources = new HashSet<string>();
			var claimed = new HashSet<(string, Axis)>();
			var halved = new HashSet<RouteDto>();
			var current = layer;
			for (var steps = 0; current is not null && steps < _Layers.Length; steps++)
			{
				var active = new List<(string? Source, ImmutableArray<(string, Axis)> Targets)>();
				foreach (var route in _Routes.Where(route => ProfileIds.Comparer.Equals(route.Layer, current.Id)))
				{
					var source = SourceKey(route);
					if (source is not null && hiddenSources.Contains(source))
					{
						continue;
					}

					var targets = AxisTargets(route).Select(static target => TargetKey(target.Target)).ToImmutableArray();
					var free = targets.Where(target => !claimed.Contains(target)).ToImmutableArray();
					if (pairs.Contains(route) && free.Length == 1)
					{
						halved.Add(route);
					}

					if (targets.IsEmpty || !free.IsEmpty)
					{
						active.Add((source, free));
					}
				}

				foreach (var (source, targets) in active)
				{
					claimed.UnionWith(targets);
					if (source is not null && (current.HideSameSource ?? true))
					{
						hiddenSources.Add(source);
					}
				}

				current = ProfileIds.IsMain(current.Id) ? null : FindLayer(current.Base ?? LayerDto.MainId);
			}

			return halved;
		}

		private static (string, Axis) TargetKey(AxisTargetDto target) => (ProfileIds.Normalize(target.Output), target.Axis);

		/// <summary>What the runtime compares to hide inherited routes. Settings such as a deadzone don't count.</summary>
		private static string? SourceKey(RouteDto route) => route switch
		{
			AxisRouteDto axis => SourceKey(axis.Source),
			ZonesRouteDto zones => SourceKey(zones.Source),
			AxisToMouseRouteDto mouse => SourceKey(mouse.Source),
			AxisToScrollRouteDto scroll => SourceKey(scroll.Source),
			MergedAxisRouteDto merged => SourceKey(merged.First.Source),
			FineAxisRouteDto fine => SourceKey(fine.Source),
			AbsoluteRelativeRouteDto relative => SourceKey(relative.Source),
			_ => null,
		};

		private static string? SourceKey(AxisSourceDto source) => source switch
		{
			DeviceAxisSourceDto axis => $"{ProfileIds.Normalize(axis.Device)}/{axis.Axis}",
			MouseAxisSourceDto mouse => $"mouse:{mouse.Axis}",
			_ => null,
		};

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
