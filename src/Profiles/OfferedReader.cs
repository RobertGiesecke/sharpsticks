using System.Collections.Frozen;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>What an extension offers by name and what can be read without anything from the user, for the list with the values of now.</summary>
public static class OfferedEntries
{
	/// <summary>The setting whose values are each offered by themselves, see <see cref="OfferEachValueAttribute"/>.</summary>
	public static CustomSettingSchema? EachOf(CustomSchema schema) => schema.Properties.OrEmpty().FirstOrDefault(static setting => setting.OffersEach && !setting.Options.IsDefaultOrEmpty);

	/// <summary>Everything that the type offers. What comes from <see cref="EachOf"/> is named by its value.</summary>
	public static ImmutableArray<CustomEntry> Of(CustomSchema schema) => EachOf(schema) is { } each
		? [..each.Options.Select(option => new CustomEntry { Name = option, Values = new() { [each.Name] = option } })]
		: schema.Entries.OrEmpty();

	/// <summary>
	/// Everything that the type offers for a device: what it offers for each of its maker, and what it has said about this one. The
	/// values are still without the device.
	/// </summary>
	/// <param name="schema">The type.</param>
	/// <param name="device">Its alias. Null for a type that asks none.</param>
	public static ImmutableArray<CustomEntry> Of(CustomSchema schema, string? device) => device is null || DeviceOf(schema) is not { } setting ? Of(schema)
		: [..setting.Vendor is null ? [] : Of(schema), ..schema.DeviceEntries?.GetValueOrDefault(device)?.Entries ?? []];

	/// <summary>Whether the code of the type offers anything.</summary>
	internal static bool HasAny(CustomKind kind) => kind.Entries is not null || kind.EntriesFor is not null || EachOf(kind.Schema) is not null;

	/// <summary>The device that the type asks, if it says which ones will do. Without that, nobody knows whom to ask.</summary>
	public static CustomSettingSchema? DeviceOf(CustomSchema schema) =>
		schema.Properties.OrEmpty().FirstOrDefault(setting => setting is { Value: CustomValueKinds.InputDevice, Required: true, List: false } && (setting.Vendor is not null || schema.OffersForDevice));

	/// <summary>The devices of the profile that the type has something for, by alias.</summary>
	public static IEnumerable<string> DevicesOf(CustomSchema schema, ImmutableSortedDictionary<string, DeviceDto>? devices) => DeviceOf(schema) is not { } setting ? []
		: DevicesFor(devices, setting).Where(device => setting.Vendor is not null || schema.DeviceEntries?.GetValueOrDefault(device) is { Entries.IsEmpty: false });

	/// <summary>What a profile knows of its devices, as the code of an extension gets it. In it is what the file has, and nothing of what is connected.</summary>
	/// <param name="devices">See <see cref="DevicesFor"/>.</param>
	internal static ImmutableSortedDictionary<string, DeviceDescription> Describe(ImmutableSortedDictionary<string, DeviceDto>? devices) =>
		(devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty).Where(static device => device.Value is { Ignored: false, Identities.Count: > 0 })
		.ToImmutableSortedDictionary(static device => device.Key, static device => Describe(device.Value), ProfileIds.Comparer);

	private static DeviceDescription Describe(DeviceDto device)
	{
		// The PC that it was set up on last says most about it.
		var identities = device.Identities!.Values.OrderByDescending(static identity => identity.LastSeen).ToArray();
		(int Vendor, int Product)[] numbers = [..identities.Select(static identity => identity.ProductGuid is { } product && ProductGuidEncoder.TryDecode(product, out var vendor, out var number) ? ((int)vendor, (int)number) : default((int, int)?)).OfType<(int, int)>()];
		return new()
		{
			ProductName = identities[0].ProductName,
			Vendor = numbers is [var (vendor, _), ..] ? vendor : null,
			Products = [..numbers.Where(number => number.Vendor == numbers[0].Vendor).Select(static number => number.Product).Distinct()],
			AxisCount = identities.Select(static identity => identity.Axes?.OrEmpty().Length).FirstOrDefault(static count => count is not null),
			ButtonCount = identities.Select(static identity => identity.ButtonCount).FirstOrDefault(static count => count is not null),
			HatCount = identities.Select(static identity => identity.HatCount).FirstOrDefault(static count => count is not null),
		};
	}

