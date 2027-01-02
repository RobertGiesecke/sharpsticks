using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The changes of the Devices tab. Each takes the profile and gives the changed one. Routes point to
/// the id of a device, which none of them changes, so all routes follow.
/// </summary>
public static class DevicesEdits
{
	public static ProfileDocument RenameInput(ProfileDocument document, string alias, string name) =>
		ChangeInput(document, alias, device => device.Name == name ? device : device with { Name = name });

	public static ProfileDocument RenameOutput(ProfileDocument document, string id, string name) =>
		ChangeOutput(document, id, output => output.Name == name ? output : output with { Name = name });

	/// <summary>
	/// Null takes the position back, so that it is assumed again. No route changes: those without settings
	/// of their own follow the axis, and the others say how they read it, see <see cref="RouteReading"/>.
	/// </summary>
	public static ProfileDocument SetNeutral(ProfileDocument document, string alias, Axis axis, NeutralDto? neutral) => ChangeAxis(document, alias, axis, entry => entry with { Neutral = neutral });

	/// <summary>Changes what the profile says about an axis of a device, which can be nothing so far.</summary>
	internal static ProfileDocument ChangeAxis(ProfileDocument document, string alias, Axis axis, Func<DeviceAxisDto, DeviceAxisDto> change) =>
		ChangeInput(document, alias, device =>
		{
			var axes = device.Axes ?? ImmutableSortedDictionary<string, DeviceAxisDto>.Empty;
			var key = axes.Keys.FirstOrDefault(key => ControlNames.TryParseAxis(key, out var known) && known == axis) ?? AxisKey(axis);
			var entry = axes.GetValueOrDefault(key) ?? new();
			var changed = change(entry);
			if (changed == entry)
			{
				return device;
			}

			// An entry that says nothing anymore leaves the file.
			axes = changed == new DeviceAxisDto() ? axes.Remove(key) : axes.SetItem(key, changed);
			return device with { Axes = axes.IsEmpty ? null : axes };
		});

	/// <summary>
	/// Gives axes the range that fits where they are now. One that is somewhere in between stays as it is, and so does
	/// everything if the device isn't there: then its values are old or made up, and the profile would keep a guess.
	/// </summary>
	/// <param name="connected">What is connected now. Null if nobody knows. Then a device with values counts as there.</param>
	/// <param name="values">Where each axis is, from -1 to 1. Null if it can't be read.</param>
	/// <returns>The same document if nothing was detected.</returns>
	public static ProfileDocument SetDetected(ProfileDocument document, DeviceList? connected, string alias, IEnumerable<(Axis Axis, double? Value)> values)
	{
		if (connected is not null && DeviceMatch.Find(document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty, connected)
			    .FirstOrDefault(match => ProfileIds.Comparer.Equals(match.Alias, alias)) is not { Current: not null, Ambiguous: false })
		{
			return document;
		}

		foreach (var (axis, value) in values)
		{
			if (DetailsInput.Detect(value) is { } kind)
			{
				document = SetNeutral(document, alias, axis, new() { Kind = kind });
			}
		}

		return document;
	}

	public static NeutralDto? Neutral(DeviceDto device, Axis axis) => device.Axes?
		.FirstOrDefault(entry => ControlNames.TryParseAxis(entry.Key, out var known) && known == axis).Value?.Neutral;

	/// <summary>
	/// Gives the device other hardware on this system. The device that had it until now gets the old
	/// one in exchange, or nothing if there was none.
	/// </summary>
	public static ProfileDocument Assign(ProfileDocument document, string system, string alias, ConnectedDevice hardware, string? previousAlias)
	{
		var old = document.Devices?.GetValueOrDefault(alias)?.Identities?.GetValueOrDefault(system);
		if (previousAlias is not null && previousAlias != alias)
		{
			document = ChangeInput(document, previousAlias, device => WithIdentity(device, system, old));
		}

		return ChangeInput(document, alias, device => WithIdentity(device, system, hardware.ToIdentity(DateTimeOffset.UtcNow)));
	}

