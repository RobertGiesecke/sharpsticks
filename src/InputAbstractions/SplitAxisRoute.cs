namespace SharpSticks.InputAbstractions;

/// <summary>
/// Combined route behind <see cref="BindingExtensions.SplitIntoHalves"/>: expands into one <see cref="AxisRoute"/> for each
/// half with an output. The two read the same source and have nothing else in common, so a layer can replace one of them.
/// </summary>
public sealed record SplitAxisRoute : ICombinedRoute, IConfigurableRoute
{
	public required IAxisSource Binding { get; init; }
	public required SplitAxisOptions Options { get; init; }

	public IEnumerable<IRoute> GetRoutes()
	{
		if (Options is { Lower.OutputBinding.OutputDeviceId: < 1 } or { Upper.OutputBinding.OutputDeviceId: < 1 })
		{
			throw new InvalidOperationException("Output device ids are 1-based.");
		}

		if (Options is { Lower.OutputBinding: var lower, Upper.OutputBinding: var upper } && lower == upper)
		{
			throw new InvalidOperationException($"{nameof(SplitAxisOptions.Lower)} and {nameof(SplitAxisOptions.Upper)} need different output axes.");
		}

		if (!double.IsFinite(Options.Gap) || Options.Gap < 0.0)
		{
			throw new InvalidOperationException($"{nameof(SplitAxisOptions.Gap)} can't be below 0.");
		}

		if (!Enum.IsDefined(Options.Travel))
		{
			throw new InvalidOperationException($"{nameof(SplitAxisOptions.Travel)} is none of its values.");
		}

		return [..RouteOf(Options.Lower, isUpper: false), ..RouteOf(Options.Upper, isUpper: true)];
	}

	private IEnumerable<AxisRoute> RouteOf(SplitHalfOptions? half, bool isUpper)
	{
		if (half is null)
		{
			return [];
		}

		return SplitMath.LineOf(isUpper, AxisArithmetic.Lowest(Binding), Options.SplitAt, Options.Gap) is null
			? throw new InvalidOperationException(
				$"Nothing is left of the travel for {(isUpper ? nameof(SplitAxisOptions.Upper) : nameof(SplitAxisOptions.Lower))}: {nameof(SplitAxisOptions.SplitAt)} with its {nameof(SplitAxisOptions.Gap)} reaches the end of the input.")
			: [Binding.RouteTo(half.OutputBinding, modifier: new SplitAxisModifier(Binding, Options, half, isUpper))];
	}
}

/// <summary>The arithmetic of a split axis, in one place for the runtime and for whoever draws it.</summary>
public static class SplitMath
{
	/// <summary>Where an input is split if nothing is said: in the middle of the range in which it is read.</summary>
	/// <param name="lowest">The lowest value of the input, -1 or 0. The highest one is always 1.</param>
	public static double Middle(double lowest) => (lowest + 1.0) / 2.0;

	/// <summary>
	/// How far the input is pushed into a half, as <c>input * Scale + Offset</c>: 0 where the gap ends, and 1 at the end of the
	/// input. Beyond both it goes on, so it has to be limited.
	/// </summary>
	/// <param name="isUpper">Which half.</param>
	/// <param name="lowest">See <see cref="Middle"/>.</param>
	/// <param name="splitAt"><see cref="SplitAxisOptions.SplitAt"/></param>
	/// <param name="gap"><see cref="SplitAxisOptions.Gap"/></param>
	/// <returns>Null if the half has no travel.</returns>
	public static (double Scale, double Offset)? LineOf(bool isUpper, double lowest, double? splitAt, double gap)
	{
		var split = splitAt ?? Middle(lowest);
		var start = isUpper ? split + gap : split - gap;
		var travel = (isUpper ? 1.0 : lowest) - start;
		return double.IsFinite(travel) && (isUpper ? travel > 0.0 : travel < 0.0) ? (1.0 / travel, -start / travel) : null;
	}

	/// <summary>Other numbers for a split that runs, as <c>ITunableRuntime.TryTune</c> takes them with its <see cref="SplitAxisOptions.Id"/>.</summary>
	public static IAxisModifier Tuned(double? splitAt, double gap) => new SplitAxisModifier(splitAt, gap);

	/// <summary>What the output gets, as <c>pushed * Scale + Offset</c>, with what the modifier of the half made of how far the input is pushed.</summary>
	public static (double Scale, double Offset) OutputOf(SplitTravel travel, bool invert)
	{
		var (scale, offset) = travel == SplitTravel.Whole ? (2.0, -1.0) : (1.0, 0.0);
		return invert ? (-scale, 0.0 - offset) : (scale, offset);
	}
}
