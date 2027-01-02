using System.Globalization;
using System.Runtime.InteropServices;

namespace SharpSticks.InputAbstractions;

/// What identifies a physical input device independently of the order the platform
/// enumerates it in.
public readonly record struct InputDeviceIdentity
{
	public required string ProductName { get; init; }

	/// Per-hardware-kind identity (see <see cref="JoystickDevice.ProductGuid"/>).
	public required Guid ProductGuid { get; init; }

	/// Per-instance identity (see <see cref="JoystickDevice.InstanceGuid"/>);
	/// <see cref="Guid.Empty"/> when unknown.
	public Guid InstanceGuid { get; init; }

	/// <summary>
	/// The instance id that an earlier version of the backend gave this device, where the way to make it has changed.
	/// What was saved with it still finds the device. <see cref="Guid.Empty"/> where there is none.
	/// </summary>
	public Guid FormerInstanceGuid { get; init; }

	/// <summary>Whether this connected device is the one that was saved under an instance id.</summary>
	public bool IsInstance(Guid saved) => saved != Guid.Empty && (InstanceGuid == saved || FormerInstanceGuid == saved);
}

/// <summary>
/// A device id a profile was compiled against, plus the identity of the device it meant. Inputs can be bound on it, whether
/// or not the device is connected: <c>stick.BindAxis(Axis.X)</c>, <c>stick.BindButton(1)</c>.
/// </summary>
public readonly record struct DeclaredInputDevice : IJoystickDevice
{
	/// <summary>The number by which the bindings of a profile name the device.</summary>
	public required int DeviceId { get; init; }

	/// <summary>By which the device is found when the profile starts.</summary>
	public required InputDeviceIdentity Identity { get; init; }
}

/// <summary>
/// Registry of the input devices a profile was compiled against. The source generator emits a
/// module initializer that registers every device behind a generated <c>DeviceIds</c> constant.
/// The platform enumerators then hand each connected device the id its declaration carries
/// (see <see cref="AssignDeviceIds(ReadOnlySpan{InputDeviceIdentity})"/>), so a compiled profile
/// keeps working when the platform enumerates the devices in a different order than at build
/// time. With nothing registered, device ids are the plain enumeration indexes.
/// </summary>
public static class DeclaredInputDevices
{
	private static readonly Dictionary<int, DeclaredInputDevice> ByDeviceId = new();
	private static readonly Lock Gate = new();

	/// <summary>
	/// Declares a device, so that the connected one gets this id in whatever order the system lists them. Call it before the
	/// profile is built. The generated code does it for the devices that it has names for; a script without those calls it itself.
	/// </summary>
	/// <param name="deviceId">Any number from 0 that no other device has. Declaring it again replaces the device.</param>
	/// <param name="productName">As the system reports it. It finds the device if there is no <paramref name="productGuid"/>.</param>
	/// <param name="productGuid">The kind of device. <see cref="Guid.Empty"/> if it is not known.</param>
	/// <param name="instanceGuid">
	/// This one device among several of its kind. Without a match, any free one of the kind is taken. <see cref="Guid.Empty"/> if it doesn't matter.
	/// </param>
	/// <returns>The device, to bind its inputs on.</returns>
	/// <example>
	/// <code>
	/// var stick = DeclaredInputDevices.Register(0, "VPC Stick", productGuid, instanceGuid);
	/// var trigger = stick.BindButton(1);
	/// var brake = stick.BindAxis(Axis.Slider1).WithMode(AxisMode.Unsigned).FallbackTo(AxisDefault.Min);
	/// </code>
	/// </example>
	public static DeclaredInputDevice Register(int deviceId, string productName, Guid productGuid, Guid instanceGuid)
	{
		lock (Gate)
		{
			return ByDeviceId[deviceId] = new()
			{
				DeviceId = deviceId,
				Identity = new()
				{
					ProductName = productName,
					ProductGuid = productGuid,
					InstanceGuid = instanceGuid,
				},
			};
		}
	}

	public static bool TryGet(int deviceId, out DeclaredInputDevice device)
	{
		lock (Gate)
		{
			return ByDeviceId.TryGetValue(deviceId, out device);
		}
	}

	internal static ImmutableArray<DeclaredInputDevice> All
	{
		get
		{
			lock (Gate)
			{
				return [..ByDeviceId.Values];
			}
		}
	}

	/// The lowest id that was declared for a device of this name.
	internal static int? FindId(string productName)
	{
		lock (Gate)
		{
			int? found = null;
			foreach (var (deviceId, device) in ByDeviceId)
			{
				if (device.Identity.ProductName == productName && !(found < deviceId))
				{
					found = deviceId;
				}
			}

			return found;
		}
	}

	private enum InstanceMatch
	{
		/// <summary>Any device of the product.</summary>
		None,
		Current,
		Former,
	}

	/// "4 ('VPC Stick WarBRD')" for a declared id, the bare number otherwise.
	public static string Describe(int deviceId) =>
		TryGet(deviceId, out var device)
			? $"{deviceId} ('{device.Identity.ProductName}')"
			: deviceId.ToString(CultureInfo.InvariantCulture);

	/// Device ids for <paramref name="connected"/> (in enumeration order) against the registry.
	public static ImmutableArray<int> AssignDeviceIds(ReadOnlySpan<InputDeviceIdentity> connected)
	{
		DeclaredInputDevice[] declared;
		lock (Gate)
		{
			declared = [..ByDeviceId.Values];
		}

		var deviceIds = new int[connected.Length];
		AssignDeviceIds(declared, connected, deviceIds);
		return ImmutableCollectionsMarshal.AsImmutableArray(deviceIds);
	}

