using System.Buffers;
using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What a type offers by name, from its code to the lines of a picker.</summary>
public sealed class OfferedEntryTests
{
	public enum Lamp
	{
		Shift1,
		VirtualDetents,
	}

	/// <summary>Each value is offered.</summary>
	[DeriveConfig("test.lampState")]
	public sealed record LampState : IComputedButtonSource
	{
		[InputDevice] public required string Device { get; init; }
		[OfferEachValue] public Lamp Which { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => throw new NotSupportedException();
	}

	/// <summary>Has a list.</summary>
	[DeriveConfig("test.shipState")]
	public sealed record ShipState : IComputedButtonSource
	{
		[OfferedEntries]
		public static IReadOnlyList<OfferedEntry<ShipState>> Known { get; } =
		[
			new() { Name = "Gear down", Group = "Flight", Description = "Locked.", Settings = new() { Device = "", Field = "gear", When = 2 } },
			new() { Name = "Landed", Settings = new() { Device = "", Field = "landed" } },
		];

		[InputDevice] public required string Device { get; init; }
		public required string Field { get; init; }
		public int When { get; init; } = 1;

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => throw new NotSupportedException();
	}

	/// <summary>Has a list, and a device that the settings hold by reference.</summary>
	[DeriveConfig("test.partState")]
	public sealed record PartState : IComputedButtonSource
	{
		[OfferedEntries]
		public static IReadOnlyList<OfferedEntry<PartState>> Known { get; } = [new() { Name = "Shift", Settings = new() { Device = default, Number = 1 } }];

		[InputDevice] public required InputDeviceRef Device { get; init; }
		public required int Number { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => throw new NotSupportedException();
	}

	/// <summary>Has a list for each of its maker, and more for some of them.</summary>
	[DeriveConfig("test.partedStickState")]
	public sealed record StickState : IComputedButtonSource
	{
		[OfferedEntries]
		public static IReadOnlyList<OfferedEntry<StickState>> Known { get; } = [new() { Name = "Shift", Settings = new() { Device = default, Field = "shift" } }];

		[OfferedFor]
		public static IEnumerable<OfferedEntry<StickState>> For(DeviceDescription device) => device switch
		{
			{ ProductName: "Broken" } => throw new InvalidOperationException("Unlucky."),
			{ Products: [2, ..] } => [new() { Name = $"Lamp of {device.ProductName}", Group = "Lamps", Settings = new() { Device = default, Field = $"{device.ButtonCount}" } }],
			_ => [],
		};

		[InputDevice(Vendor = 7)] public required InputDeviceRef Device { get; init; }
		public required string Field { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => throw new NotSupportedException();
	}

	private static DeviceDto Device(string name, ushort vendor, ushort product, string system = "windows") => new()
	{
		Name = $"My {name}", Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(system, new() { ProductName = name, ProductGuid = ProductGuidEncoder.Encode(vendor, product), ButtonCount = 31 }),
	};

	private static readonly ProfileDocument _Sticks = new()
	{
		FormatVersion = 1, Id = "p", Name = "P",
		Devices = new Dictionary<string, DeviceDto>
		{
			["plain"] = Device("Plain", 7, 1), ["lit"] = Device("Lit", 7, 2), ["broken"] = Device("Broken", 7, 2), ["other"] = Device("Other", 8, 2), ["unknown"] = new(),
		}.ToImmutableSortedDictionary(),
	};

	/// <summary>As the page gets it: the types from one question, and what they offer for the devices from another.</summary>
	private static CustomSchema Asked(CustomKind kind)
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(buffer))
		{
			CustomEntries.WriteFor(writer, CustomKinds.Create([kind]), OfferedEntries.Describe(_Sticks.Devices));
		}

		using var json = JsonDocument.Parse(buffer.WrittenMemory);
		return Assert.Single(CustomEntries.WithDevices(CustomKinds.FromSchemas([Described(kind)]), json.RootElement)).Schema;
	}

	private static string[] Lines(ProfileDocument document, CustomSchema schema) =>
		[..CustomOffer.Of([schema], document).Select(static offer => $"{offer.Group}/{offer.Text} {offer.Values.ToJsonString()}")];

