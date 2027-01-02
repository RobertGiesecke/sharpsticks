using System.Text.Json;

namespace SharpSticks.Profiles;

// Outputs with values of their own, and the rules that say what they show.
public static partial class ProfileValidator
{
	internal const string DuplicateValueOutput = "output.value.duplicate";
	internal const string UnreachableRule = "output.rule.unreachable";

	private sealed partial class Walker
	{
		private readonly ImmutableArray<ValueOutputDto> _ValueOutputs = profile.Document.ValueOutputs.OrEmpty();

		private void CheckValueOutputs()
		{
			var seen = new Dictionary<string, int>(StringComparer.Ordinal);
			for (var index = 0; index < _ValueOutputs.Length; index++)
			{
				var output = _ValueOutputs[index];
				var path = $"valueOutputs[{index}]";
				CheckCustom(output, CustomCategories.ValueOutput, path);
				var schema = customTypes.Find(output, CustomCategories.ValueOutput)?.Schema;
				var key = CustomOutputUses.KeyOf(output, schema);
				if (!seen.TryAdd(key, index))
				{
					ReportSameOutput(seen[key], index);
				}

				CheckRules(output, schema, path);
			}
		}

		private void ReportSameOutput(int first, int second) => _Problems.Add(new()
		{
			Severity = ProblemSeverity.Error,
			Code = DuplicateValueOutput,
			Path = $"valueOutputs[{second}]",
			Message = "This output is there twice. Only one list of rules can decide what it shows.",
			Ids = [_ValueOutputs[second].Id, _ValueOutputs[first].Id],
		});

		private void CheckRules(ValueOutputDto output, CustomSchema? schema, string path)
		{
			var rules = output.Rules.OrEmpty();
			var inputs = new HashSet<string>(StringComparer.Ordinal);
			var modes = new HashSet<int>();
			var isCoveredByAll = false;
			for (var index = 0; index < rules.Length; index++)
			{
				var rule = rules[index];
				var rulePath = $"{path}.rules[{index}]";
				bool isCovered;
				switch (rule.When)
				{
					case InputConditionDto input:
						CheckCondition(input.Source, $"{rulePath}.when.source");
						var source = JsonSerializer.Serialize(input.Source, ProfileJsonContext.Default.ButtonSourceDto);
						// One that follows an axis lets those below it count while the axis has no data.
						isCovered = (rule.Along is null ? !inputs.Add(source) : inputs.Contains(source)) || modes.Contains(ModeOf(LayerDto.MainId));
						break;
					case LayerConditionDto mode:
						CheckLayer(mode.Layer, $"{rulePath}.when.layer");
						isCovered = IsInOneOf(modes, ModeOf(mode.Layer));
						if (rule.Along is null)
						{
							modes.Add(ModeOf(mode.Layer));
						}

						break;
					default:
						if (rule is { When: null, Along: null })
						{
							Error("output.rule.when", rulePath, "This rule says neither when it counts nor which axis it follows.");
						}

						isCovered = false;
						break;
				}

				if (rule.Along is { } along)
				{
					CheckAlong(schema, rule, along, rulePath);
				}
				else if (rule.HighEnd is not null)
				{
					Error("output.rule.high-end", $"{rulePath}.highEnd", "Only a rule that follows an axis has a value for the high end.");
				}

				isCovered |= isCoveredByAll || (rule is { When: null, Along: not null } && modes.Contains(ModeOf(LayerDto.MainId)));
				// A computed axis can be without data at any time, and then those below it count.
				isCoveredByAll |= rule is { When: null, Along: DeviceAxisSourceDto or MouseAxisSourceDto } && !HasGap(rule);
				if (isCovered)
				{
					Warning(UnreachableRule, rulePath, "A rule above this one always holds when this one does, so this one never counts.");
				}

				// Without the description nobody knows what a value is, and that is reported already.
				if (rule.Zones is null && schema?.Shown is { } shown)
				{
					if (rule.Value is { } value)
					{
						CheckSetting(schema, shown, CustomValueJson.ToElement(value), default, $"{rulePath}.value");
					}
					else
					{
						Error("value.missing", $"{rulePath}.value", "This needs a value.");
					}
				}
			}
		}