	/// <summary>
	/// Pairs each declaration with a connected device and gives that device the declared id.
	/// Tier 1: same product and same (non-empty) instance guid, then the same with the instance guid
	/// that a device had formerly (<see cref="InputDeviceIdentity.FormerInstanceGuid"/>). Tier 2: the remaining
	/// declarations of a product, by ascending declared id, take the remaining connected devices
	/// of that product in enumeration order. Tier 3: a declaration without a product guid takes the device
	/// of its name, if exactly one is connected and no other declaration wants it by its name too
	/// (see <see cref="FindByName"/>). A declaration nothing matches keeps its id reserved,
	/// so the id reads as "not connected" instead of silently naming another device. Connected
	/// devices without a declaration get the free ids, ascending in enumeration order.
	/// </summary>
	public static void AssignDeviceIds(
		ReadOnlySpan<DeclaredInputDevice> declared,
		ReadOnlySpan<InputDeviceIdentity> connected,
		Span<int> deviceIds)
	{
		if (deviceIds.Length != connected.Length)
		{
			throw new ArgumentException("One device id slot per connected device is required.", nameof(deviceIds));
		}

		const int unassigned = -1;
		deviceIds.Fill(unassigned);

		using var sortedDeclared = new PooledList<DeclaredInputDevice>(declared.Length);
		foreach (var declaration in declared)
		{
			sortedDeclared.Add(declaration);
		}

		sortedDeclared.Sort(static (a, b) => a.DeviceId.CompareTo(b.DeviceId));

		using var reservedIds = new PooledSet<int>();
		foreach (var declaration in sortedDeclared)
		{
			reservedIds.Add(declaration.DeviceId);
		}

		// The id of today first, for all of them: a former id of one device must not take what is another's by its id of today.
		using var formerly = new PooledList<DeclaredInputDevice>(sortedDeclared.Count);
		foreach (var declaration in sortedDeclared)
		{
			var match = declaration.Identity.InstanceGuid == Guid.Empty
				? unassigned
				: FindUnassigned(connected, deviceIds, declaration.Identity, InstanceMatch.Current);
			if (match == unassigned)
			{
				formerly.Add(declaration);
			}
			else
			{
				deviceIds[match] = declaration.DeviceId;
			}
		}

		using var pending = new PooledList<DeclaredInputDevice>(formerly.Count);
		foreach (var declaration in formerly)
		{
			var match = declaration.Identity.InstanceGuid == Guid.Empty
				? unassigned
				: FindUnassigned(connected, deviceIds, declaration.Identity, InstanceMatch.Former);
			if (match == unassigned)
			{
				pending.Add(declaration);
			}
			else
			{
				deviceIds[match] = declaration.DeviceId;
			}
		}

		using var byName = new PooledList<DeclaredInputDevice>();
		foreach (var declaration in pending)
		{
			var match = FindUnassigned(connected, deviceIds, declaration.Identity, InstanceMatch.None);
			if (match != unassigned)
			{
				deviceIds[match] = declaration.DeviceId;
			}
			else if (declaration.Identity.ProductGuid == Guid.Empty)
			{
				byName.Add(declaration);
			}
		}

		// Last, so that a name takes nothing from a declaration that says more.
		foreach (var declaration in byName)
		{
			var name = declaration.Identity.ProductName;
			if (FindByName(connected, declaration.Identity) is (1, var match) && deviceIds[match] == unassigned
			    && byName.FindAll(other => other.Identity.ProductName == name).Count == 1)
			{
				deviceIds[match] = declaration.DeviceId;
			}
		}

		var nextFreeId = 0;
		for (var index = 0; index < deviceIds.Length; index++)
		{
			if (deviceIds[index] != unassigned)
			{
				continue;
			}

			while (reservedIds.Contains(nextFreeId))
			{
				nextFreeId++;
			}

			deviceIds[index] = nextFreeId++;
		}

		static int FindUnassigned(
			ReadOnlySpan<InputDeviceIdentity> connected,
			ReadOnlySpan<int> deviceIds,
			in InputDeviceIdentity wanted,
			InstanceMatch instance)
		{
			for (var index = 0; index < connected.Length; index++)
			{
				if (deviceIds[index] != unassigned || !IsSameProduct(connected[index], wanted))
				{
					continue;
				}

				if (instance switch
				    {
					    InstanceMatch.Current => connected[index].InstanceGuid == wanted.InstanceGuid,
					    InstanceMatch.Former => connected[index].FormerInstanceGuid == wanted.InstanceGuid,
					    _ => true,
				    })
				{
					return index;
				}
			}

			return unassigned;
		}

		// A backend that cannot derive a product guid leaves it empty; the name decides then.
		static bool IsSameProduct(in InputDeviceIdentity a, in InputDeviceIdentity b) =>
			a.ProductGuid == b.ProductGuid
			&& (a.ProductGuid != Guid.Empty
			    || string.Equals(a.ProductName, b.ProductName, StringComparison.Ordinal));
	}

	/// <summary>
	/// The connected devices that a device without a product guid can mean: those with its name. Only a single one is
	/// no guess, whatever else the others are used for.
	/// </summary>
	/// <returns>How many there are, and the first one or -1. None for a device that has a product guid, which says more than a name.</returns>
	internal static (int Count, int First) FindByName(ReadOnlySpan<InputDeviceIdentity> connected, in InputDeviceIdentity wanted)
	{
		var (count, first) = (0, -1);
		if (wanted.ProductGuid != Guid.Empty)
		{
			return (count, first);
		}

		for (var index = 0; index < connected.Length; index++)
		{
			if (string.Equals(connected[index].ProductName, wanted.ProductName, StringComparison.Ordinal))
			{
				(count, first) = (count + 1, count == 0 ? index : first);
			}
		}

		return (count, first);
	}
}
