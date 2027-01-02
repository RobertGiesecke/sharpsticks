namespace SharpSticks.Profiles;

// Expressions, see ExpressionSourceDto. That one doesn't contain itself is checked with everything else that reads, see CheckCascades.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		/// <summary>A source in a place that can have an expression.</summary>
		private void CheckCondition(ButtonSourceDto source, string path)
		{
			switch (source)
			{
				case GroupSourceDto group:
					var parts = group.Parts.OrEmpty();
					if (parts.IsEmpty)
					{
						Error("expression.empty", path, "This group has no parts.");
					}

					if (!Enum.IsDefined(group.Of))
					{
						Error("expression.group", $"{path}.of", "A group is true while all, any, none or not all of its parts are.");
					}

					for (var index = 0; index < parts.Length; index++)
					{
						CheckCondition(parts[index], $"{path}.parts[{index}]");
					}

					break;
				case NotSourceDto not:
					CheckCondition(not.Source, $"{path}.source");
					break;
				case LayerSourceDto mode:
					CheckLayer(mode.Layer, $"{path}.layer");
					break;
				case CompareSourceDto compare:
					CheckCompare(compare, path);
					break;
				case RangeSourceDto range:
					CheckRange(range, path);
					break;
				default:
					CheckSource(source, path);
					break;
			}
		}

		private void CheckCompare(CompareSourceDto compare, string path)
		{
			CheckCompared(compare.Value, $"{path}.value");
			if (compare.Other is { } other)
			{
				CheckCompared(other, $"{path}.other");
			}

			if (compare.Sign is CompareSign.Equal or CompareSign.NotEqual)
			{
				if (!IsValue(compare.Value))
				{
					Error("expression.sign", $"{path}.sign", "An axis is hardly ever exactly at a place. Use < or > instead.");
				}
				// Without the code of the extension, nobody knows.
				else if (NumberOf(compare.Value) is { IsWhole: false })
				{
					Error("expression.sign", $"{path}.sign", $"'{NameOfComputed(((ComputedAxisSourceDto)compare.Value).Source)}' isn't always a whole number, so it is hardly ever exactly the same as another one. Use < or > instead.");
				}
			}
			else if (!Enum.IsDefined(compare.Sign))
			{
				Error("expression.sign", $"{path}.sign", "This sign is not known here.");
			}

			CheckWith(compare.Value, compare.Number, compare.Other, path);
		}

		private void CheckRange(RangeSourceDto range, string path)
		{
			CheckCompared(range.Value, $"{path}.value");
			foreach (var (limit, name) in ((RangeLimitDto, string)[])[(range.Lower, "lower"), (range.Upper, "upper")])
			{
				if (limit.Other is { } other)
				{
					CheckCompared(other, $"{path}.{name}.other");
				}

				CheckWith(range.Value, limit.Number, limit.Other, $"{path}.{name}");
			}

			if (range is { Lower: { Number: { } lower, Other: null }, Upper: { Number: { } upper, Other: null } } && RangeState.IsEmpty(lower, upper, range.Lower.IsIncluded, range.Upper.IsIncluded, NumberOf(range.Value) is { IsWhole: true }))
			{
				Error(EmptyRange, path, NumberOf(range.Value) is { IsWhole: true } ? "No whole number fits between them." : "No number fits between them.");
			}
		}

		private void CheckWith(AxisSourceDto value, double? with, AxisSourceDto? other, string path)
		{
			if (with is null == other is null)
			{
				Error("expression.compare", path, IsValue(value) ? "This needs either a number or another value to compare with." : "This needs either a number or another axis to compare with.");
			}
			else if (other is not null && IsValue(value) != IsValue(other))
			{
				Error("expression.mixed", path, "An axis and a value can't be compared with each other: one is a place from end to end, and the other a number in its own unit.");
			}
			else if (with is { } number)
			{
				if (!double.IsFinite(number))
				{
					Error("value.finite", $"{path}.number", "This is not a usable number.");
				}
				else if (RangeOf(value) is var (low, high) && (number < low || number > high))
				{
					Error("expression.range", $"{path}.number", $"This axis goes from {Text(low)} to {Text(high)}.");
				}
			}
		}

		/// <summary>Whether it is a number in its own unit, and not the place of an axis.</summary>
		private bool IsValue(AxisSourceDto source) => source is ComputedAxisSourceDto computed && _Computed.TryGetValue(computed.Source, out var entry) && OutputOf(entry) == CustomOutputs.Value;

		private NumberFacts? NumberOf(AxisSourceDto source) => source is ComputedAxisSourceDto computed && _Computed.TryGetValue(computed.Source, out var entry)
			&& customTypes.Find(entry, CustomCategories.Source)?.Schema is { } schema ? OfferedEntries.NumberOf(schema, entry.Settings) : null;

		/// <summary>For a place where only a value will do, or for one that is a value.</summary>
		private void CheckValue(AxisSourceDto source, string path)
		{
			if (source is not ComputedAxisSourceDto value)
			{
				Error("value.kind", path, "This needs a value, such as a number from a game. For an axis, take an axis zone.");
				return;
			}

			CheckComputed(value.Source, CustomOutputs.Value, path);
			if (value.Invert == true || value.Deadzone is not (null or 0))
			{
				Error("value.adjusted", path, $"'{NameOfComputed(value.Source)}' is a number as it was measured, so it can't be inverted and has no deadzone.");
			}
		}

		private void CheckCompared(AxisSourceDto axis, string path)
		{
			if (IsValue(axis))
			{
				CheckValue(axis, path);
				return;
			}

			CheckSource(axis, path);
			CheckReading(axis, false, path, "comparison");
			if (axis is MouseAxisSourceDto { Mode: MouseAxisMode.Delta })
			{
				Error("value.kind", $"{path}.mode", "This needs a stick position, not the movement of the mouse.");
			}
			else if (axis is ComputedAxisSourceDto computed && _Computed.TryGetValue(computed.Source, out var source) && ReportsNumber(customTypes, source))
			{
				Error(ComparesNumber, path, $"'{NameOfComputed(computed.Source)}' can't be compared, because its extension only gives it as an axis. Use a zone on that axis instead.");
			}
		}
	}

	/// <summary>The lower end of a range is above its upper end.</summary>
	internal const string EmptyRange = "expression.empty-range";

	/// <summary>An axis that an extension makes from a number is compared.</summary>
	internal const string ComparesNumber = "expression.number";

	/// <summary>Whether an axis of an extension stands for a number, such as a speed. Its place on the axis would be something else than that number.</summary>
	//TODO: remove it together with IReportsNumber.
	public static bool ReportsNumber(CustomKinds customTypes, ComputedSourceDto source) =>
		customTypes.Find(source, CustomCategories.Source)?.Schema is { } schema && ReportsNumber(schema);

	public static bool ReportsNumber(CustomSchema schema) => schema is { Output: CustomOutputs.Axis, Package: not null } && (schema.OffersForDevice || !OfferedEntries.Of(schema).IsDefaultOrEmpty);
}