	/// <summary>The devices that will do for a setting, by alias.</summary>
	/// <param name="devices">As they are in effect, see <see cref="LoadedProfile.Devices"/>: the document of a profile can have only what differs from its library.</param>
	/// <param name="setting">The setting.</param>
	public static IEnumerable<string> DevicesFor(ImmutableSortedDictionary<string, DeviceDto>? devices, CustomSettingSchema setting) => (devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
		.Where(device => !device.Value.Ignored && (setting.Vendor is not { } vendor || IsFrom(device.Value, vendor))).Select(static device => device.Key);

	private static bool IsFrom(DeviceDto device, int vendor) => device.Identities?.Values
		.Any(identity => identity.ProductGuid is { } product && ProductGuidEncoder.TryDecode(product, out var maker, out _) && maker == vendor) == true;

	/// <summary>What the type has whose value can be read: once, or once for each device that will do.</summary>
	/// <param name="schema">The type.</param>
	/// <param name="devices">See <see cref="DevicesFor"/>.</param>
	public static ImmutableArray<OfferedList> Lists(CustomSchema schema, ImmutableSortedDictionary<string, DeviceDto>? devices)
	{
		if (schema.Category != CustomCategories.Source)
		{
			return [];
		}

		ImmutableArray<OfferedList> lists = DeviceOf(schema) is not { } setting ? [new(schema, null, Of(schema))]
			: [..DevicesOf(schema, devices).Select(device => new OfferedList(schema, device, [..Of(schema, device).Select(entry => On(entry, setting, device))]))];
		return lists.RemoveAll(list => !list.Entries.Any(entry => IsReadable(schema, entry)));
	}

	private static CustomEntry On(CustomEntry entry, CustomSettingSchema setting, string device)
	{
		var values = (JsonObject)entry.Values.DeepClone();
		values[setting.Name] = device;
		return entry with { Values = values };
	}

	/// <summary>False if the user still has to choose something, such as a device. A connection has a default.</summary>
	public static bool IsReadable(CustomSchema schema, CustomEntry entry) => schema.Properties.OrEmpty().All(setting =>
		!setting.Required || setting.Nullable || setting.Value == CustomValueKinds.Connection || entry.Values.ContainsKey(setting.Name));

	/// <summary>What the number of a value with these settings is like. Null if it is no value, or if nobody has asked the extension yet.</summary>
	public static NumberFacts? NumberOf(CustomSchema schema, JsonObject settings) =>
		schema.Output != CustomOutputs.Value ? null : DirectSources.EntryOf(schema, settings)?.Number ?? schema.Number;

	internal static bool IsOf(CustomSchema schema, string package) => schema.Package is { } own && ProfileIds.Comparer.Equals(own, package);
}

/// <summary>The entries of a type, for one device if it asks one.</summary>
/// <param name="Device">Its alias, which the entries have among their values. Null for a type without one.</param>
/// <param name="Entries">In the order of <see cref="OfferedEntries.Of(CustomSchema, string?)"/>.</param>
public sealed record OfferedList(CustomSchema Schema, string? Device, ImmutableArray<CustomEntry> Entries);

/// <summary>What the code of an extension has made of one of its entries.</summary>
/// <param name="Source">An <see cref="IComputedAxisSource"/>, an <see cref="IComputedValueSource"/> or an <see cref="IComputedButtonSource"/>. Null if there is none.</param>
/// <param name="WhyNot">Why there is none.</param>
internal readonly record struct OfferedSource(object? Source, string? WhyNot);

/// <summary>All entries of a type, in their order.</summary>
/// <param name="Device">See <see cref="OfferedList.Device"/>.</param>
internal sealed record OfferedType(string Type, string Package, ImmutableArray<OfferedSource> Sources, string? Device = null);

/// <summary>What one of the entries says at the moment.</summary>
internal enum OfferedState : byte
{
	NoData,
	Off,
	On,