	/// <summary>
	/// Stores what the connected devices report about themselves now, for the devices that were found as the very ones
	/// that are assigned. A device whose details are as stored is left alone, so that the time it was last seen alone
	/// never makes a profile another one.
	/// </summary>
	/// <param name="document">The profile.</param>
	/// <param name="system">The system the app runs on.</param>
	/// <param name="matches">From <c>DeviceMatch.Find</c> for the devices of this document.</param>
	/// <param name="now">When they were seen.</param>
	/// <returns>The same document if nothing differs.</returns>
	public static ProfileDocument Refresh(ProfileDocument document, string system, ImmutableArray<DeviceMatch> matches, DateTimeOffset now)
	{
		foreach (var match in matches)
		{
			if (match is not { Alias: { } alias, Match: DeviceMatchKind.Exact, Ambiguous: false, Current: { } current }
			    || document.Devices?.GetValueOrDefault(alias)?.Identities?.GetValueOrDefault(system) is not { } stored)
			{
				continue;
			}

			// Whatever else is stored, such as what another stream of work adds, stays as it is.
			var fresh = stored with
			{
				ProductName = current.ProductName,
				InstanceName = current.InstanceName ?? stored.InstanceName,
				// Another one only where the device was found by the id it had formerly.
				InstanceGuid = current.InstanceGuid ?? stored.InstanceGuid,
				Axes = current.Axes ?? stored.Axes,
				ButtonCount = current.ButtonCount ?? stored.ButtonCount,
				EventPath = current.EventPath ?? stored.EventPath,
			};
			if (fresh.ProductName != stored.ProductName || fresh.InstanceName != stored.InstanceName || fresh.InstanceGuid != stored.InstanceGuid || fresh.ButtonCount != stored.ButtonCount
			    || fresh.EventPath != stored.EventPath || !(fresh.Axes ?? []).SequenceEqual(stored.Axes ?? []))
			{
				document = ChangeInput(document, alias, device => WithIdentity(device, system, fresh with { LastSeen = now }));
			}
		}

		return document;
	}

	public static ProfileDocument Forget(ProfileDocument document, string system, string alias) =>
		ChangeInput(document, alias, device => WithIdentity(device, system, null));

	/// <summary>A connected device comes into the profile. Where the system knows what its axes are, they get these names.</summary>
	public static ProfileDocument AddInput(ProfileDocument document, string system, string alias, string name, ConnectedDevice hardware)
	{
		var devices = document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;
		return document with
		{
			Devices = devices.Add(alias, WithIdentity(new()
			{
				Name = name,
				Axes = hardware.AxisNames?.ToImmutableSortedDictionary(static axis => axis.Key, static axis => new DeviceAxisDto { Name = axis.Value }),
			}, system, hardware.ToIdentity(DateTimeOffset.UtcNow))),
		};
	}

	public static ProfileDocument RemoveInput(ProfileDocument document, string alias) =>
		document.Devices is { } devices && devices.ContainsKey(alias) ? document with { Devices = devices.Remove(alias) } : document;

	public static ProfileDocument AddOutput(ProfileDocument document, string id, string name, uint number, OutputSlot? slot)
	{
		var outputs = document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty;
		return document with
		{
			Outputs = outputs.Add(id, new() { DeviceId = number, Name = name, Axes = slot?.Axes, ButtonCount = slot?.ButtonCount, HatCount = Hats(slot?.HatCount) }),
		};
	}

	public static ProfileDocument RemoveOutput(ProfileDocument document, string id) =>
		document.Outputs is { } outputs && outputs.ContainsKey(id) ? document with { Outputs = outputs.Remove(id) } : document;

	/// <summary>Sends an output device to another number. If another one has that number, the two swap.</summary>
	public static ProfileDocument AssignOutput(ProfileDocument document, string id, uint number, OutputSlot? slot)
	{
		if (document.Outputs?.GetValueOrDefault(id) is not { } old || old.DeviceId == number)
		{
			return document;
		}

		if (document.Outputs.FirstOrDefault(output => output.Value.DeviceId == number).Key is { } other)
		{
			var swapped = document.Outputs[other];
			document = ChangeOutput(document, other, output =>
				output with { DeviceId = old.DeviceId, Axes = old.Axes, ButtonCount = old.ButtonCount, HatCount = old.HatCount });
			return ChangeOutput(document, id, output =>
				output with { DeviceId = number, Axes = swapped.Axes, ButtonCount = swapped.ButtonCount, HatCount = swapped.HatCount });
		}

		return ChangeOutput(document, id, output => output with
		{
			DeviceId = number,
			Axes = slot?.Axes ?? output.Axes,
			ButtonCount = slot?.ButtonCount ?? output.ButtonCount,
			HatCount = slot?.HatCount is { } hats ? Hats(hats) : output.HatCount,
		});
	}

	public static ProfileDocument SetOutputControls(ProfileDocument document, string id, ImmutableArray<Axis> axes, int? buttons, int? hats) =>
		ChangeOutput(document, id, output => output.ButtonCount == buttons && (output.HatCount ?? 0) == (hats ?? 0) && output.Axes.OrEmpty().SequenceEqual(axes)
			? output
			: output with { Axes = axes, ButtonCount = buttons, HatCount = Hats(hats) });

	/// <summary>A virtual stick without hats says nothing about them in the file, as before there were any.</summary>
	private static int? Hats(int? count) => count is null or 0 ? null : Math.Min(count.Value, OutputHatTargetDto.MaxHats);

