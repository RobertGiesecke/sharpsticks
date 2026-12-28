using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One end of a route: what the user calls it and where it physically is.</summary>
/// <param name="Name">The user's name, or the control's own if it has none.</param>
/// <param name="Group">The device, output or kind it belongs to, such as "Right stick".</param>
/// <param name="Origin">The physical control, such as "Right stick, Z".</param>
/// <param name="Rename">Gives the control another name everywhere. Null if it can't have one.</param>
public sealed record Endpoint(
	string Name,
	string Group,
	string Origin,
	bool IsNamed = false,
	Func<ProfileDocument, string?, ProfileDocument>? Rename = null)
{
	public static Endpoint Plain(string name) => new(name, string.Empty, name);
}

/// <summary>One line of the route list.</summary>
public sealed record RouteLine(RouteDto Route, string Kind, Endpoint Input, Endpoint Output)
{
	public string Source => Input.Group.Length > 0 ? $"{Input.Group} · {Input.Name}" : Input.Name;
	public string Target => Output.Group.Length > 0 && !Output.IsNamed ? $"{Output.Group} · {Output.Name}" : Output.Name;
}

/// <summary>Says what a route does with the user's names for devices and controls, never with ids.</summary>
public sealed class RouteText(ProfileDocument document)
{
	private readonly ImmutableSortedDictionary<string, DeviceDto> _Devices =
		document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;

	private readonly ImmutableSortedDictionary<string, OutputDto> _Outputs =
		document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty;

	// With a shared device file the names are not in this document.
	//TODO: rename controls of a shared device file, once the page can write that file.
	private readonly bool _OwnDevices = document.Devices is not null;

	public RouteLine Line(RouteDto route)
	{
		var (kind, input, output) = route switch
		{
			ButtonRouteDto button => ("Button", Source(button.Source), Target(button.Target)),
			AxisRouteDto axis => ("Axis", Source(axis.Source), Target(axis.Target)),
			ZonesRouteDto zones => ("Zones", Source(zones.Source), Endpoint.Plain(Count(zones.Zones.Length, "zone"))),
			AxisToMouseRouteDto mouse => ("Axis to mouse", Source(mouse.Source),
				new Endpoint($"Mouse {mouse.Direction}", "Mouse", $"Mouse, {mouse.Direction}", IsNamed: true)),
			AxisToScrollRouteDto scroll => ("Axis to scroll", Source(scroll.Source),
				new Endpoint($"Scroll {scroll.Axis}", "Mouse", $"Mouse wheel, {scroll.Axis}", IsNamed: true)),
			MacroRouteDto macro => ("Macro", Source(macro.Source),
				Endpoint.Plain(Count((macro.OnPress?.Length ?? 0) + (macro.OnRelease?.Length ?? 0), "step"))),
			MergedAxisRouteDto merged => ("Merged axes", Both(Source(merged.First.Source), Source(merged.Second.Source), " + "),
				Target(merged.Target)),
			FineAxisRouteDto fine => ("Fine axis", Source(fine.Source), Both(Target(fine.Coarse), Target(fine.Fine), " + ")),
			AbsoluteRelativeRouteDto relative => ("Absolute from relative", Source(relative.Source),
				Both(Target(relative.Increase), Target(relative.Decrease), " / ")),
			IUnsupportedDto unsupported => ("Not supported", Endpoint.Plain(unsupported.Description), Endpoint.Plain(string.Empty)),
			_ => (route.GetType().Name, Endpoint.Plain(string.Empty), Endpoint.Plain(string.Empty)),
		};
		return new(route, kind, input, output);
	}

	public Endpoint Source(AxisSourceDto source)
	{
		switch (source)
		{
			case DeviceAxisSourceDto axis:
				var key = Key(axis.Axis);
				var name = DeviceOf(axis.Device)?.Axes?.GetValueOrDefault(key)?.Name;
				return new(name ?? AxisName(axis.Axis), Device(axis.Device), $"{Device(axis.Device)}, {AxisName(axis.Axis)}", name is not null,
					Rename(axis.Device, (device, to) => device with
					{
						Axes = Set(device.Axes, key, current => (current ?? new()) with { Name = to }, static axis => axis.Neutral is null),
					}));
			case MouseAxisSourceDto mouse:
				return new($"Mouse {mouse.Axis}", "Mouse", $"Mouse, {mouse.Axis}", IsNamed: true);
			case IUnsupportedDto unsupported:
				return Endpoint.Plain(unsupported.Description);
			default:
				return Endpoint.Plain(source.GetType().Name);
		}
	}

