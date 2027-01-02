namespace SharpSticks.OutputAbstractions;

/// <summary>Which input devices a setup reads, before any of them is opened.</summary>
public static class SetupInputs
{
	/// <param name="routes">Also those in layers, and what changes layers.</param>
	/// <param name="outputs">Outputs with values of their own.</param>
	/// <returns>The ids of the devices, each once and in order.</returns>
	public static ImmutableArray<int> DeviceIdsOf(ImmutableArray<IConfigurableRoute> routes, ImmutableArray<OutputRules> outputs)
	{
		var ids = new SortedSet<int>();
		foreach (var route in routes.IsDefault ? [] : routes)
		{
			foreach (var part in (route is LayeredRoute layered ? layered.Route : route).Expand())
			{
				AddOf(part, ids);
			}
		}

		foreach (var output in outputs.IsDefault ? [] : outputs)
		{
			for (var rule = 0; rule < output.Count; rule++)
			{
				(output[rule].When.Value as IButtonSource)?.FillDevices(ids);
				output[rule].Along?.FillDevices(ids);
			}
		}

		return [..ids];
	}

	/// <summary>What a companion is told about devices.</summary>
	/// <param name="ids">The devices that the setup reads.</param>
	/// <param name="connected">What is there now.</param>
	/// <param name="find">What is known of a device by its id. Null: nothing, and then it is left out if it isn't connected.</param>
	/// <param name="nameOf">What the user calls it.</param>
	public static ImmutableArray<DeviceFacts> FactsOf(IEnumerable<int> ids, ImmutableArray<AvailableInputDevice> connected,
		Func<int, InputDeviceIdentity?> find, Func<int, string?>? nameOf = null)
	{
		var facts = ImmutableArray.CreateBuilder<DeviceFacts>();
		foreach (var id in ids)
		{
			var name = nameOf?.Invoke(id);
			if (connected.FirstOrDefault(device => device.DeviceId == id) is { ProductName: not null } device)
			{
				facts.Add(DeviceFactsOf.Connected(device, name));
			}
			else if (find(id) is { } identity)
			{
				facts.Add(DeviceFactsOf.Missing(identity, name));
			}
		}

		return facts.ToImmutable();
	}

	private static void AddOf(IRoute route, ICollection<int> ids)
	{
		switch (route)
		{
			case AxisRoute axis:
				axis.Source.FillDevices(ids);
				axis.Modifier?.FillDevices(ids);
				break;
			case ButtonToTargetRoute button:
				button.Source.FillDevices(ids);
				break;
			case ButtonMacroRoute macro:
				macro.Binding.FillDevices(ids);
				break;
			case AxisZoneRoute zone:
				zone.Source.FillDevices(ids);
				break;
			case AxisToMouseRoute mouse:
				mouse.Source.FillDevices(ids);
				mouse.Modifier?.FillDevices(ids);
				break;
			case AxisToScrollRoute scroll:
				scroll.Source.FillDevices(ids);
				scroll.Modifier?.FillDevices(ids);
				break;
			case LayerCycleRoute cycle:
				cycle.Source.FillDevices(ids);
				break;
			case LayerHoldRoute hold:
				hold.Source.FillDevices(ids);
				break;
		}
	}
}
