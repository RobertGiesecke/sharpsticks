namespace SharpSticks.Profiles;

// What is in AxisMore.cs, and axes that stay where they are.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		private void CheckPoints(PointCurveDto curve, string path)
		{
			var points = curve.Points.OrEmpty();
			if (points.Length < 2)
			{
				Error("curve.points", $"{path}.points", "A curve needs at least two points.");
			}

			var lowest = curve.SameOnBothSides == true ? 0.0 : -1.0;
			for (var index = 0; index < points.Length; index++)
			{
				CheckRange(points[index].In, lowest, 1, $"{path}.points[{index}].in");
				CheckRange(points[index].Out, -1, 1, $"{path}.points[{index}].out");
				if (index > 0 && !(points[index].In > points[index - 1].In))
				{
					Error("curve.points", $"{path}.points[{index}].in", $"The points go from the lowest input to the highest, and {Text(points[index].In)} isn't above {Text(points[index - 1].In)}.");
				}
			}
		}

		private void CheckRoundDeadzone(RoundDeadzoneDto deadzone, string path)
		{
			CheckPosition(deadzone.Other, $"{path}.other");
			CheckReading(deadzone.Other, false, $"{path}.other", "deadzone");
			CheckRange(deadzone.Inner, 0, 1, $"{path}.inner", includeMax: false);
			CheckRange(deadzone.Outer, 0, 1, $"{path}.outer", includeMin: false);
			var inner = deadzone.Inner ?? RoundDeadzoneDto.UsualInner;
			if (inner >= (deadzone.Outer ?? 1.0) && inner < 1.0)
			{
				Error("deadzone.order", $"{path}.outer", $"The travel ends before it starts. The outer radius has to be above the inner one, which is {Text(inner)}.");
			}

			if (RangeOf(deadzone.Other) is (0.0, _))
			{
				Error("deadzone.center", $"{path}.other", "This axis has no center, so there can be no circle around it. Choose the other axis of the same stick.");
			}
		}

		private void CheckTrim(TrimDto trim, string path)
		{
			if (trim is { Hold: null, More: null, Less: null })
			{
				Warning("trim.no-button", path, "This trim has no button that changes it, so it does nothing.");
			}

			foreach (var (button, name) in ((ButtonSourceDto?, string)[])[(trim.Hold, "hold"), (trim.More, "more"), (trim.Less, "less"), (trim.Reset, "reset")])
			{
				if (button is not null)
				{
					CheckSource(button, $"{path}.{name}");
				}
			}

			CheckRange(trim.PerPress, 0, 1, $"{path}.perPress");
			CheckRange(trim.PerSecond, 0, double.MaxValue, $"{path}.perSecond");
			CheckDuration(trim.ChangeMs, $"{path}.changeMs");
		}

		private void CheckStepsOfAxis(StepsRouteDto steps, string path)
		{
			CheckPosition(steps.Source, $"{path}.source");
			if (steps.More is { } more)
			{
				CheckTarget(more, $"{path}.{StepsRouteDto.MorePath}");
			}

			if (steps.Less is { } less)
			{
				CheckTarget(less, $"{path}.{StepsRouteDto.LessPath}");
			}

			CheckRange(steps.Every, 0.001, 1, $"{path}.every");
			CheckRange(steps.Margin, 0, double.MaxValue, $"{path}.margin");
			CheckDuration(steps.PulseMs, $"{path}.pulseMs", allowZero: false);
			CheckNamed(steps.Settings, SharedSettingTypes.Zones, $"{path}.settings");
		}

		private void CheckAtStart(OutputDto output, string path)
		{
			foreach (var (name, position) in output.AtStart ?? ImmutableSortedDictionary<string, double>.Empty)
			{
				if (!ControlNames.TryParseAxis(name, out var axis))
				{
					Error("axis.unknown", $"{path}.atStart.{name}", $"There is no axis '{name}'.");
				}
				else if (output.Axes is { } axes && !axes.Contains(axis))
				{
					Error("output.axis", $"{path}.atStart.{name}", $"'{output.ShownName}' has no axis {axis.ToStringFast()}.");
				}

				CheckRange(position, -1, 1, $"{path}.atStart.{name}");
			}
		}

		private void CheckEnds(AxisEndsDto ends, string path)
		{
			CheckRange(ends.Min, -1, 1, $"{path}.min");
			CheckRange(ends.Max, -1, 1, $"{path}.max");
			if (!(ends.Max - ends.Min >= AxisEnds.SmallestTravel))
			{
				Error("axis.ends", path, "The highest position has to be well above the lowest one. Measure the axis again.");
			}
			else
			{
				CheckRange(ends.Rest, ends.Min, ends.Max, $"{path}.rest");
			}
		}

		/// <summary>Only what its description doesn't cover.</summary>
		private void CheckMovedAxis(ComputedSourceDto source, string path)
		{
			var hasAxis = Has(BuiltInSources.Settings.Axis);
			var hasButtons = Has(BuiltInSources.Settings.More) || Has(BuiltInSources.Settings.Less);
			if (hasAxis == hasButtons)
			{
				Error("computed.moved", path, hasAxis ? "Either an axis moves this or two buttons, not both." : "This needs an axis or a button that moves it.");
			}

			var (min, max) = (Number(BuiltInSources.Settings.Min) ?? -1.0, Number(BuiltInSources.Settings.Max) ?? 1.0);
			if (!(min < max))
			{
				Error("computed.moved", $"{path}.{BuiltInSources.Settings.Min}", "The lower end has to be below the upper one.");
			}
			else if (Number(BuiltInSources.Settings.Start) is { } start && (start < min || start > max))
			{
				Error("computed.moved", $"{path}.{BuiltInSources.Settings.Start}", $"The start has to be between the two ends, {Text(min)} and {Text(max)}.");
			}

			bool Has(string name) => source.Settings[name] is not null;
			double? Number(string name) => source.Settings[name] is { } value && CustomValueJson.ToElement(value) is { ValueKind: System.Text.Json.JsonValueKind.Number } number ? number.GetDouble() : null;
		}
	}
}