	/// <summary>An id for a new input device. The ids of the library's other devices are not free: the device would become one of them.</summary>
	public static string NewInputId(ProfileDocument document, string name) =>
		NewId([..document.Devices?.Keys ?? [], ..document.Followed?.Library?.Keys ?? [], ..document.Followed?.Own?.Keys ?? []], name, "device");

	/// <summary>An id made from the name, such as "leftStick". Nobody sees it in the editor, but it is in the file.</summary>
	public static string NewId(IEnumerable<string> used, string name, string fallback)
	{
		var text = new StringBuilder();
		var isStart = false;
		foreach (var letter in name)
		{
			if (!char.IsAsciiLetterOrDigit(letter))
			{
				isStart = text.Length > 0;
				continue;
			}

			text.Append(text.Length == 0 ? char.ToLowerInvariant(letter) : isStart ? char.ToUpperInvariant(letter) : letter);
			isStart = false;
		}

		var taken = used.ToHashSet(ProfileIds.Comparer);
		var id = text.Length > 0 && char.IsAsciiLetter(text[0]) ? text.ToString() : fallback;
		var candidate = id;
		for (var number = 2; taken.Contains(candidate); number++)
		{
			candidate = $"{id}{number}";
		}

		return candidate;
	}

	private static DeviceDto WithIdentity(DeviceDto device, string system, DeviceIdentityDto? identity)
	{
		var identities = device.Identities ?? ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty;
		if (identity is null && !identities.ContainsKey(system))
		{
			return device;
		}

		identities = identity is null ? identities.Remove(system) : identities.SetItem(system, identity);
		return device with { Identities = identities.IsEmpty ? null : identities };
	}

	// ---- The order of the devices ------------------------------------------------------------------
	// The user's own order is a number in the device's "ui" object, so it goes with the device into a shared file and
	// out of it. Devices without one come after the others, by name and never by id: new ones are at the end.

	internal const string OrderKey = "order";

	/// <summary>The devices as the tabs show them.</summary>
	public static IEnumerable<KeyValuePair<string, DeviceDto>> InOrder(ImmutableSortedDictionary<string, DeviceDto>? devices) =>
		(devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
		.OrderBy(static device => Order(device.Value) ?? double.MaxValue)
		.ThenBy(static device => device.Value.Name ?? device.Key, StringComparer.CurrentCultureIgnoreCase)
		.ThenBy(static device => device.Key, StringComparer.Ordinal);

	/// <summary>Puts a device in front of another one, or at the end.</summary>
	/// <param name="before">Null for the end.</param>
	public static ProfileDocument MoveInput(ProfileDocument document, string alias, string? before)
	{
		if (document.Devices is not { } devices || !devices.ContainsKey(alias) || before == alias)
		{
			return document;
		}

		var now = InOrder(devices).Select(static device => device.Key).ToList();
		var order = now.Where(other => other != alias).ToList();
		var index = before is null ? -1 : order.IndexOf(before);
		order.Insert(index < 0 ? order.Count : index, alias);
		if (order.SequenceEqual(now))
		{
			return document;
		}

		// All of them get a number: one that had none would otherwise jump behind the moved one.
		for (var place = 0; place < order.Count; place++)
		{
			var device = devices[order[place]];
			if (Order(device) != place + 1)
			{
				var ui = (JsonObject?)device.Ui?.DeepClone() ?? [];
				ui[OrderKey] = (double)(place + 1);
				devices = devices.SetItem(order[place], device with { Ui = ui });
			}
		}

		return document with { Devices = devices };
	}

	private static double? Order(DeviceDto device) =>
		device.Ui is { } ui && ui.TryGetPropertyValue(OrderKey, out var node) && node is JsonValue value && value.TryGetValue<double>(out var order) ? order : null;

	private static ProfileDocument ChangeInput(ProfileDocument document, string alias, Func<DeviceDto, DeviceDto> change)
	{
		if (document.Devices?.GetValueOrDefault(alias) is not { } device || change(device) is var changed && ReferenceEquals(changed, device))
		{
			return document;
		}

		return document with { Devices = document.Devices.SetItem(alias, changed) };
	}

	private static ProfileDocument ChangeOutput(ProfileDocument document, string id, Func<OutputDto, OutputDto> change)
	{
		if (document.Outputs?.GetValueOrDefault(id) is not { } output || change(output) is var changed && ReferenceEquals(changed, output))
		{
			return document;
		}

		return document with { Outputs = document.Outputs.SetItem(id, changed) };
	}

	internal static string AxisKey(Axis axis) => axis.ToString() is var name ? char.ToLowerInvariant(name[0]) + name[1..] : string.Empty;
}
