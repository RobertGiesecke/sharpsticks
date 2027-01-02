namespace SharpSticks.Tests;

/// <summary>
/// A compiled profile addresses devices by the ids it was built against; the
/// enumerators hand those ids to the devices they were declared for, whatever
/// order the platform lists them in.
/// </summary>
public sealed class DeclaredInputDevicesTests
{
	private static readonly Guid StickProduct = Guid.Parse("00000001-0000-0000-0000-504944564944");
	private static readonly Guid ThrottleProduct = Guid.Parse("00000002-0000-0000-0000-504944564944");
	private static readonly Guid VJoyProduct = Guid.Parse("00000003-0000-0000-0000-504944564944");

	private static readonly Guid InstanceA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000000");
	private static readonly Guid InstanceB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000000");
	private static readonly Guid InstanceC = Guid.Parse("cccccccc-0000-0000-0000-000000000000");

	private static InputDeviceIdentity Device(string name, Guid product, Guid instance = default) => new()
	{
		ProductName = name,
		ProductGuid = product,
		InstanceGuid = instance,
	};

	private static DeclaredInputDevice Declared(int deviceId, InputDeviceIdentity identity) => new()
	{
		DeviceId = deviceId,
		Identity = identity,
	};

	private static int[] Assign(DeclaredInputDevice[] declared, params InputDeviceIdentity[] connected)
	{
		var deviceIds = new int[connected.Length];
		DeclaredInputDevices.AssignDeviceIds(declared, connected, deviceIds);
		return deviceIds;
	}

	[Fact]
	public void WithoutDeclarations_IdsAreEnumerationIndexes()
	{
		var ids = Assign(
			[],
			Device("Stick", StickProduct),
			Device("Throttle", ThrottleProduct),
			Device("vJoy Device", VJoyProduct));

		Assert.Equal([0, 1, 2], ids);
	}

	[Fact]
	public void ANameAlone_FindsTheOnlyDeviceThatIsCalledSo()
	{
		DeclaredInputDevice[] declared = [Declared(3, Device("Stick", Guid.Empty))];

		Assert.Equal([0, 3], Assign(declared, Device("Throttle", ThrottleProduct, InstanceA), Device("Stick", StickProduct, InstanceB)));
		Assert.Equal([0], Assign(declared, Device("stick", StickProduct, InstanceB)));
	}

	[Fact]
	public void ANameAlone_IsNoGuess()
	{
		// Two are called so, whatever else one of them is used for.
		Assert.Equal([0, 1], Assign([Declared(3, Device("Stick", Guid.Empty))], Device("Stick", StickProduct, InstanceA), Device("Stick", ThrottleProduct, InstanceB)));
		Assert.Equal([5, 0], Assign([Declared(3, Device("Stick", Guid.Empty)), Declared(5, Device("Stick", StickProduct, InstanceA))],
			Device("Stick", StickProduct, InstanceA), Device("Stick", StickProduct, InstanceB)));
		// Or two want the same one.
		Assert.Equal([0], Assign([Declared(3, Device("Stick", Guid.Empty)), Declared(4, Device("Stick", Guid.Empty))], Device("Stick", StickProduct, InstanceA)));
	}

	[Fact]
	public void ANameAlone_TakesNothingFromWhoeverSaysMore()
	{
		// The lower id would come first among equals.
		Assert.Equal([4], Assign([Declared(3, Device("Stick", Guid.Empty)), Declared(4, Device("Stick", StickProduct))], Device("Stick", StickProduct, InstanceA)));
		// A product id still never gives way to a name.
		Assert.Equal([0], Assign([Declared(3, Device("Stick", ThrottleProduct))], Device("Stick", StickProduct, InstanceA)));
		// And without product ids on both sides, two of a name are given out in their order, as before.
		Assert.Equal([3, 4], Assign([Declared(3, Device("Stick", Guid.Empty)), Declared(4, Device("Stick", Guid.Empty))], Device("Stick", Guid.Empty), Device("Stick", Guid.Empty)));
	}

	[Fact]
	public void ReorderedEnumeration_KeepsTheDeclaredIds()
	{
		DeclaredInputDevice[] declared =
		[
			Declared(0, Device("Throttle", ThrottleProduct, InstanceA)),
			Declared(4, Device("Stick", StickProduct, InstanceB)),
		];

		var ids = Assign(
			declared,
			Device("Stick", StickProduct, InstanceB),
			Device("vJoy Device", VJoyProduct),
			Device("Throttle", ThrottleProduct, InstanceA));

		Assert.Equal([4, 1, 0], ids);
	}

	[Fact]
	public void UnknownInstance_FallsBackToTheProduct()
	{
		DeclaredInputDevice[] declared = [Declared(4, Device("Stick", StickProduct, InstanceA))];

		var ids = Assign(
			declared,
			Device("Throttle", ThrottleProduct, InstanceB),
			Device("Stick", StickProduct, InstanceC));

		Assert.Equal([0, 4], ids);
	}

	[Fact]
	public void TwinDevices_AreToldApartByInstance()
	{
		DeclaredInputDevice[] declared =
		[
			Declared(2, Device("Stick", StickProduct, InstanceA)),
			Declared(3, Device("Stick", StickProduct, InstanceB)),
		];

		var ids = Assign(
			declared,
			Device("Stick", StickProduct, InstanceB),
			Device("Stick", StickProduct, InstanceA));

		Assert.Equal([3, 2], ids);
	}