	public Endpoint Source(ButtonSourceDto source)
	{
		switch (source)
		{
			case DeviceButtonSourceDto button:
				var key = Key(button.Button);
				var name = DeviceOf(button.Device)?.Buttons?.GetValueOrDefault(key)?.Name;
				return new(name ?? $"Button {button.Button}", Device(button.Device), $"{Device(button.Device)}, Button {button.Button}",
					name is not null,
					Rename(button.Device, (device, to) => device with { Buttons = Set(device.Buttons, key, _ => new() { Name = to }, static _ => true) }));
			case HatSourceDto hat:
				var hatName = DeviceOf(hat.Device)?.Hats?.GetValueOrDefault(Key(hat.Hat))?.Name;
				return new($"{hatName ?? $"Hat {hat.Hat}"} {hat.Direction}", Device(hat.Device), $"{Device(hat.Device)}, hat {hat.Hat} {hat.Direction}",
					hatName is not null);
			case KeySourceDto pressed:
				return new($"{pressed.Key} key", "Keyboard", $"Keyboard, {pressed.Key}", IsNamed: true);
			case MouseButtonSourceDto mouse:
				return new($"{mouse.Button} mouse button", "Mouse", $"Mouse, {mouse.Button} button", IsNamed: true);
			case ProcessSourceDto process:
				return new($"{process.Program} {process.Condition}", "Program", process.Program, IsNamed: true);
			case IUnsupportedDto unsupported:
				return Endpoint.Plain(unsupported.Description);
			default:
				return Endpoint.Plain(source.GetType().Name);
		}
	}

	public Endpoint Target(AxisTargetDto target)
	{
		var key = Key(target.Axis);
		var name = OutputOf(target.Output)?.AxisNames?.GetValueOrDefault(key);
		return new(name ?? AxisName(target.Axis), Output(target.Output), $"{Output(target.Output)}, {AxisName(target.Axis)}", name is not null,
			Rename(target.Output, (output, to) => output with { AxisNames = Set(output.AxisNames, key, to) }));
	}

	public Endpoint Target(ButtonTargetDto target)
	{
		switch (target)
		{
			case OutputButtonTargetDto button:
				var key = Key(button.Button);
				var name = OutputOf(button.Output)?.ButtonNames?.GetValueOrDefault(key);
				return new(name ?? $"Button {button.Button}", Output(button.Output), $"{Output(button.Output)}, Button {button.Button}",
					name is not null,
					Rename(button.Output, (output, to) => output with { ButtonNames = Set(output.ButtonNames, key, to) }));
			case KeyTargetDto sent:
				return new($"{sent.Key} key", "Keyboard", $"Keyboard, {sent.Key}", IsNamed: true);
			case MouseButtonTargetDto mouse:
				return new($"{mouse.Button} mouse button", "Mouse", $"Mouse, {mouse.Button} button", IsNamed: true);
			case ScrollTargetDto scroll:
				return new($"Scroll {scroll.Direction}", "Mouse", $"Mouse wheel, {scroll.Direction}", IsNamed: true);
			case IUnsupportedDto unsupported:
				return Endpoint.Plain(unsupported.Description);
			default:
				return Endpoint.Plain(target.GetType().Name);
		}
	}

