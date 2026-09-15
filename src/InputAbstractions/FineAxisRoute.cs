namespace SharpSticks.InputAbstractions;

/// <summary>
/// Combined route behind <see cref="BindingExtensions.RouteWithFineAxis"/>:
/// expands into one <see cref="AxisRoute"/> per output axis, both fed from the
/// same source and sharing one evaluation of <see cref="FineAxisOptions.Modifier"/>.
/// </summary>
public sealed record FineAxisRoute : ICombinedRoute, IConfigurableRoute
{
	public required AxisBinding Binding { get; init; }
	public required FineAxisOptions Options { get; init; }

	public IEnumerable<IRoute> GetRoutes()
	{
		if (Options is { CoarseAxis.OutputDeviceId: < 1 } or { FineAxis.OutputDeviceId: < 1 })
		{
			throw new InvalidOperationException("Output device ids are 1-based.");
		}

		if (Options.CoarseAxis == Options.FineAxis)
		{
			throw new InvalidOperationException(
				$"{nameof(FineAxisOptions.CoarseAxis)} and {nameof(FineAxisOptions.FineAxis)} must be different output axes.");
		}

		if (!(Options.FineAxisScale > 0.0 && Options.FineAxisScale <= 1.0))
		{
			throw new InvalidOperationException($"{nameof(FineAxisOptions.FineAxisScale)} must be within (0, 1].");
		}

		if (!(Options.Hysteresis >= 0.0 && Options.Hysteresis < 1.0))
		{
			throw new InvalidOperationException($"{nameof(FineAxisOptions.Hysteresis)} must be within [0, 1).");
		}

		if (!(Options.SwitchThreshold > 0.0 && Options.SwitchThreshold <= 1.0))
		{
			throw new InvalidOperationException($"{nameof(FineAxisOptions.SwitchThreshold)} must be within (0, 1].");
		}

		if (!(Options.FineDeadzone >= 0.0 && Options.FineDeadzone < 1.0))
		{
			throw new InvalidOperationException($"{nameof(FineAxisOptions.FineDeadzone)} must be within [0, 1).");
		}

		var (coarseModifier, fineModifier) = FineAxisModifier.Create(Options);
		var routeOptions = new RouteAxisOptions
		{
			Scale = Options.Scale,
			Offset = Options.Offset,
			Invert = Options.Invert,
		};

		return
		[
			Binding.RouteTo(Options.CoarseAxis, routeOptions with { Modifier = coarseModifier }),
			Binding.RouteTo(Options.FineAxis, routeOptions with { Modifier = fineModifier }),
		];
	}
}
