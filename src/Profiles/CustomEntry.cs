using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>What an extension offers by name, as the editor has it. See <see cref="OfferedEntry{T}"/>.</summary>
public sealed record CustomEntry
{
	public required string Name { get; init; }

	/// <summary>The heading above it. Null: the name of the type.</summary>
	public string? Group { get; init; }

	public string? Description { get; init; }

	/// <inheritdoc cref="OfferedEntry{T}.Subject"/>
	public string? Subject { get; init; }

	/// <inheritdoc cref="OfferedEntry{T}.ValueName"/>
	public string? ValueName { get; init; }

	/// <inheritdoc cref="OfferedEntry{T}.IsCombination"/>
	public bool IsCombination { get; init; }

	/// <inheritdoc cref="OfferedEntry{T}.Unit"/>
	public string? Unit { get; init; }

	/// <summary>What its number is like, if it is a value.</summary>
	public NumberFacts? Number { get; init; }

	/// <summary>What is stored for it. Settings that the user still has to give are missing.</summary>
	public required JsonObject Values { get; init; }

	internal void Write(Utf8JsonWriter writer)
	{
		writer.WriteStartObject();
		writer.WriteString("name", Name);
		CustomSchema.WriteOptional(writer, "group", Group);
		CustomSchema.WriteOptional(writer, "description", Description);
		CustomSchema.WriteOptional(writer, "subject", Subject);
		CustomSchema.WriteOptional(writer, "valueName", ValueName);
		if (IsCombination)
		{
			writer.WriteBoolean("combination", true);
		}

		CustomSchema.WriteOptional(writer, "unit", Unit);
		Number?.Write(writer);
		writer.WritePropertyName("values");
		Values.WriteTo(writer);
		writer.WriteEndObject();
	}

	internal static CustomEntry Read(JsonElement json) => new()
	{
		Name = json.GetProperty("name").GetString() ?? throw new JsonException("An entry needs a name."),
		Group = CustomSchema.Text(json, "group"),
		Description = CustomSchema.Text(json, "description"),
		Subject = CustomSchema.Text(json, "subject"),
		ValueName = CustomSchema.Text(json, "valueName"),
		IsCombination = json.TryGetProperty("combination", out var combination) && combination.ValueKind == JsonValueKind.True,
		Unit = CustomSchema.Text(json, "unit"),
		Number = NumberFacts.Read(json),
		Values = JsonObject.Create(json.GetProperty("values").Clone()) ?? throw new JsonException("An entry needs settings."),
	};
}

/// <summary>What a type offers for one device, see <see cref="OfferedForAttribute"/>.</summary>
/// <param name="Entries">The setting with the device isn't among their values.</param>
/// <param name="Failure">What its code threw. There are no entries then.</param>
internal sealed record DeviceEntries(ImmutableArray<CustomEntry> Entries, string? Failure);

/// <summary>One of <see cref="CustomKind.Entries"/>, with the settings as an object.</summary>
public sealed record CustomEntrySource
{
	/// <summary>With <see cref="CustomEntry.Values"/> empty.</summary>
	public required CustomEntry Entry { get; init; }

	public required object Settings { get; init; }
}

/// <summary>Used by generated code.</summary>
public static class CustomEntries
{
	/// <summary>Reads the property with <see cref="OfferedEntriesAttribute"/>.</summary>
	public static IEnumerable<CustomEntrySource> From<T>(IEnumerable<OfferedEntry<T>> entries) where T : class =>
		entries.Select(static entry => new CustomEntrySource
		{
			Settings = entry.Settings,
			Entry = new()
			{
				Name = entry.Name, Group = entry.Group, Description = entry.Description, Subject = entry.Subject, ValueName = entry.ValueName,
				IsCombination = entry.IsCombination, Unit = entry.Unit, Values = [],
			},
		});