	/// <summary>A step of a macro or of entering and leaving a mode, as two words and a name.</summary>
	public (string Action, string What) Step(MacroActionDto action) => action switch
	{
		PressDto press => ("Press", Target(new OutputButtonTargetDto { Output = press.Output, Button = press.Button }).Name),
		ReleaseDto release => ("Release", Target(new OutputButtonTargetDto { Output = release.Output, Button = release.Button }).Name),
		WaitDto wait => ("Wait", $"{wait.DurationMs.ToString("0.##", CultureInfo.InvariantCulture)} ms"),
		PressKeyDto key => ("Press", $"{key.Key} key"),
		ReleaseKeyDto key => ("Release", $"{key.Key} key"),
		PressMouseButtonDto mouse => ("Press", $"{mouse.Button} mouse button"),
		ReleaseMouseButtonDto mouse => ("Release", $"{mouse.Button} mouse button"),
		MoveMouseDto move => ("Move mouse", $"{move.Dx}, {move.Dy}"),
		MoveMouseToDto move => ("Move mouse to", $"{move.X:0.##}, {move.Y:0.##}"),
		ScrollDto scroll => ("Scroll", $"{scroll.Direction}"),
		ActivateLayerDto layer => ("Enter mode", Mode(layer.Layer)),
		DeactivateLayerDto layer => ("Leave mode", Mode(layer.Layer)),
		CycleLayersActionDto cycle => ("Next mode of", string.Join(", ", cycle.Layers.Select(Mode))),
		IUnsupportedDto unsupported => ("Script", unsupported.Description),
		_ => (action.GetType().Name, string.Empty),
	};

	private static Endpoint Both(Endpoint first, Endpoint second, string between) =>
		new($"{first.Name}{between}{second.Name}", first.Group == second.Group ? first.Group : string.Empty,
			$"{first.Origin}{between}{second.Origin}", first.IsNamed && second.IsNamed);

	private static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";

	private Func<ProfileDocument, string?, ProfileDocument>? Rename(string alias, Func<DeviceDto, string?, DeviceDto> change) =>
		_OwnDevices && _Devices.ContainsKey(alias)
			? (document, to) => document with { Devices = document.Devices!.SetItem(alias, change(document.Devices[alias], Clean(to))) }
			: null;

	private Func<ProfileDocument, string?, ProfileDocument>? Rename(string id, Func<OutputDto, string?, OutputDto> change) =>
		_Outputs.ContainsKey(id)
			? (document, to) => document with { Outputs = document.Outputs!.SetItem(id, change(document.Outputs[id], Clean(to))) }
			: null;

	private static string? Clean(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

	// An entry that says nothing anymore leaves the file.
	private static ImmutableSortedDictionary<string, string>? Set(ImmutableSortedDictionary<string, string>? names, string key, string? to)
	{
		names ??= ImmutableSortedDictionary<string, string>.Empty;
		names = to is null ? names.Remove(key) : names.SetItem(key, to);
		return names.IsEmpty ? null : names;
	}

	private static ImmutableSortedDictionary<string, T>? Set<T>(
		ImmutableSortedDictionary<string, T>? controls, string key, Func<T?, T> change, Func<T, bool> hasOnlyName)
		where T : class
	{
		controls ??= ImmutableSortedDictionary<string, T>.Empty;
		var changed = change(controls.GetValueOrDefault(key));
		var name = changed switch
		{
			DeviceAxisDto axis => axis.Name,
			NamedControlDto control => control.Name,
			_ => string.Empty,
		};
		controls = name is null && hasOnlyName(changed) ? controls.Remove(key) : controls.SetItem(key, changed);
		return controls.IsEmpty ? null : controls;
	}

	/// <summary>The name of a mode by its id.</summary>
	public string Mode(string id) =>
		(document.Layers ?? []).FirstOrDefault(layer => string.Equals(layer.Id, id, StringComparison.OrdinalIgnoreCase)) is { } layer
			? layer.Name ?? (string.Equals(layer.Id, LayerDto.MainId, StringComparison.OrdinalIgnoreCase) ? "Main" : layer.Id)
			: "Missing mode";

	// The runtime compares aliases and ids without regard to case, so the names are found the same way.
	private DeviceDto? DeviceOf(string alias) =>
		_Devices.GetValueOrDefault(alias) ?? _Devices.FirstOrDefault(device => string.Equals(device.Key, alias, StringComparison.OrdinalIgnoreCase)).Value;

	private OutputDto? OutputOf(string id) =>
		_Outputs.GetValueOrDefault(id) ?? _Outputs.FirstOrDefault(output => string.Equals(output.Key, id, StringComparison.OrdinalIgnoreCase)).Value;

	private string Device(string alias) => DeviceOf(alias)?.Name ?? "Unknown device";
	private string Output(string id) => OutputOf(id)?.Name ?? "Unknown output";

	/// <summary>An axis as the user reads it: "Slider 1", not the code name "Slider1".</summary>
	public static string AxisName(Axis axis)
	{
		var name = axis.ToString();
		var digit = name.AsSpan().IndexOfAnyInRange('0', '9');
		return digit > 0 ? $"{name[..digit]} {name[digit..]}" : name;
	}

	// The keys of the name maps are written like the values in the file.
	private static string Key(Axis axis) => axis.ToString() is var name ? char.ToLowerInvariant(name[0]) + name[1..] : string.Empty;
	private static string Key(int number) => number.ToString(CultureInfo.InvariantCulture);
}
