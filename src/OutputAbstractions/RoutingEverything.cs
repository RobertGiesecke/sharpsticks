namespace SharpSticks.OutputAbstractions;

/// <summary>Which output each control of a device gets when the whole device is routed at once.</summary>
public static class RoutingEverything
{
	/// <summary>How many buttons an output device can have at most.</summary>
	public const int MaxButtons = 128;

	/// <summary>
	/// Each control gets the output with its own number, if that is free. The others get the lowest free ones afterwards, so that none of
	/// them takes what another one would have had by its number.
	/// </summary>
	/// <param name="controls">The numbers of the controls. The value of an <see cref="Axis"/> is one too.</param>
	/// <param name="free">The numbers of the free outputs.</param>
	/// <returns>In the order of the controls. Null where no output is left.</returns>
	public static ImmutableArray<int?> Pair(ImmutableArray<int> controls, IEnumerable<int> free)
	{
		var left = new SortedSet<int>(free);
		int?[] outputs = [..controls.Select(control => left.Remove(control) ? control : (int?)null)];
		for (var index = 0; index < outputs.Length && left.Count > 0; index++)
		{
			if (outputs[index] is null)
			{
				outputs[index] = left.Min;
				left.Remove(left.Min);
			}
		}

		return [..outputs];
	}

	/// <summary>
	/// Routes everything that a device has to an output device: each axis, button and hat to the one with the same number, or to the next
	/// free one if that is taken. What another route of the setup in the same layer reads or moves already is left out. An axis for which the
	/// output device has none left gets no route.
	/// </summary>
	/// <param name="device">A connected device, or a generated device class.</param>
	/// <param name="output">With the axes that it was declared with. Without a declaration it can have all of them. It gets as many buttons and hats as are needed.</param>
	public static DeviceRoutedToOutput RouteAllTo(this IInputDeviceControls device, IOutputDevice output) => new() { Device = device, Output = output };

	/// <summary>Tells each route of a whole device which other ones there are.</summary>
	/// <returns>The same routes in the same places.</returns>
	public static ImmutableArray<IConfigurableRoute> Settle(ImmutableArray<IConfigurableRoute> routes)
	{
		if (routes.IsDefaultOrEmpty || !routes.Any(static route => Inner(route) is DeviceRoutedToOutput))
		{
			return routes;
		}

		var settled = routes.ToBuilder();
		for (var index = 0; index < settled.Count; index++)
		{
			if (Inner(settled[index]) is not DeviceRoutedToOutput whole)
			{
				continue;
			}

			var layer = (settled[index] as LayeredRoute)?.Layer;
			// One that comes later and isn't settled itself would want the same.
			whole = whole with
			{
				Beside =
				[
					..whole.Beside,
					..settled.Where((other, place) => place != index && IsSameLayer((other as LayeredRoute)?.Layer, layer)
						&& !(place > index && Inner(other) is DeviceRoutedToOutput)).Select(Inner),
				],
			};
			settled[index] = settled[index] is LayeredRoute layered ? layered with { Route = whole } : whole;
		}

		return settled.ToImmutable();

		static IConfigurableRoute Inner(IConfigurableRoute route) => route is LayeredRoute layered ? layered.Route : route;

		static bool IsSameLayer(LayerReference? one, LayerReference? other) =>
			one is { } here && other is { } there ? LayerReference.LayerNameComparer.Equals(here, there) : one is null && other is null;
	}
}

/// <summary>Everything that a device has, on one output device. Made with <see cref="RoutingEverything.RouteAllTo"/>.</summary>
public sealed record DeviceRoutedToOutput : ICombinedRoute, IConfigurableRoute
{
	private static readonly ImmutableArray<HatDirection> _Directions = [HatDirection.Up, HatDirection.Right, HatDirection.Down, HatDirection.Left];

	public required IInputDeviceControls Device { get; init; }
	public required IOutputDevice Output { get; init; }

	/// <summary>Routes that are there too. What they read gets no second route, and what they move isn't used. Building a setup adds its own ones.</summary>
	public ImmutableArray<IConfigurableRoute> Beside { get; init; } = [];