	/// <summary>Works out what a type offers. Runs the user's code.</summary>
	/// <param name="kind">With its code.</param>
	/// <param name="schema">Its description so far.</param>
	/// <param name="failed">Gets what goes wrong. The type is offered without entries then.</param>
	internal static CustomSchema Describe(CustomKind kind, CustomSchema schema, Action<Exception> failed)
	{
		// The app passes on what the program with the code has said, without having the code.
		schema = schema with { OffersForDevice = schema.OffersForDevice || kind.EntriesFor is not null };
		if (kind.Usual is { } usual)
		{
			try
			{
				schema = schema with { Number = NumberFacts.Of(usual()) };
			}
			catch (Exception exception)
			{
				failed(exception);
			}
		}

		if (kind.IsNeeded is { } isNeeded)
		{
			try
			{
				schema = schema with { IsNeeded = isNeeded() };
			}
			catch (Exception exception)
			{
				failed(exception);
			}
		}

		if (kind is not { Entries: { } entries, Write: { } write })
		{
			return schema;
		}

		try
		{
			return schema with { Entries = [..entries().Select(entry => ToStored(schema, write, entry))] };
		}
		catch (Exception exception)
		{
			failed(exception);
			return schema;
		}
	}

	private static CustomEntry ToStored(CustomSchema schema, Action<object, CustomWriter> write, CustomEntrySource entry)
	{
		var writer = new CustomWriter(schema, NoProfile.Instance);
		write(entry.Settings, writer);
		// A device that was left empty. The form asks for it only if nothing is stored.
		foreach (var name in writer.Values.Where(static value => value.Value is null).Select(static value => value.Key).ToArray())
		{
			if (schema.Find(name) is { Required: true, Nullable: false })
			{
				writer.Values.Remove(name);
			}
		}

		var number = entry.Settings is IComputedValueSource value ? NumberFacts.Of(value) : null;
		return entry.Entry with { Values = writer.Values, Number = number, Unit = number?.Unit ?? entry.Entry.Unit };
	}

	/// <summary>Works out what a type offers for each of the devices that it takes. Runs the user's code.</summary>
	/// <param name="kind">With its code.</param>
	/// <param name="schema">Its description so far.</param>
	/// <param name="devices">By alias.</param>
	internal static CustomSchema DescribeFor(CustomKind kind, CustomSchema schema, ImmutableSortedDictionary<string, DeviceDescription> devices)
	{
		if (kind is not { EntriesFor: { } entries, Write: { } write } || OfferedEntries.DeviceOf(schema) is not { } setting)
		{
			return schema;
		}

		return schema with
		{
			DeviceEntries = devices.Where(device => setting.Takes(device.Value.Vendor, device.Value.Products))
				.ToImmutableSortedDictionary(static device => device.Key, device => Ask(device.Value), devices.KeyComparer),
		};

		DeviceEntries Ask(DeviceDescription device)
		{
			try
			{
				return new([..entries(device).Select(entry => ToStored(schema, write, entry))], null);
			}
			// It is somebody else's code. One device that it can't cope with must not take the others with it.
			catch (Exception exception)
			{
				return new([], exception.Message);
			}
		}
	}

	/// <summary>Writes what the types with <see cref="OfferedForAttribute"/> offer for these devices. Runs the user's code.</summary>
	/// <param name="writer">Gets an array with one object for each of those types.</param>
	/// <param name="kinds">With their code.</param>
	/// <param name="devices">By alias.</param>
	public static void WriteFor(Utf8JsonWriter writer, CustomKinds kinds, ImmutableSortedDictionary<string, DeviceDescription> devices)
	{
		writer.WriteStartArray();
		foreach (var kind in kinds.Where(static kind => kind.EntriesFor is not null))
		{
			var schema = DescribeFor(kind, kind.Schema with { OffersForDevice = true }, devices);
			writer.WriteStartObject();
			writer.WriteString("type", schema.Type);
			CustomSchema.WriteOptional(writer, "package", schema.Package);
			writer.WriteStartObject("devices");
			foreach (var (alias, offered) in schema.DeviceEntries ?? ImmutableSortedDictionary<string, DeviceEntries>.Empty)
			{
				writer.WriteStartObject(alias);
				CustomSchema.WriteOptional(writer, "failure", offered.Failure);
				writer.WriteStartArray("entries");
				foreach (var entry in offered.Entries)
				{
					entry.Write(writer);
				}

				writer.WriteEndArray();
				writer.WriteEndObject();
			}

			writer.WriteEndObject();
			writer.WriteEndObject();
		}

		writer.WriteEndArray();
	}