		private void CheckAlong(CustomSchema? schema, OutputRuleDto rule, AxisSourceDto along, string path)
		{
			if (IsValue(along))
			{
				CheckValue(along, $"{path}.along");
				if (rule.Zones is null)
				{
					Error("output.rule.value", $"{path}.along", "A value has no ends, as an axis has. Divide it into zones.");
					return;
				}
			}
			else
			{
				CheckSource(along, $"{path}.along");
				CheckReading(along, false, $"{path}.along", "rule");
			}

			if (along is MouseAxisSourceDto { Mode: MouseAxisMode.Delta })
			{
				Error("source.no-position", $"{path}.along", "This needs a position, and here the mouse reports only movement.");
			}

			if (rule.Zones is { } zones)
			{
				CheckZones(schema, along, zones, path);
				if (rule.Value is not null || rule.HighEnd is not null)
				{
					Error("output.rule.zones", $"{path}.zones", "With zones, only they have values.");
				}

				return;
			}

			if (rule.HighEnd is not { } high)
			{
				Error("value.missing", $"{path}.highEnd", "This needs a value for the high end of the axis.");
				return;
			}

			if (schema?.Shown is not { } shown)
			{
				return;
			}

			CheckSetting(schema, shown, CustomValueJson.ToElement(high), default, $"{path}.highEnd");
			if (!AxisValues.CanFollow(shown))
			{
				Error("output.rule.follow", $"{path}.along", $"Nothing that '{schema.Label ?? schema.Type}' shows can follow an axis.");
				return;
			}

			foreach (var part in rule.Value is { } low ? AxisValues.Stiff(shown, low, high) : [])
			{
				Error("output.rule.follow", $"{path}.highEnd", $"'{part.Label ?? part.Name}' can't follow an axis, so it has to be the same at both ends.");
			}
		}

		private void CheckZones(CustomSchema? schema, AxisSourceDto along, ImmutableArray<OutputZoneDto> zones, string path)
		{
			if (zones.IsEmpty)
			{
				Error("value.missing", $"{path}.zones", "This needs at least one zone.");
			}

			var (isValue, isWhole) = (IsValue(along), NumberOf(along) is { IsWhole: true });
			// Without the code of the extension, nobody knows. The runtime asks it.
			var canBeOne = isWhole || isValue && NumberOf(along) is null;
			var (lowest, highest) = isValue ? (double.MinValue, double.MaxValue) : (RangeOf(along)?.Low ?? -1.0, 1.0);
			var end = lowest;
			for (var index = 0; index < zones.Length; index++)
			{
				var (zone, zonePath) = (zones[index], $"{path}.zones[{index}]");
				if (!(zone.From >= lowest) || !(zone.To <= highest))
				{
					Error("output.rule.zone", $"{zonePath}.{(zone.To <= 1.0 ? "from" : "to")}", $"This axis only goes from {Text(lowest)} to 1.");
				}
				else if (isWhole && !(double.IsInteger(zone.From) && double.IsInteger(zone.To)))
				{
					Error("output.rule.zone", $"{zonePath}.{(double.IsInteger(zone.From) ? "to" : "from")}", "This is always a whole number, so its zones go from one whole number to another.");
				}
				else if (!(canBeOne ? zone.To >= zone.From : zone.To > zone.From))
				{
					Error("output.rule.zone", $"{zonePath}.to", "A zone has to end above where it begins.");
				}
				else if (zone.From < end || isWhole && index > 0 && zone.From <= end)
				{
					Error("output.rule.zone", $"{zonePath}.from", isWhole ? "This number is in the zone below it already." : "This zone begins before the one below it ends.");
				}

				end = Math.Max(end, zone.To);
				if (schema?.Shown is not { } shown)
				{
					continue;
				}

				CheckSetting(schema, shown, CustomValueJson.ToElement(zone.Value), default, $"{zonePath}.value");
				if (zone.FadeTo is not { } to)
				{
					continue;
				}

				CheckSetting(schema, shown, CustomValueJson.ToElement(to), default, $"{zonePath}.fadeTo");
				if (!AxisValues.CanFollow(shown))
				{
					Error("output.rule.follow", $"{zonePath}.fadeTo", $"Nothing that '{schema.Label ?? schema.Type}' shows can go over from one value to another.");
					continue;
				}

				foreach (var part in AxisValues.Stiff(shown, zone.Value, to))
				{
					Error("output.rule.follow", $"{zonePath}.fadeTo", $"'{part.Label ?? part.Name}' can't change within a zone.");
				}
			}
		}

