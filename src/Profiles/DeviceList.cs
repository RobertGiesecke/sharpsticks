using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>An input device that is connected right now. The fields of <see cref="DeviceIdentityDto"/> and two more.</summary>
public sealed record ConnectedDevice
{
	public required string ProductName { get; init; }

	public string? InstanceName { get; init; }
	public Guid? ProductGuid { get; init; }
	public Guid? InstanceGuid { get; init; }

	/// <summary>The instance id it had before the system's backend made them as it does now. A profile saved back then has it.</summary>
	public Guid? FormerInstanceGuid { get; init; }
	public ImmutableArray<Axis>? Axes { get; init; }

	/// <summary>What they are, by the key of <see cref="DeviceDto.Axes"/>, where the system knows it: "Left trigger". Null for none.</summary>
	public ImmutableSortedDictionary<string, string>? AxisNames { get; init; }
	public int? ButtonCount { get; init; }

	/// <summary>Null when whoever made the list didn't look.</summary>
	public int? HatCount { get; init; }
	public string? EventPath { get; init; }

	/// <summary>The place in the system's own order. It can change with every plug.</summary>
	public int Number { get; init; }

	/// <summary>The input side of a vJoy or uinput device. Nobody wants to assign that by accident.</summary>
	public bool VirtualOutput { get; init; }

	/// <summary>What the profile keeps of the device.</summary>
	public DeviceIdentityDto ToIdentity(DateTimeOffset seen) => new()
	{
		ProductName = ProductName,
		InstanceName = InstanceName,
		ProductGuid = ProductGuid,
		InstanceGuid = InstanceGuid,
		Axes = Axes,
		ButtonCount = ButtonCount,
		HatCount = HatCount,
		EventPath = EventPath,
		LastSeen = seen,
	};
}

public enum OutputSlotStatus
{
	/// <summary>Not asked, or the driver didn't say.</summary>
	Unknown,
	Free,

	/// <summary>Used by the profile that SharpSticks runs.</summary>
	Own,

	/// <summary>Used by another program.</summary>
	Busy,

	/// <summary>A profile uses it, but it is not set up.</summary>
	Missing,
}

/// <summary>A virtual device that is set up on this PC, or that a profile expects.</summary>
public sealed record OutputSlot
{
	public required uint DeviceId { get; init; }

	/// <summary>The id in the profile's outputs. Only in the answer to an editor.</summary>
	public string? Output { get; init; }

	public OutputSlotStatus Status { get; init; }
	public ImmutableArray<Axis>? Axes { get; init; }
	public int? ButtonCount { get; init; }

	/// <summary>Those that a profile can push.</summary>
	public int? HatCount { get; init; }

	/// <summary>Those that only have four directions, which a profile can't push. Null for none.</summary>
	public int? FourWayHatCount { get; init; }
}

/// <summary>What is connected to this PC. A short-lived process reads it and prints it as JSON.</summary>
public sealed record DeviceList
{
	/// <summary>A key of <see cref="DeviceDto.Identities"/>.</summary>
	public required string System { get; init; }

	public ImmutableArray<ConnectedDevice>? Devices { get; init; }
	public ImmutableArray<OutputSlot>? Outputs { get; init; }

