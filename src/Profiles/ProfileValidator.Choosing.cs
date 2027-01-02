using System.Text.Json;

namespace SharpSticks.Profiles;

// Sources that may choose something, but may not press anything, see ChoosesOnlyAttribute.
public static partial class ProfileValidator
{
	/// <summary>A route is worked by a source that must not press anything.</summary>
	internal const string PressesWithoutLeave = "choosing-only.route";

	private sealed partial class Walker
	{
		/// <summary>By id under <c>computed</c>: the source with the mark that it is or that it reads, or null.</summary>
		private readonly Dictionary<string, string?> _ChoosingOnly = [];

		private void CheckChoosingOnly()
		{
			// Nearly all profiles end here.
			if (!_Computed.Values.Any(IsMarked))
			{
				return;
			}

			for (var index = 0; index < _Routes.Length; index++)
			{
				var isMacro = _Routes[index] is MacroRouteDto;
				foreach (var (path, value) in InputsOf(_Routes[index]))
				{
					if (WhyNot(value, isMacro ? "can't start a macro" : "can't be the input of a route") is { } reason)
					{
						Error(PressesWithoutLeave, $"routes[{index}].{path}", reason);
					}
				}
			}

			var controls = _Document.LayerControls.OrEmpty();
			for (var index = 0; index < controls.Length; index++)
			{
				var source = ToJson(controls[index].Source);
				if (WhyNot(source, string.Empty) is null)
				{
					continue;
				}

				ImmutableArray<string> targets = controls[index] switch
				{
					HoldLayerDto hold => [hold.Layer],
					CycleLayersDto cycle => cycle.Layers.OrEmpty(),
					_ => [],
				};
				// One of them is enough to say what is wrong. The other modes often only say the same from their side.
				if (targets.Select(ModeOf).Where(static mode => mode >= 0).SelectMany(target => StepsBySwitching(index, target)).FirstOrDefault() is { } problem)
				{
					Error("choosing-only.mode", $"layerControls[{index}].source", WhyNot(source, problem)!);
				}
			}
		}

		private bool IsMarked(ComputedSourceDto source) => customTypes.Find(source, CustomCategories.Source)?.Schema.ChoosesOnly == true;

		/// <summary>What a route is worked by. What only decides how it does it, such as the lever of a blend, is not among them.</summary>
		private static IEnumerable<(string Path, JsonElement Value)> InputsOf(RouteDto route) => route switch
		{
			ButtonRouteDto button => [("source", ToJson(button.Source))],
			MacroRouteDto macro => [("source", ToJson(macro.Source))],
			AxisRouteDto axis => [("source", ToJson(axis.Source))],
			ZonesRouteDto zones => [("source", ToJson(zones.Source))],
			AxisToMouseRouteDto mouse => [("source", ToJson(mouse.Source))],
			AxisToScrollRouteDto scroll => [("source", ToJson(scroll.Source))],
			FineAxisRouteDto fine => [("source", ToJson(fine.Source))],
			AbsoluteRelativeRouteDto relative => [("source", ToJson(relative.Source))],
			SplitAxisRouteDto split => [("source", ToJson(split.Source))],
			StepsRouteDto steps => [("source", ToJson(steps.Source))],
			MergedAxisRouteDto merged => [("first.source", ToJson(merged.First.Source)), ("second.source", ToJson(merged.Second.Source))],
			_ => [],
		};

		private static JsonElement ToJson(ButtonSourceDto source) => JsonSerializer.SerializeToElement(source, ProfileJsonContext.Default.ButtonSourceDto);
		private static JsonElement ToJson(AxisSourceDto source) => JsonSerializer.SerializeToElement(source, ProfileJsonContext.Default.AxisSourceDto);

		/// <param name="input">A source.</param>
		/// <param name="what">What it can't do.</param>
		/// <returns>The message, or null if the input may do everything.</returns>
		private string? WhyNot(JsonElement input, string what)
		{
			var used = string.Empty;
			if (MarkedIn(input, ref used) is not { } marked)
			{
				return null;
			}

			var (usedName, markedName) = (NameOfComputed(used), NameOfComputed(marked));
			var reason = customTypes.Find(_Computed[marked], CustomCategories.Source)?.Schema.ChoosesOnlyReason;
			return (used == marked, reason) switch
			{
				(true, null) => $"'{markedName}' can't press anything, so it {what}.",
				(true, _) => $"'{markedName}' {what}. {reason}",
				(false, null) => $"'{usedName}' comes from '{markedName}', which can't press anything, so it {what}.",
				(false, _) => $"'{usedName}' comes from '{markedName}', so it {what}. {reason}",
			};
		}

		private string NameOfComputed(string id) => id.StartsWith(ModeMark) ? ModeOf(id[1..]) is >= 0 and var mode ? NameOf(_Layers[mode]) : id[1..] : _Computed[id] is var source && !string.IsNullOrWhiteSpace(source.Name)
			? source.Name
			: customTypes.Find(source, CustomCategories.Source)?.Schema.Label is { Length: > 0 } label && !BuiltInSources.All.Any(kind => kind.Schema.Type == source.Type)
				? label
				: DirectSources.NameOf(id, source);