		/// <summary>Somewhere on its axis, the rule doesn't hold.</summary>
		private bool HasGap(OutputRuleDto rule)
		{
			if (rule is not { Along: { } along, Zones: { } zones })
			{
				return false;
			}

			// It can be any number, and nothing says that it stays where it usually is.
			if (IsValue(along))
			{
				return true;
			}

			var end = RangeOf(along)?.Low ?? -1.0;
			foreach (var zone in zones)
			{
				if (zone.From > end)
				{
					return true;
				}

				end = zone.To;
			}

			return end < 1.0;
		}

		/// <summary>Whether a mode or one that it is based on is among these. All are based on the main mode.</summary>
		private bool IsInOneOf(HashSet<int> modes, int mode)
		{
			for (var steps = 0; mode >= 0 && steps <= _Layers.Length; steps++)
			{
				if (modes.Contains(mode))
				{
					return true;
				}

				mode = ProfileIds.IsMain(_Layers[mode].Id) ? -1 : ModeOf(_Layers[mode].Base ?? LayerDto.MainId);
			}

			return false;
		}

		/// <summary>The parts of a value. They are settings like any other, only without a type of their own.</summary>
		private void CheckParts(CustomSchema schema, CustomSettingSchema setting, JsonElement value, string path)
		{
			if (value.ValueKind != JsonValueKind.Object)
			{
				Error("value.type", path, "This needs a value for each of its parts.");
				return;
			}

			foreach (var part in value.EnumerateObject())
			{
				if (!setting.Parts.OrEmpty().Any(known => known.Name == part.Name))
				{
					Error("value.unknown", $"{path}.{part.Name}", $"There is no part '{part.Name}'.");
				}
			}

			foreach (var part in setting.Parts.OrEmpty())
			{
				if (value.TryGetProperty(part.Name, out var chosen))
				{
					CheckSetting(schema, part, chosen, value, $"{path}.{part.Name}");
				}
				else if (part.Required)
				{
					Error("value.missing", $"{path}.{part.Name}", $"This needs a value for '{part.Name}'.");
				}
			}
		}

		/// <summary>Lets the code read the values. Two outputs that are written differently can also be the same one for it.</summary>
		private void CheckValueOutputCode(ProfileCompiler.Trial trial)
		{
			var made = new Dictionary<OutputTarget, int>();
			for (var index = 0; index < _ValueOutputs.Length; index++)
			{
				var output = _ValueOutputs[index];
				if (customTypes.Find(output, CustomCategories.ValueOutput) is not { Create: not null, ReadShown: { } read })
				{
					continue;
				}

				OutputTarget? target = null;
				try
				{
					target = (OutputTarget)trial.Create(output);
					if (!made.TryAdd(target, index))
					{
						ReportSameOutput(made[target], index);
					}
				}
				catch (ProfileException)
				{
					// It has been reported with the other types, or it is a device that isn't assigned.
				}

				var rules = output.Rules.OrEmpty();
				var states = _OutsideShown[output] = new CircleControl?[rules.Length];
				for (var rule = 0; rule < rules.Length; rule++)
				{
					foreach (var (path, value) in rules[rule].Written)
					{
						try
						{
							var shown = trial.Value(read, value);
							states[rule] ??= target?.OutsideOf(shown);
						}
						catch (Exception exception) when (exception is not ProfileException)
						{
							Error("value.refused", $"valueOutputs[{index}].rules[{rule}].{path}", $"'{output.Type}' refuses this: {exception.Message}");
						}
					}
				}
			}
		}
	}
}