	/// <param name="statusOf">Asks the driver about a slot. Null leaves every status unknown.</param>
	public static DeviceList From(
		string system,
		ImmutableArray<AvailableInputDevice> inputs,
		ImmutableArray<AvailableOutputDevice> outputs,
		Func<uint, OutputSlotStatus>? statusOf) => new()
	{
		System = system,
		Devices =
		[
			..inputs.OrEmpty().Select(static (device, index) => new ConnectedDevice
			{
				ProductName = device.ProductName,
				InstanceName = device.InstanceName is { Length: > 0 } instanceName && instanceName != device.ProductName ? instanceName : null,
				EventPath = device.EventPath,
				ProductGuid = NullIfEmpty(device.ProductGuid),
				InstanceGuid = NullIfEmpty(device.InstanceGuid),
				FormerInstanceGuid = NullIfEmpty(device.FormerInstanceGuid),
				Axes = device.Axes.OrEmpty(),
				AxisNames = device.AxisNames?.Where(named => device.Axes.OrEmpty().Contains(named.Key))
					.ToImmutableSortedDictionary(static named => JsonNamingPolicy.CamelCase.ConvertName(named.Key.ToString()), static named => named.Value),
				ButtonCount = (int)device.ButtonCount,
				HatCount = (int)device.HatCount,
				Number = index,
				VirtualOutput = VirtualOutputProducts.IsVirtualOutput(device.ProductGuid),
			}),
		],
		Outputs =
		[
			..outputs.OrEmpty().Select(slot => new OutputSlot
			{
				DeviceId = slot.DeviceId,
				Status = statusOf?.Invoke(slot.DeviceId) ?? OutputSlotStatus.Unknown,
				Axes = slot.Axes.OrEmpty(),
				ButtonCount = (int)slot.ButtonCount,
				HatCount = (int)slot.HatCount,
				FourWayHatCount = slot.FourWayHatCount == 0 ? null : (int)slot.FourWayHatCount,
			}),
		],
	};

	/// <summary>Marks the slots that the running profile holds.</summary>
	public DeviceList WithOwn(IReadOnlySet<uint> own) => own.Count == 0
		? this
		: this with
		{
			Outputs =
			[
				..Outputs.OrEmpty().Select(slot => own.Contains(slot.DeviceId) ? slot with { Status = OutputSlotStatus.Own } : slot),
			],
		};

	/// <exception cref="JsonException">The text is something else.</exception>
	public static DeviceList Parse(string json) =>
		JsonSerializer.Deserialize(json, DeviceListJsonContext.Default.DeviceList)
		?? throw new JsonException("The list of devices is empty.");

	public string ToJson() => JsonSerializer.Serialize(this, DeviceListJsonContext.Default.DeviceList);

	private static Guid? NullIfEmpty(Guid guid) => guid == Guid.Empty ? null : guid;
}

public enum DeviceMatchKind
{
	/// <summary>The very device that was assigned.</summary>
	Exact,

	/// <summary>The same model. Its instance id is another one or was never known.</summary>
	Product,
	Missing,
}

/// <summary>What a device was found by. Its product is compared every time: by its id, or by its name where neither side has an id.</summary>
public enum DeviceMatchBy
{
	/// <summary>The instance id, and the product.</summary>
	Instance,

	/// <summary>The instance id that the device had formerly, see <see cref="ConnectedDevice.FormerInstanceGuid"/>, and the product.</summary>
	FormerInstance,

	/// <summary>The product alone.</summary>
	Product,
}

/// <summary>A device of the profile, a connected device, or both if they belong together.</summary>
public sealed record DeviceMatch
{
	/// <summary>Null for a connected device that the profile doesn't use.</summary>
	public string? Alias { get; init; }

	/// <summary>Null without an alias, and as long as nobody knows what is connected.</summary>
	public DeviceMatchKind? Match { get; init; }

	/// <summary>Null for a device that wasn't found.</summary>
	public DeviceMatchBy? By { get; init; }

	/// <summary>How many connected devices are of the product. Null where nothing was looked for.</summary>
	public int? OfProduct { get; init; }

	/// <summary>How many connected devices fit by what it was found by. The ones that were found by their instance id don't fit another device by their product.</summary>
	public int? Fitting { get; init; }

	/// <summary>How many devices of the profile look for the same product and were not found by an instance id, this one included.</summary>
	public int? Seeking { get; init; }

	/// <summary>
	/// Another connected device fits just as well, or another alias. Without <see cref="Current"/>, the profile only has the
	/// name of the device, and a start gives it none of them.
	/// </summary>
	public bool Ambiguous { get; init; }

