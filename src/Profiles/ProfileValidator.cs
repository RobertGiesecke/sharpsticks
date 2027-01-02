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
	/// <param name="knowsWindowInFront">
	/// False where this PC doesn't say which window is in front, as with Wayland. Whatever asks for a program in front
	/// gets a warning then (<see cref="FocusWarnings"/>): it is about this PC and no fault of the profile.
	/// </param>
	public static ImmutableArray<ProfileProblem> Validate(LoadedProfile profile, CustomKinds? customTypes = null, bool knowsWindowInFront = true) =>
		new Walker(profile, customTypes ?? CustomKinds.Empty, knowsWindowInFront).Run();

	/// <summary>The connections that a profile uses, whether they are there or not.</summary>
	internal static ImmutableArray<UsedConnection> ConnectionsOf(LoadedProfile profile, CustomKinds customTypes)
	{
		// It visits every place that can have one, also inside curves and macros.
		var walker = new Walker(profile with { Connections = StoredConnections.Empty }, customTypes, knowsWindowInFront: true);
		walker.Run();
		return [..walker.UsedConnections.Distinct()];
	}

	private sealed partial class Walker(LoadedProfile profile, CustomKinds customTypes, bool knowsWindowInFront)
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
			CheckModesMore();
			CheckSharedSettings();
			CheckNotImported();
			for (var index = 0; index < _Routes.Length; index++)
			{
				CheckRoute(_Routes[index], $"routes[{index}]");
			}

			CheckValueOutputs();
			CheckReplaces();
			CheckAxisTargets();
			CheckCircles();
			CheckModes();
			CheckCascades();
			CheckChoosingOnly();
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
				return path.AsSpan(0, end) is "curves" or "computed" or "devices" or "outputs" or "namedSettings" && key.Length > 0 ? [key] : [];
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
				"valueOutputs" when index < _ValueOutputs.Length => _ValueOutputs[index].Id,
				_ => null,
			};
			return string.IsNullOrEmpty(id) ? [] : [id];
		}

		private void CheckSupported(object? dto, string path)
		{
			// What an importer only noted is no error, see CheckNotImported.
			if (dto is IUnsupportedDto { Why: null } unsupported)
			{
				Error("unsupported", path,
					$"'{unsupported.Description}' could not be exported from the script. Replace or delete it.");
			}
		}

		private void CheckNotImported()
		{
			foreach (var part in NotImported.In(_Document))
			{
				Warning(NotImported.Code, part.Path, NotImported.Text(_Document, part));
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

			foreach (var id in _Computed.Keys.Where(static id => !DirectSources.IsDirect(id)))
			{
				CheckId(id, $"computed.{id}");
			}

			foreach (var id in _Document.NamedSettings?.Keys ?? [])
			{
				CheckId(id, $"namedSettings.{id}");
			}

			var controls = _Document.LayerControls.OrEmpty();
			for (var index = 0; index < controls.Length; index++)
			{
				CheckId(controls[index].Id, $"layerControls[{index}].id");
			}

			for (var index = 0; index < _ValueOutputs.Length; index++)
			{
				CheckId(_ValueOutputs[index].Id, $"valueOutputs[{index}].id");
				var rules = _ValueOutputs[index].Rules.OrEmpty();
				for (var rule = 0; rule < rules.Length; rule++)
				{
					CheckId(rules[rule].Id, $"valueOutputs[{index}].rules[{rule}].id");
				}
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
				CheckStartingProgram(programs[index], $"activation.programs[{index}]");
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
			foreach (var (alias, device) in profile.Missing)
			{
				Error("device.library.missing", $"devices.{alias}", $"The device library of this PC has no '{device.Name ?? alias}'.");
			}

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

					if (axis.Ends is { } ends)
					{
						CheckEnds(ends, $"{path}.axes.{name}.ends");
					}
				}

				CheckNumbers(device.Buttons?.Keys, $"{path}.buttons", "button");
				CheckNumbers(device.Hats?.Keys, $"{path}.hats", "hat");
				CheckDirections(device.Hats, $"{path}.hats");
				CheckGroups(device, $"{path}.groups");
			}
		}

		/// <summary>A part that names an input the device doesn't have is no problem: other hardware can stand for the same device.</summary>
		private void CheckGroups(DeviceDto device, string path)
		{
			if (device.Groups is not { IsEmpty: false } groups)
			{
				return;
			}

			CheckCase(groups.Keys, path, "group");
			var seen = new Dictionary<DeviceInput, string>();
			foreach (var (id, group) in groups)
			{
				foreach (var (key, part) in group.Parts ?? ImmutableSortedDictionary<string, GroupPartDto>.Empty)
				{
					var partPath = $"{path}.{id}.parts.{key}";
					if (GroupParts.Find(group.Kind, key) is not { } kind)
					{
						Error("group.part.unknown", partPath, $"{GroupParts.KindName(group.Kind)}: there is no part '{key}'.");
						continue;
					}

					var name = $"{InputNames.OfGroup(device, id)} {kind.Word}";
					if (kind.IsAxis ? part is { Button: not null } or { Hat: not null } or { Direction: not null } : part.Axis is not null)
					{
						Error("group.part.kind", partPath, kind.IsAxis ? $"'{name}' is an axis, not a button." : $"'{name}' is a button, not an axis.");
					}
					else if (part.Hat is null != part.Direction is null)
					{
						Error("group.part.kind", partPath, $"'{name}' needs the number of a hat and a direction.");
					}

					if (part.Button < 1)
					{
						Error("button.number", $"{partPath}.button", "Buttons are numbered from 1.");
					}

					if (part.Hat is < 1 or > HatStates.MaxHats)
					{
						Error("hat.number", $"{partPath}.hat", $"Hats are numbered from 1 to {HatStates.MaxHats}.");
					}

					foreach (var input in part.Inputs)
					{
						if (!seen.TryAdd(input, name))
						{
							Error("group.part.duplicate", partPath, $"{InputNames.Word(input)} is already '{seen[input]}'. It can't be '{name}' as well.");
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

				CheckHatsOf(output, path);
				CheckAtStart(output, path);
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

				foreach (var (name, smoothing) in output.Smoothed ?? ImmutableSortedDictionary<string, SmoothingDto>.Empty)
				{
					if (!ControlNames.TryParseAxis(name, out _))
					{
						Error("axis.unknown", $"{path}.smoothed.{name}", $"There is no axis '{name}'.");
					}

					CheckSmoothing(smoothing, $"{path}.smoothed.{name}");
				}
			}
		}

		private void CheckLayers()
		{
			if (!_Layers.Any(static layer => ProfileIds.IsMain(layer.Id)))
			{
				Error("layer.no-main", "layers", "The main mode is missing.");
			}

			for (var index = 0; index < _Layers.Length; index++)
			{
				var layer = _Layers[index];
				var path = $"layers[{index}]";
				if (layer.Base is not null)
				{
					if (ProfileIds.IsMain(layer.Id))
					{
						Error("layer.main-base", $"{path}.base", "The main mode can't be the child of another mode.");
					}
					else
					{
						CheckLayer(layer.Base, $"{path}.base");
					}

					if (IsInBaseCycle(layer))
					{
						Error("layer.cycle", $"{path}.base", $"The parents of the mode '{layer.Name ?? layer.Id}' lead back to it.");
					}
				}

				CheckBlocks(layer, path);
				CheckTakesOverNothing(layer, path);

				CheckActions(layer.OnActivated, $"{path}.onActivated");
				CheckActions(layer.OnDeactivated, $"{path}.onDeactivated");
			}
		}

		/// <summary>The place of each mode in <see cref="_Layers"/>. Of two with the same id it is the first one.</summary>
		private Dictionary<string, int>? _LayerPlaces;

		private LayerDto? FindLayer(string? id) => ModeOf(id) is >= 0 and var place ? _Layers[place] : null;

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
				Error("layer.unknown", path, $"There is no mode '{id}'.");
			}
		}

		private void CheckLayerList(ImmutableArray<string> layers, string path)
		{
			if (layers.IsDefaultOrEmpty)
			{
				Error("layer.cycle-empty", path, "Switching through modes needs at least one.");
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
				if (controls[index] is HoldLayerDto)
				{
					CheckCondition(controls[index].Source, $"{path}.source");
				}
				else
				{
					CheckSource(controls[index].Source, $"{path}.source");
				}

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
			ModifierChainDto chain => chain.Steps.OrEmpty().Any(step => Refers(step, id, visited)),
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
					CheckMacro(macro, path);
					break;
				case StepsRouteDto steps:
					CheckStepsOfAxis(steps, path);
					break;
				case MergedAxisRouteDto merged:
					CheckMergedInput(merged.First, $"{path}.first");
					CheckMergedInput(merged.Second, $"{path}.second");
					CheckTarget(merged.Target, $"{path}.target");
					CheckModifier(merged.Modifier, $"{path}.modifier");
					break;
				case FineAxisRouteDto fine:
					CheckFineAxis(fine, path);
					break;
				case AbsoluteRelativeRouteDto relative:
					CheckAbsoluteRelative(relative, path);
					break;
				case SplitAxisRouteDto split:
					CheckSplit(split, path);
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
			var input = DeviceInput.Of(source.Axis);
			return InputNames.IsNamed(device, input)
				? InputNames.Name(device, input)
				: $"{InputNames.Shown(device, input)} of '{device.Name ?? source.Device}'";
		}

		/// <summary>The device's word for an input that is shown as a part of a group, after a message that counts what the device reports.</summary>
		private static string AsReported(DeviceDto device, DeviceInput input) =>
			InputNames.Shown(device, input) is var shown && shown != InputNames.Word(input) ? $" '{shown}' is {InputNames.Word(input)}." : string.Empty;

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

				if (zone.Target is { } target)
				{
					CheckTarget(target, $"{zonePath}.target");
				}

				CheckDuration(zone.PulseMs, $"{zonePath}.pulseMs", allowZero: zone.Mode != AxisZoneTriggerMode.Pulse);
				CheckNamed(zone.Settings, SharedSettingTypes.Zones, $"{zonePath}.settings");
			}
		}

		private void CheckFineAxis(FineAxisRouteDto fine, string path)
		{
			CheckPosition(fine.Source, $"{path}.source");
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
			if ((fine.Overflow ?? FineAxisOptions.DefaultOverflow) != FineAxisOptions.DefaultOverflow && fine.SwitchAxes.OrEmpty().IsEmpty)
			{
				Warning("fine-axis.no-lever", $"{path}.overflow", "This has no effect without a lever.");
			}

			if (Smoothings.Differ(_Document, fine))
			{
				Warning("fine-axis.smoothing", path, "The two outputs are smoothed in different ways, so they don't add up while they move.");
			}
		}

		private void CheckSplit(SplitAxisRouteDto split, string path)
		{
			CheckPosition(split.Source, $"{path}.source");
			CheckHalf(split.Lower, $"{path}.{SplitAxisRouteDto.LowerPath}");
			CheckHalf(split.Upper, $"{path}.{SplitAxisRouteDto.UpperPath}");
			if (split is { Lower.Target: { } lower, Upper.Target: { } upper } && SameTarget(lower, upper))
			{
				Error("split.same-target", $"{path}.{SplitAxisRouteDto.UpperPath}.target", "The two halves need different output axes.");
			}

			var (low, high) = split.Source is DeviceAxisSourceDto axis && AxisReading.Of(profile.Devices, axis, split.HasPositions) is { IsChoiceMissing: false } reading
				? (reading.Mode == AxisMode.Unsigned ? 0.0 : -1.0, 1.0)
				: RangeOf(split.Source) ?? (-1.0, 1.0);
			var at = split.SplitAt ?? SplitMath.Middle(low);
			CheckRange(split.SplitAt, low, high, $"{path}.splitAt", includeMin: false, includeMax: false);
			CheckRange(split.Gap, 0, double.MaxValue, $"{path}.gap");
			if (at > low && at < high && split.Gap is >= 0.0 and var gap && gap >= Math.Min(at - low, high - at))
			{
				Error("split.no-travel", $"{path}.gap", $"The gap reaches the {(at - low <= high - at ? "lower" : "upper")} end of the input, so that half never moves anything. It has to be below {Text(Math.Round(Math.Min(at - low, high - at), 6))}.");
			}

			void CheckHalf(SplitHalfDto half, string halfPath)
			{
				if (half.Target is { } target)
				{
					CheckTarget(target, $"{halfPath}.target");
				}

				CheckModifier(half.Modifier, $"{halfPath}.modifier");
			}
		}

		private void CheckAbsoluteRelative(AbsoluteRelativeRouteDto route, string path)
		{
			CheckPosition(route.Source, $"{path}.source");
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

		private void CheckPosition(AxisSourceDto source, string path)
		{
			CheckSource(source, path);
			if (source is MouseAxisSourceDto)
			{
				Error("source.no-position", path, "This needs a position, and the mouse reports only movement. Use the axis of a device or a computed input.");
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
							$"'{device.Name ?? axis.Device}' has no axis {axis.Axis.ToStringFast()} on this system.{AsReported(device, DeviceInput.Of(axis.Axis))}");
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
							$"'{device.Name ?? button.Device}' has {Only(count, "button")} on this system.{AsReported(device, DeviceInput.OfButton(button.Button))}");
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
							: $"'{hatDevice.Name ?? hat.Device}' has only {(hats == 1 ? "1 hat" : $"{hats} hats")} on this system.{AsReported(hatDevice, DeviceInput.OfHat(hat.Hat, hat.Direction))}");
					}

					break;
				case ProcessSourceDto process:
					CheckProgram(process.Program, $"{path}.program");
					if (process.Condition == ProcessConditionKind.Focused && !knowsWindowInFront)
					{
						Warning(FocusWarnings.StateCode, $"{path}.condition", FocusWarnings.Source(process.Program));
					}

					break;
				case ComputedButtonSourceDto computed:
					CheckComputed(computed.Source, CustomOutputs.Button, path);
					break;
				case PressSourceDto press:
					CheckPress(press, path);
					break;
				case ExpressionSourceDto:
					Error("expression.place", path, "Only a state, a mode and a rule of an output can have an expression themselves. Make a state of it, and use that here.");
					break;
			}
		}

		private DeviceDto? CheckDevice(string alias, string path)
		{
			if (profile.Devices.TryGetValue(alias, out var device))
			{
				return device;
			}

			var ignored = profile.Ignored.FirstOrDefault(device => ProfileIds.Comparer.Equals(device.Key, alias)).Value;
			Error("device.unknown", path, ignored is null
				? profile.Missing.Keys.Contains(alias, ProfileIds.Comparer) ? $"The device library of this PC has no '{alias}'." : $"There is no device '{alias}'."
				: $"This profile ignores '{ignored.Name ?? alias}'. Stop ignoring it, or use another device.");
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
				case OutputHatTargetDto hat:
					CheckOutputHat(hat.Output, hat.Hat, hat.Direction, path);
					break;
				case MouseMoveTargetDto move:
					CheckMouseMove(move, path);
					break;
				case ScrollTargetDto { Amount: < 1 }:
					Error("value.range", $"{path}.amount", "Scrolling needs an amount of at least 1.");
					break;
				case CustomButtonTargetDto custom:
					CheckCustom(custom, CustomCategories.Output, path);
					break;
			}
		}

		private void CheckOutputButton(string id, int button, string path)
		{
			if (button < 1)
			{
				Error("button.number", $"{path}.button", "Buttons are numbered from 1.");
			}

			// A count that is wrong itself is reported at the output device, once.
			if (CheckOutput(id, $"{path}.output") is { ButtonCount: >= 0 and var count } output && button > count)
			{
				Error("output.button", $"{path}.button", $"'{output.Name ?? id}' has {Only(count, "button")}.");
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
					CheckFade(blended, path);
					break;
				case PointCurveDto points:
					CheckPoints(points, path);
					break;
				case RoundDeadzoneDto deadzone:
					CheckRoundDeadzone(deadzone, path);
					break;
				case TrimDto trim:
					CheckTrim(trim, path);
					break;
				case SmoothingDto smoothing:
					CheckSmoothing(smoothing, path);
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
					CheckPosition(axisValue.Source, $"{path}.source");
					CheckReading(axisValue.Source, false, $"{path}.source", "lever");
					CheckModifier(axisValue.Modifier, $"{path}.modifier");
					break;
				case ModifierChainDto chain:
					CheckSteps(chain.Steps.OrEmpty(), $"{path}.steps");
					break;
				case CustomModifierDto custom:
					CheckCustom(custom, CustomCategories.Modifier, path);
					break;
			}
		}

		private void CheckSmoothing(SmoothingDto smoothing, string path)
		{
			CheckRange(smoothing.IgnoreSpikesMs, 0, Smoothing.LongestSpike.TotalMilliseconds, $"{path}.ignoreSpikesMs");
			CheckDuration(smoothing.OverMs, $"{path}.overMs");
			CheckRange(smoothing.FollowFastMoves, 0, 1, $"{path}.followFastMoves");
			CheckDuration(smoothing.FallingMs, $"{path}.fallingMs");
			CheckDuration(smoothing.FullTravelMs, $"{path}.fullTravelMs");
		}

		/// <summary>The library only fades what a blend holds if the two are in order. Each is 1 if it isn't set.</summary>
		private void CheckFade(BlendedCurveDto blend, string path)
		{
			var (start, end) = (blend.OffsetFadeStart ?? 1.0, blend.OffsetFadeEnd ?? 1.0);
			if (blend.Stateful == true && (start != 1.0 || end != 1.0) && !(start < end))
			{
				Warning("blend.no-fade", $"{path}.{(start != 1.0 ? CurveTunes.FadeStart : CurveTunes.FadeEnd)}", "The held value doesn't fade, because 'Fades from' isn't below 'Fades to'.");
			}
		}

		private void CheckSteps(ImmutableArray<ModifierDto> steps, string path)
		{
			if (steps.IsEmpty)
			{
				Warning("chain.no-step", path, "This list has no steps, so it changes nothing.");
			}

			CheckModifiers(steps, path);
			for (var index = 1; index < steps.Length; index++)
			{
				if (IgnoresInput(steps[index], 0))
				{
					Warning("chain.no-effect", $"{path}[{index}]", "The steps before this one have no effect.");
				}
			}
		}

		/// <summary>Whether it gives the same whatever comes in, because it reads another axis instead.</summary>
		private bool IgnoresInput(ModifierDto? modifier, int depth) => modifier switch
		{
			// Curves that refer to each other in a circle are an error of their own.
			_ when depth > 8 => false,
			AxisValueDto => true,
			CurveReferenceDto reference => IgnoresInput(_Curves.GetValueOrDefault(reference.Curve), depth + 1),
			ModifierChainDto chain => chain.Steps.OrEmpty().Any(step => IgnoresInput(step, depth + 1)),
			_ => false,
		};

		private void CheckActions(ImmutableArray<MacroActionDto>? actions, string path)
		{
			for (var index = 0; index < actions.OrEmpty().Length; index++)
			{
				// What is wrong with an output that was pressed before is said there. A tap is one thing for the user.
				if (actions.OrEmpty()[index] is ReleaseCustomDto release && actions.OrEmpty().Take(index).OfType<PressCustomDto>().Any(press => press.Target.Equals(release.Target)))
				{
					continue;
				}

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
				case PressHatDto hat:
					CheckOutputHat(hat.Output, hat.Hat, hat.Direction, path);
					break;
				case ReleaseHatDto hat:
					CheckOutputHat(hat.Output, hat.Hat, hat.Direction, path);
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
				case PressCustomDto or ReleaseCustomDto:
					CheckCustom((ICustomDto)action, CustomCategories.Output, path);
					break;
				default:
					CheckMacroStep(action, path);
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
			SplitAxisRouteDto split =>
			[
				..split.Lower.Target is { } lower ? [(lower, $"{SplitAxisRouteDto.LowerPath}.target")] : ImmutableArray<(AxisTargetDto, string)>.Empty,
				..split.Upper.Target is { } upper ? [(upper, $"{SplitAxisRouteDto.UpperPath}.target")] : ImmutableArray<(AxisTargetDto, string)>.Empty,
			],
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
								$"The route '{other.Id}' already drives this output axis in the same mode.");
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
						$"The mode '{layer.Name ?? layer.Id}' replaces only one of the two output axes of '{pair.Id}'. Replace both or none.");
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

		/// <summary>"no buttons", "only 1 button", "only 12 buttons".</summary>
		private static string Only(int count, string what) => count switch
		{
			0 => $"no {what}s",
			1 => $"only 1 {what}",
			_ => string.Create(CultureInfo.InvariantCulture, $"only {count} {what}s"),
		};
	}
}
