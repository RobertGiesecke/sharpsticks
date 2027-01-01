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
