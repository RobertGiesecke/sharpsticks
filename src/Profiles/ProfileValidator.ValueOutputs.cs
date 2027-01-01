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
			for (var index = 0; index < rules.Length; index++)
			{
				var rule = rules[index];
				var rulePath = $"{path}.rules[{index}]";
				bool isCovered;
				switch (rule.When)
				{
					case InputConditionDto input:
						CheckSource(input.Source, $"{rulePath}.when.source");
						isCovered = !inputs.Add(JsonSerializer.Serialize(input.Source, ProfileJsonContext.Default.ButtonSourceDto)) || modes.Contains(ModeOf(LayerDto.MainId));
						break;
					case LayerConditionDto mode:
						CheckLayer(mode.Layer, $"{rulePath}.when.layer");
						isCovered = IsInOneOf(modes, ModeOf(mode.Layer));
						modes.Add(ModeOf(mode.Layer));
						break;
					default:
						isCovered = false;
						break;
				}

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
						states[rule] = target?.OutsideOf(trial.Value(read, rules[rule].Value));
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