	/// <summary>A number with the unit of the entry, see <see cref="IComputedValueSource"/>.</summary>
	Number,

	/// <summary>The value of an axis whose number nobody knows.</summary>
	Share,
}

/// <summary>
/// Reads everything that extensions offer, whether or not the profile uses it. For as long as somebody looks at the list, and
/// not on the thread of the profile. It has runtime objects of its own, which share the connections with those of the profile.
/// </summary>
internal sealed class OfferedReader : IRuntimeContext<JoystickDevice>, IDisposable
{
	private readonly record struct Entry(IRuntimeAxisSource? Axis, IRuntimeValueSource? Value, IRuntimeButtonSource? Button, IOutsideRuntimeSource? Outside, string? WhyNot);

	private readonly OpenConnections _Connections = new();
	private readonly EventWaitHandle _Changed = new AutoResetEvent(false);
	private readonly OutsideSignal _Signal;
	private readonly InputFrame _Frame = new([], [], [], [], []);
	private readonly ImmutableArray<Entry> _Entries;
	private readonly ImmutableArray<(object Part, IReportsProblem Reporter)> _Reporters;

	// With as many as a byte can count. Whatever comes after that is not said.
	private readonly List<(string Text, bool IsFault)> _Texts = [];

	public OfferedReader(ImmutableArray<OfferedType> types, ITimeSource time)
	{
		(TimeSource, _Signal) = (time, new(_Changed));
		Layout = [..types.Select(static type => new LiveOffers(type.Type, type.Package, type.Sources.Length, type.Device))];
		_Entries = [..types.SelectMany(static type => type.Sources).Select(Open)];
		_Reporters = _Connections.Reporters;
	}

	/// <summary>What <see cref="Write"/> writes, and in which order.</summary>
	public ImmutableArray<LiveOffers> Layout { get; }

	private Entry Open(OfferedSource source)
	{
		try
		{
			object? made = source.Source switch
			{
				IComputedAxisSource axis => axis.CreateRuntimeSource<JoystickDevice>(this),
				IComputedValueSource value => value.CreateRuntimeSource<JoystickDevice>(this),
				IComputedButtonSource button => button.CreateRuntimeSource<JoystickDevice>(this),
				_ => null,
			};
			return new(made as IRuntimeAxisSource, made as IRuntimeValueSource, made as IRuntimeButtonSource, made as IOutsideRuntimeSource, source.WhyNot);
		}
		// It is somebody else's code. One entry that doesn't work must not take the others with it.
		catch (Exception exception)
		{
			return new(null, null, null, null, exception.Message);
		}
	}

	/// <summary>Writes what everything says now. Makes no garbage as long as the texts stay the same.</summary>
	public void Write(LiveMessageWriter writer, LiveLayout layout)
	{
		_Texts.Clear();
		string? ofConnection = null;
		var isFault = true;
		foreach (var (_, reporter) in _Reporters)
		{
			if (ProblemOf(reporter) is { } problem)
			{
				(ofConnection, isFault) = problem;
				break;
			}
		}

		writer.BeginOffers(layout);
		foreach (var entry in _Entries)
		{
			var (state, number) = Read(entry, out var failure);
			if (state != OfferedState.NoData)
			{
				writer.AddOffer(state, number, 0);
				continue;
			}

			var text = failure is not null ? (failure, true)
				: entry.Outside is { } outside && ProblemOf(outside) is { } own ? own
				: ofConnection is not null ? (ofConnection, isFault) : default((string Text, bool IsFault)?);
			writer.AddOffer(state, 0.0, text is { } said ? NumberOf(said) : 0);
		}

		writer.EndOffers(_Texts);
	}