	/// <summary>The same types with what <see cref="WriteFor"/> has written. A type that isn't in it keeps what it had.</summary>
	internal static CustomKinds WithDevices(CustomKinds kinds, JsonElement answer)
	{
		var types = answer.EnumerateArray().ToDictionary(static type => (type.GetProperty("type").GetString(), CustomSchema.Text(type, "package")?.ToLowerInvariant()), static type => type.GetProperty("devices"));
		return CustomKinds.FromSchemas(kinds.Select(kind => !types.TryGetValue((kind.Schema.Type, kind.Schema.Package?.ToLowerInvariant()), out var devices) ? kind.Schema : kind.Schema with
		{
			DeviceEntries = devices.EnumerateObject().ToImmutableSortedDictionary(static device => device.Name,
				static device => new DeviceEntries([..device.Value.GetProperty("entries").EnumerateArray().Select(CustomEntry.Read)], CustomSchema.Text(device.Value, "failure")), ProfileIds.Comparer),
		}));
	}

	/// <summary>The same types with what the others knew about single devices. For the time until the new ones have been asked.</summary>
	internal static CustomKinds WithDevicesOf(CustomKinds kinds, CustomKinds before) =>
		!kinds.Any(kind => kind.Schema is { OffersForDevice: true, DeviceEntries: null } schema && before.Find(schema.Type, schema.Package)?.Schema.DeviceEntries is not null) ? kinds
			: CustomKinds.FromSchemas(kinds.Select(kind => kind.Schema is { OffersForDevice: true, DeviceEntries: null } schema
				? schema with { DeviceEntries = before.Find(schema.Type, schema.Package)?.Schema.DeviceEntries } : kind.Schema));

	/// <summary>Works out what an output shows as a test. Runs the user's code.</summary>
	/// <param name="kind">With its code.</param>
	/// <param name="schema">Its description so far.</param>
	/// <param name="failed">Gets what goes wrong. The output can only be tested with a rule then.</param>
	internal static CustomSchema DescribeTest(CustomKind kind, CustomSchema schema, Action<Exception> failed)
	{
		if (kind is not { TestValue: { } test, WriteShown: { } write })
		{
			return schema;
		}

		try
		{
			return schema with { TestJson = write(test(), new(schema, NoProfile.Instance))?.ToJsonString() };
		}
		catch (Exception exception)
		{
			failed(exception);
			return schema;
		}
	}

	/// <summary>Nothing of a profile can be in the settings, because they are the same for all of them.</summary>
	private sealed class NoProfile : ICustomValueTarget
	{
		public static readonly NoProfile Instance = new();

		public JsonNode? Modifier(IAxisModifier modifier) => throw Refuse();
		public JsonNode? MacroAction(IMacroAction action) => throw Refuse();
		public JsonNode? AxisSource(IAxisSource source) => throw Refuse();
		public JsonNode? ButtonSource(IButtonSource source) => throw Refuse();
		public JsonNode? ButtonTarget(ButtonTarget target) => throw Refuse();
		/// <summary>An entry has to leave a required device empty, and 0 is what an empty one is. The editor asks for it, or fills in each that will do.</summary>
		public string? InputDevice(int deviceId) => deviceId == 0 ? null : throw Refuse();
		public string InputDeviceByName(string productName) => throw Refuse();
		public string OutputDevice(uint deviceId) => throw Refuse();
		public string OutputDeviceById(string id) => throw Refuse();
		public string Layer(string name) => throw Refuse();

		/// <summary>Whoever picks the entry gets the default of the PC.</summary>
		public string? Connection(Connection connection) => null;

		private static NotSupportedException Refuse() => new("An entry can't set a device, a mode, an input, an output or a modifier. Those are different in each profile.");
	}
}