	[Fact]
	public void EachDeviceOfItsMaker_HasWhatItCanDo()
	{
		var kind = Kind("test.partedStickState");
		// Before anybody has asked about the devices, each has what all of them have.
		Assert.Equal(
		[
			"""My Broken/Shift {"field":"shift","device":"broken"}""", """My Lit/Shift {"field":"shift","device":"lit"}""", """My Plain/Shift {"field":"shift","device":"plain"}""", "Set up yourself/Parted stick state {}",
		], Lines(_Sticks, Described(kind)));

		var asked = Asked(kind);
		Assert.Equal(
		[
			"""My Broken/Shift {"field":"shift","device":"broken"}""", """My Lit/Shift {"field":"shift","device":"lit"}""", """My Lit, Lamps/Lamp of Lit {"field":"31","device":"lit"}""",
			"""My Plain/Shift {"field":"shift","device":"plain"}""", "Set up yourself/Parted stick state {}",
		], Lines(_Sticks, asked));
		Assert.Equal("Unlucky.", asked.DeviceEntries!["broken"].Failure);
		Assert.Equal("Lamp of Lit", CustomOffer.Find(asked, new() { ["device"] = "lit", ["field"] = "31" })?.Name);
		Assert.Equal("Lamp of Lit", DirectSources.EntryOf(asked, new() { ["device"] = "lit", ["field"] = "31" })?.Name);
		Assert.Null(DirectSources.EntryOf(asked, new() { ["device"] = "plain", ["field"] = "31" }));
	}

	/// <summary>Then it is up to the method which devices it knows.</summary>
	[Fact]
	public void WithoutAMaker_OnlyDevicesWithAnAnswerCount()
	{
		var kind = Kind("test.partedStickState");
		var schema = Asked(kind with { Schema = kind.Schema with { Properties = [..kind.Schema.Properties.Select(static setting => setting with { Vendor = null })] } });
		Assert.Equal(["lit", "other"], OfferedEntries.DevicesOf(schema, _Sticks.Devices));
		Assert.Equal(["lit: Lamp of Lit", "other: Lamp of Other"], OfferedEntries.Lists(schema, _Sticks.Devices).Select(static list => $"{list.Device}: {Assert.Single(list.Entries).Name}"));
		Assert.Contains("Parted stick state/Shift {\"field\":\"shift\"}", Lines(_Sticks, schema));
	}

	private static CustomKind With(CustomKind kind, Func<CustomSettingSchema, CustomSettingSchema> device) =>
		kind with { Schema = kind.Schema with { Properties = [..kind.Schema.Properties.Select(setting => setting.Name == "device" ? device(setting) : setting)] } };

	[Fact]
	public void OnlyTheProductsThatItNames_Count()
	{
		var kind = With(Kind("test.partedStickState"), static setting => setting with { Products = [1, 77] });
		Assert.Equal([1, 77], Assert.Single(Described(kind).Properties, static setting => setting.Name == "device").Products);
		var asked = Asked(kind);
		Assert.Equal(["plain"], OfferedEntries.DevicesOf(asked, _Sticks.Devices));
		// The others aren't even asked.
		Assert.Equal(["plain"], asked.DeviceEntries!.Keys);
		var device = kind.Schema.Properties.Single(static setting => setting.Name == "device");
		Assert.True(device.Takes(7, []));
		Assert.False(device.Takes(8, [1]));
		Assert.False(device.Takes(null, []));
	}

	/// <summary>It was asked and has nothing, so it doesn't stand there by itself as if it could do something.</summary>
	[Fact]
	public void AnEmptyAnswer_TakesTheTypeFromTheDevice()
	{
		var kind = Kind("test.partedStickState") with { Entries = null };
		Assert.Equal(["broken", "lit", "plain"], OfferedEntries.DevicesOf(Described(kind), _Sticks.Devices));
		// One that failed stays, or nobody would see why.
		Assert.Equal(["broken", "lit"], OfferedEntries.DevicesOf(Asked(kind), _Sticks.Devices));
	}

	/// <summary>The page knows the values by their places, so both have to list the same.</summary>
	[Fact]
	public void TheProgram_ListsWhatThePageDoes()
	{
		var kind = Kind("test.partedStickState");
		var inPackage = kind with { Schema = kind.Schema with { Package = "Demo.Sticks" } };
		var types = ProfileCompiler.CompileOffers(LoadedProfile.FromDocument(_Sticks), new Dictionary<string, int> { ["plain"] = 1, ["lit"] = 2, ["broken"] = 3, ["other"] = 4 }, CustomKinds.Create([inPackage]), ["demo.sticks"]);
		Assert.Equal(OfferedEntries.Lists(Asked(inPackage), _Sticks.Devices).Select(static list => (list.Device, list.Entries.Length)), types.Select(static type => (type.Device, type.Sources.Length)));
	}

	[Fact]
	public void TheDescription_IsWhatTheProfileHas()
	{
		var two = Device("Lit", 7, 2) with { Identities = Device("Lit", 7, 2).Identities!.Add("linux", Device("Lit", 7, 9).Identities!["windows"] with { LastSeen = DateTimeOffset.UnixEpoch }) };
		var described = OfferedEntries.Describe(ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("lit", two).Add("ignored", two with { Ignored = true }).Add("unknown", new()));
		var device = Assert.Single(described).Value;
		Assert.Equal(("Lit", 7, 31, null), (device.ProductName, device.Vendor, device.ButtonCount, device.AxisCount));
		Assert.Equal([9, 2], device.Products);
	}