	private (OfferedState State, double Number) Read(in Entry entry, out string? failure)
	{
		failure = entry.WhyNot;
		try
		{
			if (failure is not null || entry.Outside is { IsAvailable: false } || entry is { Axis: null, Value: null, Button: null })
			{
				return default;
			}

			if (entry.Button is { } button)
			{
				return (button.IsPressed(_Frame) ? OfferedState.On : OfferedState.Off, 0.0);
			}

			if (entry.Value is { } measured)
			{
				var now = measured.GetValue(_Frame);
				return double.IsFinite(now) ? (OfferedState.Number, now) : default;
			}

			var value = entry.Axis!.GetValue(_Frame);
			var (state, number) = entry.Axis is IReportsNumber { Number: { } reported } ? (OfferedState.Number, reported) : (OfferedState.Share, value);
			return double.IsFinite(number) ? (state, number) : default;
		}
		catch (Exception exception)
		{
			failure = exception.Message;
			return default;
		}
	}

	private static (string Text, bool IsFault)? ProblemOf(IReportsProblem reporter)
	{
		try
		{
			return reporter.Problem is { } text && !string.IsNullOrWhiteSpace(text) ? (text, reporter.IsFault) : null;
		}
		catch (Exception exception)
		{
			return (exception.Message, true);
		}
	}

	/// <returns>From 1 on. 0 if there are too many.</returns>
	private int NumberOf((string Text, bool IsFault) text)
	{
		for (var index = 0; index < _Texts.Count; index++)
		{
			if (_Texts[index].IsFault == text.IsFault && _Texts[index].Text == text.Text)
			{
				return index + 1;
			}
		}

		if (_Texts.Count == byte.MaxValue)
		{
			return 0;
		}

		_Texts.Add(text);
		return _Texts.Count;
	}

	public void Dispose()
	{
		foreach (var entry in _Entries)
		{
			try
			{
				entry.Outside?.Dispose();
			}
			// The others still have to be closed, and nobody can do anything about this one.
			catch (Exception exception)
			{
				Console.Error.WriteLine($"An entry of an extension can't be closed: {exception.Message}");
			}
		}

		try
		{
			_Connections.Dispose();
		}
		catch (Exception exception)
		{
			Console.Error.WriteLine($"A connection of an extension can't be closed: {exception.Message}");
		}

		_Changed.Dispose();
	}

	public ITimeSource TimeSource { get; }
	OutsideSignal IRuntimeContext.OutsideSignal => _Signal;
	TClient IRuntimeContext.Open<TClient>(Connection<TClient> connection) => _Connections.Open(connection);

	FrozenDictionary<int, int> IRuntimeContext.DeviceIndexesById => FrozenDictionary<int, int>.Empty;
	FrozenDictionary<int, JoystickDevice> IRuntimeContext<JoystickDevice>.DevicesById => FrozenDictionary<int, JoystickDevice>.Empty;
	ImmutableArray<JoystickDevice> IRuntimeContext<JoystickDevice>.Devices => [];
	IInputSynthesizer? IRuntimeContext.InputSynthesizer => null;
	OutputButtonStateIndex? IRuntimeContext.TryGetOutputStateIndex(OutputButtonBinding binding) => null;
	AxisSourceSlot IRuntimeContext.RegisterAxisSource(IAxisSource source) => throw OnlyInProfiles();
	ValueSourceSlot IRuntimeContext.RegisterValueSource(IComputedValueSource source) => throw OnlyInProfiles();
	ButtonSourceSlot IRuntimeContext.RegisterButtonSource(IButtonSource source) => throw OnlyInProfiles();
	int IRuntimeContext.ResolveLayer(LayerReference layer) => throw OnlyInProfiles();

	void IRuntimeContext.ActivateLayer(int layerId)
	{
	}

	void IRuntimeContext.DeactivateLayer(int layerId)
	{
	}

	void IRuntimeContext.CycleLayers(ReadOnlySpan<int> layerIds)
	{
	}

	private static NotSupportedException OnlyInProfiles() => new("It reads other inputs, so it only has a value in a profile.");
}