	IEnumerable<IRoute> ICombinedRoute.GetRoutes()
	{
		var taken = new Taken();
		foreach (var route in Beside)
		{
			foreach (var part in route.Expand())
			{
				taken.Add(part);
			}
		}

		var (id, output) = (Device.DeviceId, Output.DeviceId);
		var axes = DeclaredOutputDevices.TryGet(output, out var declared) ? declared.Axes : [..Enum.GetValues<Axis>()];
		ImmutableArray<int> controls = [..Device.AxesOfDevice.Where(axis => !taken.Axes.Contains((id, axis))).Select(static axis => (int)axis)];
		var outputs = RoutingEverything.Pair(controls, axes.Where(axis => !taken.OutputAxes.Contains((output, axis))).Select(static axis => (int)axis));
		for (var index = 0; index < controls.Length; index++)
		{
			if (outputs[index] is { } axis)
			{
				yield return Device.BindAxis((Axis)controls[index]).RouteTo(Output.BindAxis((Axis)axis));
			}
		}

		controls = [..Enumerable.Range(1, Device.ButtonCount).Where(button => !taken.Buttons.Contains((id, button)))];
		outputs = RoutingEverything.Pair(controls, Enumerable.Range(1, RoutingEverything.MaxButtons).Where(button => !taken.OutputButtons.Contains((output, button))));
		for (var index = 0; index < controls.Length; index++)
		{
			if (outputs[index] is { } button)
			{
				yield return Device.BindButton(controls[index]).RouteTo(Output.BindButton(button));
			}
		}

		controls = [..Enumerable.Range(1, Device.HatCount).Where(hat => !taken.Hats.Contains((id, hat)))];
		outputs = RoutingEverything.Pair(controls, Enumerable.Range(1, HatStates.MaxHats).Where(hat => !taken.OutputHats.Contains((output, hat))));
		for (var index = 0; index < controls.Length; index++)
		{
			if (outputs[index] is { } hat)
			{
				// The diagonals come from two of them at once.
				foreach (var direction in _Directions)
				{
					yield return Device.BindHat(controls[index], direction).RouteTo(Output.BindHat(hat, direction));
				}
			}
		}
	}

	/// <summary>What other routes read and move.</summary>
	private sealed class Taken
	{
		public HashSet<(int Device, Axis Axis)> Axes { get; } = [];
		public HashSet<(int Device, int Button)> Buttons { get; } = [];
		public HashSet<(int Device, int Hat)> Hats { get; } = [];
		public HashSet<(uint Device, Axis Axis)> OutputAxes { get; } = [];
		public HashSet<(uint Device, int Button)> OutputButtons { get; } = [];
		public HashSet<(uint Device, int Hat)> OutputHats { get; } = [];

		public void Add(IRoute route)
		{
			switch (route)
			{
				case ButtonToTargetRoute button:
					Read(button.Source);
					Move(button.Target);
					break;
				case AxisRoute axis:
					Read(axis.Source);
					OutputAxes.Add((axis.OutputBinding.OutputDeviceId, axis.OutputBinding.Axis));
					break;
				case AxisZoneRoute zone:
					Read(zone.Source);
					Move(zone.Target);
					break;
				case AxisToMouseRoute mouse:
					Read(mouse.Source);
					break;
				case AxisToScrollRoute scroll:
					Read(scroll.Source);
					break;
				case LayerCycleRoute cycle:
					Read(cycle.Source);
					break;
				case LayerHoldRoute hold:
					Read(hold.Source);
					break;
				case ButtonMacroRoute macro:
					Read(macro.Binding);
					var (buttons, targets) = (new List<OutputButtonBinding>(), new List<ButtonTarget>());
					foreach (var action in (macro.OnPress.IsDefault ? [] : macro.OnPress).Concat(macro.OnRelease.IsDefault ? [] : macro.OnRelease))
					{
						action.FillOutputs(buttons);
						action.FillTargets(targets);
					}

					foreach (var target in targets.Concat(buttons))
					{
						Move(target);
					}

					break;
			}
		}

		private void Read(object? source)
		{
			switch (source)
			{
				case AxisBinding axis:
					Axes.Add((axis.DeviceId, axis.Axis));
					break;
				case ButtonBinding button:
					Buttons.Add((button.DeviceId, button.ButtonNumber));
					break;
				case HatBinding hat:
					Hats.Add((hat.DeviceId, hat.HatNumber));
					break;
				case InvertedButton inverted:
					Read(inverted.Button);
					break;
				case ToggleState toggle:
					Read(toggle.Button);
					break;
				case PressState press:
					Read(press.Button);
					Read(press.While);
					break;
				case AxisZoneState zone:
					Read(zone.Axis);
					break;
				case CombinedState combined:
					foreach (var part in combined.Parts.IsDefault ? [] : combined.Parts)
					{
						Read(part);
					}

					break;
			}
		}

		private void Move(ButtonTarget target)
		{
			switch (target)
			{
				case OutputButtonBinding button:
					OutputButtons.Add((button.OutputDeviceId, button.ButtonNumber));
					break;
				case OutputHatBinding hat:
					OutputHats.Add((hat.OutputDeviceId, hat.HatNumber));
					break;
			}
		}
	}
}
