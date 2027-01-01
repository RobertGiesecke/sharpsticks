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
				isCoveredByAll |= rule is { When: null, Along: DeviceAxisSourceDto or MouseAxisSourceDto };
				if (isCovered)
				{
					Warning(UnreachableRule, rulePath, "A rule above this one always holds when this one does, so this one never counts.");
				}

				// Without the description nobody knows what a value is, and that is reported already.
				if (schema?.Shown is { } shown)
				{
					CheckSetting(schema, shown, CustomValueJson.ToElement(rule.Value), default, $"{rulePath}.value");
				}
			}
		}

		private void CheckAlong(CustomSchema? schema, OutputRuleDto rule, AxisSourceDto along, string path)
		{
			CheckSource(along, $"{path}.along");
			CheckReading(along, false, $"{path}.along", "rule");
			if (along is MouseAxisSourceDto { Mode: MouseAxisMode.Delta })
			{
				Error("source.no-position", $"{path}.along", "This needs a position, and here the mouse reports only movement.");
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

			foreach (var part in AxisValues.Stiff(shown, rule.Value, high))
			{
				Error("output.rule.follow", $"{path}.highEnd", $"'{part.Label ?? part.Name}' can't follow an axis, so it has to be the same at both ends.");
			}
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
					try
					{
						var shown = trial.Value(read, rules[rule].Value);
						var high = rules[rule].HighEnd is { } end ? trial.Value(read, end) : null;
						states[rule] = target?.OutsideOf(shown) ?? (high is null ? null : target?.OutsideOf(high));
					}
					catch (Exception exception) when (exception is not ProfileException)
					{
						Error("value.refused", $"valueOutputs[{index}].rules[{rule}].value", $"'{output.Type}' refuses this: {exception.Message}");
					}
				}
			}
		}
	}
}