	[Fact]
	public void ADeviceIsFoundByTheInstanceItHadFormerly()
	{
		// Saved when the backend made other instance ids: A and B are what the two sticks had then.
		DeclaredInputDevice[] declared =
		[
			Declared(2, Device("Stick", StickProduct, InstanceA)),
			Declared(3, Device("Stick", StickProduct, InstanceB)),
		];

		var ids = Assign(
			declared,
			Device("Stick", StickProduct, Guid.NewGuid()) with { FormerInstanceGuid = InstanceB },
			Device("Stick", StickProduct, Guid.NewGuid()) with { FormerInstanceGuid = InstanceA });

		Assert.Equal([3, 2], ids);
	}

	[Fact]
	public void TheInstanceOfTodayComesBeforeAFormerOne()
	{
		DeclaredInputDevice[] declared =
		[
			Declared(2, Device("Stick", StickProduct, InstanceA)),
			Declared(3, Device("Stick", StickProduct, InstanceB)),
		];

		// The first one had A formerly, which is the id of the second one today. And a former id is asked for only
		// where an id of today isn't found: the first one takes what is left, as one of the product.
		var ids = Assign(
			declared,
			Device("Stick", StickProduct, InstanceC) with { FormerInstanceGuid = InstanceA },
			Device("Stick", StickProduct, InstanceA));

		Assert.Equal([3, 2], ids);
		Assert.True(Device("Stick", StickProduct, InstanceC).IsInstance(InstanceC));
		Assert.True((Device("Stick", StickProduct, InstanceC) with { FormerInstanceGuid = InstanceA }).IsInstance(InstanceA));
		Assert.False(Device("Stick", StickProduct).IsInstance(Guid.Empty));
	}

	[Fact]
	public void TwinDevices_WithOneReplaced_PairTheLeftoverByOrder()
	{
		DeclaredInputDevice[] declared =
		[
			Declared(2, Device("Stick", StickProduct, InstanceA)),
			Declared(3, Device("Stick", StickProduct, InstanceB)),
		];

		var ids = Assign(
			declared,
			Device("Stick", StickProduct, InstanceC),
			Device("Stick", StickProduct, InstanceB));

		Assert.Equal([2, 3], ids);
	}

	[Fact]
	public void MissingDevice_KeepsItsIdReserved()
	{
		DeclaredInputDevice[] declared =
		[
			Declared(0, Device("Stick", StickProduct, InstanceA)),
			Declared(1, Device("Throttle", ThrottleProduct, InstanceB)),
		];

		var ids = Assign(
			declared,
			Device("vJoy Device", VJoyProduct),
			Device("Throttle", ThrottleProduct, InstanceB),
			Device("vJoy Device", VJoyProduct));

		// Id 0 stays unused: the stick is not connected, and no other device may answer to it.
		Assert.Equal([2, 1, 3], ids);
	}

	[Fact]
	public void UndeclaredDevices_KeepTheirEnumerationOrder()
	{
		DeclaredInputDevice[] declared = [Declared(1, Device("Stick", StickProduct, InstanceA))];

		var ids = Assign(
			declared,
			Device("vJoy Device", VJoyProduct),
			Device("vJoy Device", VJoyProduct),
			Device("Stick", StickProduct, InstanceA),
			Device("vJoy Device", VJoyProduct));

		Assert.Equal([0, 2, 1, 3], ids);
	}

	[Fact]
	public void WithoutProductGuid_TheNameDecides()
	{
		DeclaredInputDevice[] declared = [Declared(5, Device("Stick", Guid.Empty))];

		var ids = Assign(
			declared,
			Device("Throttle", Guid.Empty),
			Device("Stick", Guid.Empty));

		Assert.Equal([0, 5], ids);
	}

	private static AvailableInputDevice Connected(InputDeviceIdentity device, string? path) =>
		new(0, device.ProductName, device.ProductGuid, [], 0) { InstanceGuid = device.InstanceGuid, Path = path };

	[Fact]
	public void FindPath_TellsTwoOfAKindApart()
	{
		var (left, right) = (Device("Stick", StickProduct, InstanceA), Device("Stick", StickProduct, InstanceB));

		Assert.Equal("right", ConnectedInputDevices.FindPath(right, [Declared(0, left), Declared(1, right)], [Connected(left, "left"), Connected(right, "right")]));
		// Only the other one is there, and that one is in the profile itself.
		Assert.Null(ConnectedInputDevices.FindPath(right, [Declared(0, left), Declared(1, right)], [Connected(left, "left")]));
	}

	[Fact]
	public void FindPath_TakesTheOnlyOneOfItsKind_AsTheBindingsDo()
	{
		var (old, now) = (Device("Stick", StickProduct, InstanceA), Device("Stick", StickProduct, InstanceC));

		Assert.Equal("now", ConnectedInputDevices.FindPath(old, [Declared(3, old)], [Connected(Device("Throttle", ThrottleProduct), "throttle"), Connected(now, "now")]));
		Assert.Equal("now", ConnectedInputDevices.FindPath(old, [], [Connected(now, "now")]));
		Assert.Null(ConnectedInputDevices.FindPath(old, [], []));
	}

	[Fact]
	public void ARef_IsMadeFromTheDevice_AndKnowsIt()
	{
		InputDeviceRef device = Declared(70, Device("Stick", StickProduct, InstanceA));

		Assert.Equal((70, "Stick", InstanceA), (device.DeviceId, device.Name, device.Identity!.Value.InstanceGuid));
		// The same number in another version of the profile can be another device.
		Assert.NotEqual(device, Declared(70, Device("Stick", StickProduct, InstanceB)));
		Assert.Null(new InputDeviceRef(710071).Identity);
	}
}