		/// <summary>
		/// Looks at the JSON, because the settings of a custom type can have a source anywhere. A curve that is only named there
		/// is left out: what it asks for decides how it bends.
		/// </summary>
		/// <param name="value">A source, or the settings of one.</param>
		/// <param name="used">The entry that is named in there.</param>
		/// <returns>The marked one that it is or reads.</returns>
		private string? MarkedIn(JsonElement value, ref string used)
		{
			switch (value.ValueKind)
			{
				case JsonValueKind.Array:
					foreach (var item in value.EnumerateArray())
					{
						if (MarkedIn(item, ref used) is { } marked)
						{
							return marked;
						}
					}

					return null;
				case JsonValueKind.Object:
					if (StringIn(value, ProfileJson.Discriminator) == ComputedSourceDto.Kind && StringIn(value, "source") is { } id && MarkedBehind(id) is { } behind)
					{
						used = id;
						return behind;
					}

					// Whoever can switch a mode would otherwise press something by way of it.
					if (StringIn(value, ProfileJson.Discriminator) == LayerSourceDto.Kind && StringIn(value, "layer") is { } layer && MarkedBehindMode(layer) is { } switched)
					{
						used = ModeMark + layer;
						return switched;
					}

					foreach (var property in value.EnumerateObject())
					{
						if (MarkedIn(property.Value, ref used) is { } marked)
						{
							return marked;
						}
					}

					return null;
				default:
					return null;
			}
		}

		private const char ModeMark = '\0';

		private string? MarkedBehindMode(string layer)
		{
			var key = ModeMark + ProfileIds.Normalize(layer);
			if (_ChoosingOnly.TryGetValue(key, out var known))
			{
				return known;
			}

			_ChoosingOnly.Add(key, null);
			var mode = ModeOf(layer);
			foreach (var control in _Document.LayerControls.OrEmpty())
			{
				ImmutableArray<string> targets = control switch
				{
					HoldLayerDto hold => [hold.Layer],
					CycleLayersDto cycle => cycle.Layers.OrEmpty(),
					_ => [],
				};
				var used = string.Empty;
				if (mode >= 0 && targets.Any(target => ModeOf(target) is >= 0 and var place && WithBases(place).Contains(mode)) && MarkedIn(ToJson(control.Source), ref used) is { } marked)
				{
					return _ChoosingOnly[key] = marked;
				}
			}

			return null;
		}

		private string? MarkedBehind(string id)
		{
			if (_ChoosingOnly.TryGetValue(id, out var known))
			{
				return known;
			}

			if (!_Computed.TryGetValue(id, out var source))
			{
				return null;
			}

			// Also for one that leads back to itself, which is an error of its own.
			_ChoosingOnly.Add(id, null);
			var used = string.Empty;
			return _ChoosingOnly[id] = IsMarked(source) ? id : MarkedIn(CustomValueJson.ToElement(source.Settings), ref used);
		}

		/// <summary>
		/// The steps that run when this control enters or leaves a mode: those of the mode and of what it is based on, and those of
		/// another mode that it can end.
		/// </summary>
		private IEnumerable<string> StepsBySwitching(int control, int target)
		{
			var entered = WithBases(target);
			foreach (var mode in entered.Where(HasSteps))
			{
				yield return mode == target
					? $"can't switch to '{NameOf(_Layers[mode])}', which has steps that run when it starts or ends"
					: $"can't switch to '{NameOf(_Layers[target])}', which is based on '{NameOf(_Layers[mode])}' with its steps";
			}

			for (var mode = 0; mode < _Layers.Length; mode++)
			{
				if (mode != target && CanEnd(control, mode))
				{
					foreach (var left in WithBases(mode).Except(entered).Where(HasSteps))
					{
						yield return $"can't switch to '{NameOf(_Layers[target])}', because that can end '{NameOf(_Layers[left])}', which has steps that run when it starts or ends";
					}
				}
			}

			bool HasSteps(int mode) => !_Layers[mode].OnActivated.OrEmpty().IsEmpty || !_Layers[mode].OnDeactivated.OrEmpty().IsEmpty;
		}

		/// <summary>The mode and what it is based on, without the main one: that is always on, and its steps only run at the start.</summary>
		private List<int> WithBases(int mode)
		{
			var modes = new List<int>();
			while (mode >= 0 && !ProfileIds.IsMain(_Layers[mode].Id) && !modes.Contains(mode))
			{
				modes.Add(mode);
				mode = ModeOf(_Layers[mode].Base);
			}

			return modes;
		}

		/// <summary>
		/// Whether a mode can be on just when the control switches to another one. A mode that stays by itself always can. A held
		/// one covers all that are held by the controls before it, and those that stay.
		/// </summary>
		private bool CanEnd(int control, int mode)
		{
			var id = _Layers[mode].Id;
			var controls = _Document.LayerControls.OrEmpty();
			if (controls[control] is HoldLayerDto)
			{
				for (var index = 0; index < control; index++)
				{
					if (controls[index] is HoldLayerDto hold && ProfileIds.Comparer.Equals(hold.Layer, id))
					{
						return true;
					}
				}
			}

			return controls.Any(other => other is CycleLayersDto cycle && cycle.Layers.OrEmpty().Contains(id, ProfileIds.Comparer))
			       || _Routes.OfType<MacroRouteDto>().Any(macro => Stays(macro.OnPress) || Stays(macro.OnRelease))
			       || _Layers.Any(layer => Stays(layer.OnActivated) || Stays(layer.OnDeactivated));

			bool Stays(ImmutableArray<MacroActionDto>? steps) => steps.OrEmpty().Any(step => step switch
			{
				ActivateLayerDto activate => ProfileIds.Comparer.Equals(activate.Layer, id),
				CycleLayersActionDto cycle => cycle.Layers.OrEmpty().Contains(id, ProfileIds.Comparer),
				_ => false,
			});
		}
	}
}