	/// <summary>The name that fits more than one connected device. Only where <see cref="Ambiguous"/> comes without <see cref="Current"/>.</summary>
	[JsonIgnore]
	public string? SoughtName { get; init; }

	public ConnectedDevice? Current { get; init; }

	/// <summary>Only without an alias: the profile ignores this device, and calls it this.</summary>
	public string? Ignored { get; init; }

	/// <summary>Only without an alias: the id of the device in the library, from which it can be added to the profile.</summary>
	public string? Library { get; init; }

	/// <summary>What the library, or the entry of an ignored device, calls it.</summary>
	public string? Name { get; init; }

	/// <summary>
	/// The same, and says of the connected devices that the profile doesn't use which ones it ignores and which ones the
	/// library knows. The profile's own devices come first, as at a start: the runtime knows nothing of the others.
	/// </summary>
	public static ImmutableArray<DeviceMatch> Find(LoadedProfile profile, DeviceList? list) => Tell(Find(profile.Devices, list), profile, list);

	/// <param name="matches">From <see cref="Find(IReadOnlyDictionary{string, DeviceDto}, DeviceList?)"/>.</param>
	/// <param name="profile">Says what is ignored, and what the library has.</param>
	internal static ImmutableArray<DeviceMatch> Tell(ImmutableArray<DeviceMatch> matches, LoadedProfile profile, DeviceList? list)
	{
		if (list is null || profile is { Ignored.IsEmpty: true, Offered.IsEmpty: true })
		{
			return matches;
		}

		matches = Tell(matches, profile.Ignored, list.System, static (match, alias, name) => match with { Ignored = alias, Name = name });
		return Tell(matches, profile.Offered, list.System, static (match, alias, name) => match with { Library = alias, Name = name });
	}

	private static ImmutableArray<DeviceMatch> Tell(ImmutableArray<DeviceMatch> matches, ImmutableSortedDictionary<string, DeviceDto> devices, string system,
		Func<DeviceMatch, string, string?, DeviceMatch> tell)
	{
		int[] free = [..Enumerable.Range(0, matches.Length).Where(index => matches[index] is { Alias: null, Ignored: null, Current: not null })];
		var ids = DeviceMatching.AssignIds(devices, system);
		if (free.Length == 0 || ids.IsEmpty)
		{
			return matches;
		}

		InputDeviceIdentity[] found = [..free.Select(index => IdentityOf(matches[index].Current!))];
		var foundIds = new int[found.Length];
		DeclaredInputDevices.AssignDeviceIds(DeviceMatching.Declare(devices, ids, system).AsSpan(), found, foundIds);
		var result = matches.ToBuilder();
		foreach (var (alias, id) in ids)
		{
			if (Array.IndexOf(foundIds, id) is >= 0 and var index)
			{
				result[free[index]] = tell(matches[free[index]], alias, devices[alias].Name);
			}
		}

		return result.ToImmutable();
	}

