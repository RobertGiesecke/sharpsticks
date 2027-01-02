namespace SharpSticks.Profiles;

// What is in AxisMore.cs without the curves. An axis that stays where it is has its place in BuiltInSources.MovedAxis.cs.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		private IAxisModifier ToRoundDeadzone(RoundDeadzoneDto dto, string? tuneId)
		{
			var deadzone = new RoundDeadzone { OtherAxis = ModifierAxis(dto.Other), Id = tuneId };
			if (!IsLenient)
			{
				return deadzone with { Inner = dto.Inner ?? deadzone.Inner, Outer = dto.Outer ?? deadzone.Outer };
			}

			if (AxisArithmetic.Lowest(deadzone.OtherAxis) >= 0.0)
			{
				throw new InvalidOperationException("The other axis has no center.");
			}

			var outer = Math.Clamp(Number(dto.Outer, deadzone.Outer), 2.0 * Smallest, 1.0);
			return deadzone with { Inner = Math.Clamp(Number(dto.Inner, deadzone.Inner), 0.0, outer - Smallest), Outer = outer, Id = null };
		}

		// A graph has nobody who presses its buttons, so it shows the axis without any trim.
		private IAxisModifier ToTrim(TrimDto dto, string? tuneId)
		{
			if (IsLenient)
			{
				return ToLenientCurve(new());
			}

			var trim = new Trim { Hold = Button(dto.Hold), More = Button(dto.More), Less = Button(dto.Less), BackToZero = Button(dto.Reset), Id = tuneId };
			return trim with { Step = dto.PerPress ?? trim.Step, PerSecond = dto.PerSecond ?? trim.PerSecond, Over = Duration(dto.ChangeMs) ?? trim.Over };

			IButtonSource? Button(ButtonSourceDto? source) => source is null ? null : Source(source);
		}

		/// <summary>Only called with at least one output.</summary>
		private AxisStepsRoute ToSteps(StepsRouteDto steps)
		{
			var usual = new AxisStepsOptions();
			return Source(steps.Source, hasRouteSettings: false).RouteSteps(new()
			{
				More = steps.More is { } more ? Target(more) : null,
				Less = steps.Less is { } less ? Target(less) : null,
				Every = steps.Every ?? usual.Every,
				Margin = steps.Margin,
				PulseDuration = Duration(steps.PulseMs),
				Settings = Chosen<ZoneSettings>(steps.Settings),
			});
		}

		/// <summary>What the runtime makes of a route, where it reports the parts of one together.</summary>
		private static IEnumerable<IConfigurableRoute> Reported(IConfigurableRoute route) =>
			route is AxisStepsRoute steps ? steps.GetRoutes().OfType<IConfigurableRoute>() : [route];

		private static AxisZoneRoute WithEntry(AxisZoneRoute route, ComesFrom from) => route with { Entry = ((ComesFrom?)from).ToEntry()!.Value };

		/// <summary>The measured ends of an axis of a device. Every binding of a device's axis comes along here if it has some.</summary>
		private static AxisBinding WithEnds(AxisBinding binding, AxisEndsDto ends) => binding.WithEnds(ends.Min, ends.Rest, ends.Max);

		/// <summary>Where output axes are until a route moves them.</summary>
		private IEnumerable<StartAxisOutput> AtStart() =>
			from output in _Document.Outputs?.Values ?? []
			from start in output.AtStart ?? ImmutableSortedDictionary<string, double>.Empty
			let axis = ControlNames.TryParseAxis(start.Key, out var known) ? known : (Axis?)null
			where axis is not null
			select new OutputAxisBinding(output.DeviceId, axis.Value).StartAt(start.Value);
	}
}