	private static CustomSchema Described(CustomKind kind, List<Exception>? failures = null)
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(buffer))
		{
			CustomKinds.Create([kind]).WriteSchemas(writer, (_, exception) => (failures ?? throw exception).Add(exception));
		}

		using var json = JsonDocument.Parse(buffer.WrittenMemory);
		return Assert.Single(CustomKinds.ReadSchemas(json.RootElement)).Schema;
	}

	private static CustomKind Kind(string type) => CustomTypes.All.Find(type)!;

	private static string[] Lines(params CustomSchema[] schemas) =>
		[..CustomOffer.Of(schemas).Select(static offer => $"{offer.Group}/{offer.Text} {offer.Values.ToJsonString()}")];

	[Fact]
	public void EachValueOfAnEnum_IsOffered_InsteadOfTheType()
	{
		// The usual value isn't stored.
		Assert.Equal(["Lamp state/Shift 1 {}", """Lamp state/Virtual detents {"which":"virtualDetents"}"""], Lines(Described(Kind("test.lampState"))));
	}

	[Fact]
	public void AList_IsOffered_AndTheTypeBelowIt()
	{
		var offers = CustomOffer.Of([Described(Kind("test.shipState"))]);
		// The device isn't there, so that the form asks for it.
		Assert.Equal(
		[
			"""Flight/Gear down {"field":"gear","when":2}""", """Ship state/Landed {"field":"landed"}""", "Set up yourself/Ship state {}",
		], Lines(Described(Kind("test.shipState"))));
		Assert.Equal(("Locked.", "Flight · Locked."), (offers[0].About, offers[0].AboutInGroup));
	}

	[Fact]
	public void ADeviceByReference_IsLeftOutToo() => Assert.Equal(["""Part state/Shift {"number":1}""", "Set up yourself/Part state {}"], Lines(Described(Kind("test.partState"))));

	/// <summary>With one device there is nothing to choose.</summary>
	[Theory]
	[InlineData("""{ "left": {} }""", """{"field":"gear","when":2,"device":"left"}""")]
	[InlineData("""{ "left": {}, "right": {} }""", """{"field":"gear","when":2}""")]
	public void TheOnlyDevice_IsChosen(string devices, string expected)
	{
		var document = ProfileJson.Parse($$"""{ "formatVersion": 1, "id": "p", "name": "P", "devices": {{devices}} }""");
		Assert.Equal(expected, CustomOffer.Of([Described(Kind("test.shipState"))])[0].NewValues(document).ToJsonString());
	}

	[Fact]
	public void TheEntryOfAState_IsFoundByWhatMakesTheDifference()
	{
		var schema = Described(Kind("test.shipState"));
		Assert.Equal(["field", "when"], CustomOffer.SettingsOf(schema));
		Assert.Equal("Gear down", CustomOffer.Find(schema, new() { ["device"] = "left", ["field"] = "gear", ["when"] = 2 })?.Name);
		Assert.Null(CustomOffer.Find(schema, new() { ["field"] = "gear", ["when"] = 3 }));
		Assert.Null(CustomOffer.Find(schema, new() { ["field"] = "gear" }));
		Assert.Equal("Locked.", CustomOffer.Describe(schema, new() { ["field"] = "gear", ["when"] = 2 }));
	}

	/// <summary>The page gets it as it would be stored.</summary>
	[Fact]
	public void TheTestValue_OfAnOutput_IsInItsDescription()
	{
		var light = Kind("globals.statusColor");
		Assert.Null(light.Schema.TestJson);
		Assert.Equal("""{"red":"full","green":"full","blue":"full"}""", Described(light).TestJson);

		var failures = new List<Exception>();
		Assert.Null(Described(light with { TestValue = static () => throw new InvalidOperationException("Unlucky.") }, failures).TestJson);
		Assert.Equal("Unlucky.", Assert.Single(failures).Message);
	}

	[Fact]
	public void WithoutAnyName_ThereIsNoHeading()
	{
		var schema = Kind("test.shipState").Schema;
		// Nobody has run its code yet.
		Assert.Empty(schema.Entries);
		Assert.Equal(["/Ship state {}"], Lines(schema));
	}

	[Fact]
	public void AListThatFails_LeavesTheTypeAsItIs()
	{
		var failures = new List<Exception>();
		var broken = Kind("test.shipState") with { Entries = static () => throw new InvalidOperationException("Unlucky.") };
		Assert.Empty(Described(broken, failures).Entries);
		Assert.Equal("Unlucky.", Assert.Single(failures).Message);

		failures.Clear();
		var withDevice = Kind("test.shipState") with { Entries = static () => [new() { Entry = new() { Name = "Left", Values = [] }, Settings = new ShipState { Device = "Left stick", Field = "x" } }] };
		Assert.Empty(Described(withDevice, failures).Entries);
		Assert.Contains("can't set a device", Assert.Single(failures).Message, StringComparison.Ordinal);
	}
}