	/// <summary>
	/// Every device of the profile, then every connected device that none of them is. Pairs them
	/// as the runtime does when a profile starts.
	/// </summary>
	public static ImmutableArray<DeviceMatch> Find(IReadOnlyDictionary<string, DeviceDto> devices, DeviceList? list)
	{
		if (list is null)
		{
			return [..devices.Keys.Select(static alias => new DeviceMatch { Alias = alias })];
		}

		var connected = list.Devices.OrEmpty();
		var ids = DeviceMatching.AssignIds(devices, list.System);
		var wanted = DeviceMatching.Declare(devices, ids, list.System);
		InputDeviceIdentity[] found = [..connected.Select(IdentityOf)];
		var foundIds = new int[found.Length];
		DeclaredInputDevices.AssignDeviceIds(wanted.AsSpan(), found, foundIds);

		// The devices without a declaration got free ids, which can't be mistaken for declared ones.
		var taken = wanted.Select(declared => (declared, Index: Array.IndexOf(foundIds, declared.DeviceId))).ToArray();
		var exact = taken
			.Where(pair => pair.Index >= 0 && IsSameInstance(found[pair.Index], pair.declared.Identity))
			.Select(static pair => pair.Index)
			.ToHashSet();

		var result = ImmutableArray.CreateBuilder<DeviceMatch>();
		foreach (var alias in devices.Keys)
		{
			var pair = ids.TryGetValue(alias, out var id) ? taken.First(pair => pair.declared.DeviceId == id) : (default, Index: -1);
			if (pair.Index < 0 && ids.ContainsKey(alias) && DeclaredInputDevices.FindByName(found, pair.declared.Identity) is (> 0 and var named, _))
			{
				// It has only a name. Either that fits more than one, or the only one with it is another device of the profile.
				var name = pair.declared.Identity;
				var others = taken.Count(other => other.Index < 0 && IsSameProduct(other.declared.Identity, name));
				var isUnclear = Enumerable.Range(0, found.Length).Any(index => found[index].ProductName == name.ProductName && taken.All(other => other.Index != index));
				result.Add(new()
				{
					Alias = alias,
					Match = DeviceMatchKind.Missing,
					OfProduct = named,
					Fitting = isUnclear ? named : null,
					Seeking = isUnclear ? others : null,
					Ambiguous = isUnclear,
					SoughtName = isUnclear ? name.ProductName : null,
				});
				continue;
			}

			if (pair.Index < 0)
			{
				result.Add(new()
				{
					Alias = alias,
					Match = DeviceMatchKind.Missing,
					OfProduct = pair.declared is { } sought && ids.ContainsKey(alias) ? found.Count(other => IsSameProduct(other, sought.Identity)) : null,
				});
				continue;
			}

			var identity = pair.declared.Identity;
			var isExact = exact.Contains(pair.Index);
			// Only one device left for only one alias is no guess.
			var fitting = isExact
				? found.Count(other => IsSameInstance(other, identity))
				: found.Where((other, index) => !exact.Contains(index) && Fits(other, identity)).Count();
			var seeking = taken.Count(other => !exact.Contains(other.Index) && IsSameProduct(other.declared.Identity, identity));
			result.Add(new()
			{
				Alias = alias,
				Match = isExact ? DeviceMatchKind.Exact : DeviceMatchKind.Product,
				By = !isExact ? DeviceMatchBy.Product
					: found[pair.Index].InstanceGuid == identity.InstanceGuid ? DeviceMatchBy.Instance
					: DeviceMatchBy.FormerInstance,
				OfProduct = found.Count(other => Fits(other, identity)),
				Fitting = fitting,
				Seeking = seeking,
				Current = connected[pair.Index],
				Ambiguous = fitting > 1 || !isExact && seeking > 1,
			});
		}

		// A device that only has a name was found by it, so it was the only one. Otherwise the product says it.
		bool Fits(in InputDeviceIdentity other, in InputDeviceIdentity wanted)
		{
			var product = wanted;
			return IsSameProduct(other, wanted) || wanted.ProductGuid == Guid.Empty && other.ProductName == wanted.ProductName && !found.Any(any => IsSameProduct(any, product));
		}

		for (var index = 0; index < found.Length; index++)
		{
			if (!taken.Any(pair => pair.Index == index))
			{
				result.Add(new() { Current = connected[index] });
			}
		}

		return result.ToImmutable();
	}

	private static InputDeviceIdentity IdentityOf(ConnectedDevice device) => new()
	{
		ProductName = device.ProductName,
		ProductGuid = device.ProductGuid ?? Guid.Empty,
		InstanceGuid = device.InstanceGuid ?? Guid.Empty,
		FormerInstanceGuid = device.FormerInstanceGuid ?? Guid.Empty,
	};

	private static bool IsSameInstance(in InputDeviceIdentity connected, in InputDeviceIdentity saved) =>
		connected.IsInstance(saved.InstanceGuid) && IsSameProduct(connected, saved);

	// As DeclaredInputDevices compares them.
	private static bool IsSameProduct(in InputDeviceIdentity a, in InputDeviceIdentity b) =>
		a.ProductGuid == b.ProductGuid && (a.ProductGuid != Guid.Empty || a.ProductName == b.ProductName);
}

/// <summary>Finds out what is connected. It takes a moment, and it can fail.</summary>
public interface IDeviceSource
{
	/// <summary>The devices now, or a moment ago.</summary>
	Task<DeviceList> ReadAsync();

	/// <summary>
	/// Something was plugged in or pulled out, and the next <see cref="ReadAsync"/> looks anew. Raised on any thread,
	/// and only by a source that hears of it.
	/// </summary>
	event Action? Changed
	{
		add { }
		remove { }
	}
}

/// <summary>
/// Reads at most once at a time and keeps the result for a moment, so that several pages and a
/// hasty click on Refresh don't start one process each.
/// </summary>
public sealed class CachedDeviceSource(Func<Task<DeviceList>> read, TimeSpan keep, TimeProvider? time = null) : IDeviceSource
{
	private readonly Lock _Gate = new();
	private readonly TimeProvider _Time = time ?? TimeProvider.System;
	private Task<DeviceList>? _Last;
	private long _EndedAt;
	private ITimer? _Settling;

	/// <summary>How long after a hint the devices are looked at: they appear in several steps.</summary>
	public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(300);

	/// <summary>Whatever gives the hints, so that it lives as long as this.</summary>
	public object? Watcher { get; init; }

	public event Action? Changed;

	/// <summary>
	/// A hint that something was plugged in or pulled out. After <see cref="Settle"/> without another one, what was
	/// read is forgotten and <see cref="Changed"/> is raised.
	/// </summary>
	public void MayHaveChanged()
	{
		lock (_Gate)
		{
			if (_Settling is null)
			{
				_Settling = _Time.CreateTimer(_ => Forget(), null, Settle, Timeout.InfiniteTimeSpan);
			}
			else
			{
				_Settling.Change(Settle, Timeout.InfiniteTimeSpan);
			}
		}
	}

	private void Forget()
	{
		lock (_Gate)
		{
			// One that is still being read may have started before the change.
			_Last = null;
		}

		Changed?.Invoke();
	}

	public Task<DeviceList> ReadAsync()
	{
		lock (_Gate)
		{
			if (_Last is { } last && (!last.IsCompleted || _Time.GetElapsedTime(Volatile.Read(ref _EndedAt)) < keep))
			{
				return last;
			}

			// On another thread: starting a process takes time too, and the caller answers a page.
			return _Last = Task.Run(ReadNowAsync);
		}
	}

	private async Task<DeviceList> ReadNowAsync()
	{
		try
		{
			return await read().ConfigureAwait(false);
		}
		finally
		{
			Volatile.Write(ref _EndedAt, _Time.GetTimestamp());
		}
	}
}

[JsonSourceGenerationOptions(
	GenerationMode = JsonSourceGenerationMode.Metadata,
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	RespectNullableAnnotations = true,
	Converters =
	[
		typeof(CamelCaseEnumConverter<Axis>),
		typeof(CamelCaseEnumConverter<OutputSlotStatus>),
		typeof(CamelCaseEnumConverter<DeviceMatchKind>),
		typeof(CamelCaseEnumConverter<DeviceMatchBy>),
	])]
[JsonSerializable(typeof(DeviceList))]
[JsonSerializable(typeof(ImmutableArray<DeviceMatch>))]
[JsonSerializable(typeof(ImmutableArray<OutputSlot>))]
[JsonSerializable(typeof(ImmutableArray<ConnectedDevice>))]
[JsonSerializable(typeof(IgnoredHardware))]
[JsonSerializable(typeof(string))]
internal sealed partial class DeviceListJsonContext : JsonSerializerContext;
