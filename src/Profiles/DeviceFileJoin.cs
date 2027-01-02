using System.Text.Json;
using System.Text.Json.Nodes;
using Collections.Pooled;

namespace SharpSticks.Profiles;

/// <summary>How sure it is that a device of the profile and one of the file are the same hardware.</summary>
public enum DevicePairKind
{
	/// <summary>Nothing in the file is this hardware. The device is added to the file.</summary>
	Added,

	/// <summary>Product and instance are the same on a system that both know, and nothing else fits.</summary>
	Certain,

	/// <summary>Only the product is the same, or several fit. The user has to say.</summary>
	ToConfirm,
}

/// <summary>A device of the profile and what it is in the shared file.</summary>
public sealed record DevicePair
{
	/// <summary>The id of the device in the profile.</summary>
	public required string Alias { get; init; }

	/// <summary>The id in the file. Null: it is added.</summary>
	public string? FileAlias { get; init; }

	/// <summary>How it was found. A pair the user has chosen keeps what was found.</summary>
	public required DevicePairKind Kind { get; init; }

	/// <summary>The devices of the file that could be this hardware, the best first.</summary>
	public ImmutableArray<string> Candidates { get; init; } = [];
}

/// <summary>What joining gives: the file is saved first, then the profile.</summary>
/// <param name="Profile">Without devices of its own, named <see cref="ProfileDocument.DeviceFile"/>, with the ids of the file.</param>
/// <param name="Devices">The devices of the file from then on.</param>
/// <param name="Renamed">The ids of the profile's devices that are other ones now, old to new.</param>
public sealed record JoinedDevices(
	ProfileDocument Profile,
	ImmutableSortedDictionary<string, DeviceDto> Devices,
	ImmutableSortedDictionary<string, string> Renamed);

/// <summary>
/// A profile with its own devices starts to use a shared device file (library design, "Sharing devices between
/// profiles"). Devices are paired by hardware and not by id. Paired ones keep the id of the file, and the profile is
/// changed to it. What only the profile has is added, and where both have a setting, the file wins.
/// </summary>
public static class DeviceFileJoin
{
	private static readonly ImmutableSortedDictionary<string, DeviceDto> None = ImmutableSortedDictionary<string, DeviceDto>.Empty;

	/// <summary>One pair for each device of the profile, in the order of their ids.</summary>
	public static ImmutableArray<DevicePair> Pair(
		ImmutableSortedDictionary<string, DeviceDto>? profile,
		ImmutableSortedDictionary<string, DeviceDto>? file)
	{
		profile ??= None;
		file ??= None;
		var fits = profile.ToDictionary(
			static device => device.Key,
			device => file.Select(other => (Alias: other.Key, Fit: FitOf(device.Value, other.Value))).Where(static other => other.Fit > 0)
				.OrderByDescending(static other => other.Fit).ThenBy(static other => other.Alias, StringComparer.Ordinal).ToList());

		// Sure ones first, so that a guess never takes what is certainly another device.
		var taken = new HashSet<string>(ProfileIds.Comparer);
		var pairs = new Dictionary<string, DevicePair>();
		foreach (var (alias, found) in fits)
		{
			var exact = found.Where(static other => other.Fit == Exact).ToList();
			if (exact.Count == 1 && fits.Count(other => other.Value.Any(fit => fit.Fit == Exact && fit.Alias == exact[0].Alias)) == 1)
			{
				taken.Add(exact[0].Alias);
				pairs[alias] = new() { Alias = alias, FileAlias = exact[0].Alias, Kind = DevicePairKind.Certain, Candidates = [..found.Select(static other => other.Alias)] };
			}
		}

		foreach (var (alias, found) in fits.OrderBy(static entry => entry.Key, StringComparer.Ordinal))
		{
			if (pairs.ContainsKey(alias))
			{
				continue;
			}

			var proposed = found.Select(static other => other.Alias).FirstOrDefault(other => !taken.Contains(other));
			if (proposed is not null)
			{
				taken.Add(proposed);
			}

			pairs[alias] = new()
			{
				Alias = alias,
				FileAlias = proposed,
				Kind = found.Count == 0 ? DevicePairKind.Added : DevicePairKind.ToConfirm,
				Candidates = [..found.Select(static other => other.Alias)],
			};
		}

		return [..profile.Keys.Select(alias => pairs[alias])];
	}

	/// <summary>The same pairs with another choice for one device. A device of the file that another one had is free again there.</summary>
	/// <param name="fileAlias">Null: add it to the file as a new device.</param>
	public static ImmutableArray<DevicePair> Choose(ImmutableArray<DevicePair> pairs, string alias, string? fileAlias) =>
	[
		..pairs.Select(pair => pair.Alias == alias ? pair with { FileAlias = fileAlias }
			: fileAlias is not null && ProfileIds.Comparer.Equals(pair.FileAlias, fileAlias) ? pair with { FileAlias = null }
			: pair),
	];

	//TODO: only the import of a script still uses this. A profile that begins to follow the library calls DeviceLibrary.Join.
	/// <param name="profile">With its own devices.</param>
	/// <param name="fileName">A plain file name in the profile folder.</param>
	/// <param name="file">What the file has now. Empty for a new one.</param>
	/// <param name="pairs">From <see cref="Pair"/>, with the user's choices.</param>
	/// <param name="kinds">See <see cref="Rewrite"/>.</param>
	/// <exception cref="ProfileException">The profile is no longer readable after the change of ids.</exception>
	public static JoinedDevices Join(
		ProfileDocument profile,
		string fileName,
		ImmutableSortedDictionary<string, DeviceDto>? file,
		ImmutableArray<DevicePair> pairs,
		CustomKinds? kinds = null)
	{
		var devices = file ?? None;
		var own = profile.Devices ?? None;
		var renamed = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
		var added = new List<DevicePair>();
		foreach (var pair in pairs)
		{
			if (!own.TryGetValue(pair.Alias, out var mine))
			{
				continue;
			}

			if (pair.FileAlias is { } target && devices.TryGetValue(target, out var shared))
			{
				devices = devices.SetItem(target, Fill(shared, mine));
				Rename(pair.Alias, target);
			}
			else
			{
				added.Add(pair);
			}
		}

		// After all pairs, so that an added device never takes the id of one that is paired.
		foreach (var pair in added)
		{
			var id = FreeId([..devices.Keys], pair.Alias);
			devices = devices.Add(id, own[pair.Alias]);
			Rename(pair.Alias, id);
		}

		var changed = Rewrite(profile with { Devices = null, DeviceFile = fileName }, renamed, kinds);
		return new(changed, devices, renamed.ToImmutable());

		void Rename(string from, string to)
		{
			if (from != to)
			{
				renamed[from] = to;
			}
		}
	}

	/// <summary>The ids of devices in sources of routes, mode buttons, modifiers and macros, and in the settings of custom types.</summary>
	/// <param name="renamed">Old to new. All at once, so two devices can swap their ids.</param>
	/// <param name="kinds">The custom types, which say which of their settings name a device. Without them, their settings stay as they are.</param>
	public static ProfileDocument Rewrite(ProfileDocument profile, IReadOnlyDictionary<string, string> renamed, CustomKinds? kinds = null)
	{
		if (renamed.Count == 0)
		{
			return profile;
		}

		// Not in the walk, which also counts what uses a device. A note uses none.
		var json = JsonNode.Parse(ProfileJson.Write(OriginDifferences.WithDevices(profile, renamed)))!;
		Walk(json, kinds, value => renamed.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, value)) is { Key: not null } entry ? entry.Value : null);
		return ProfileJson.Parse(json.ToJsonString());
	}

	/// <summary>How often the profile names the device, outside of its own entry.</summary>
	/// <param name="kinds">See <see cref="Rewrite"/>.</param>
	/// <param name="guesses">
	/// Also counts a text with the device's id in the settings of a custom type that <paramref name="kinds"/> doesn't
	/// know, for example because its code isn't built. For whoever must not miss a use.
	/// </param>
	public static int Uses(ProfileDocument profile, string alias, CustomKinds? kinds = null, bool guesses = false)
	{
		var count = 0;
		Walk(JsonNode.Parse(ProfileJson.Write(profile with { Devices = null, Ui = null })), kinds, value =>
		{
			count += ProfileIds.Comparer.Equals(value, alias) ? 1 : 0;
			return null;
		}, guesses);
		return count;
	}

	/// <summary>Every input of a device that something in the profile reads: routes, mode buttons, modifiers, macros, states and custom types.</summary>
	/// <param name="visit">Gets the id of the device and the input, once for each place that names it.</param>
	internal static void VisitSources(ProfileDocument profile, Action<string, DeviceInput> visit) =>
		VisitSources(ProfileJson.ToNode(profile with { Devices = null, Ui = null }, null), (device, input, _) => visit(device, input), null);

	/// <summary>
	/// How many routes read one of these axes in a certain way: themselves, or in a shared modifier or a computed input that
	/// they use, at any depth. The mode of a route doesn't count.
	/// </summary>
	/// <param name="axes">With normalized ids.</param>
	/// <param name="isMeant">Gets each source of these axes, and <see cref="RouteAxisSource.HasRouteSettings"/>.</param>
	/// <param name="curves">Shared modifiers that count as well, whatever they read.</param>
	internal static int RoutesThatRead(ProfileDocument profile, HashSet<(string Device, Axis Axis)> axes, Func<DeviceAxisSourceDto, bool, bool> isMeant,
		params IEnumerable<string> curves)
	{
		var root = ProfileJson.ToNode(profile with { Devices = null, Ui = null, Layers = null, LayerControls = null, ValueOutputs = null, PausedWhile = null }, null);
		using var reading = new PooledSet<(bool IsCurve, string Id)>();
		using var uses = new PooledList<((bool IsCurve, string Id) User, (bool IsCurve, string Id) Used)>();
		foreach (var id in curves)
		{
			reading.Add((true, ProfileIds.Normalize(id)));
		}

		Collect(root["curves"], isCurve: true);
		Collect(root["computed"], isCurve: false);

		// What uses one that reads it does so too. This ends when nothing is added, so a circle does no harm.
		bool hasMore;
		do
		{
			hasMore = false;
			foreach (var (user, used) in uses)
			{
				hasMore |= reading.Contains(used) && reading.Add(user);
			}
		}
		while (hasMore);

		var (count, index) = (0, 0);
		foreach (var route in profile.Routes.OrEmpty())
		{
			var node = root["routes"]![index++]!;
			var reads = false;
			VisitSources(node, (device, input, source) => reads |= IsMeant(device, input, source, own => HasSettings(route, node, own)),
				(isCurve, id) => reads |= reading.Contains((isCurve, id)));
			count += reads ? 1 : 0;
		}

		return count;

		bool IsMeant(string device, DeviceInput input, JsonObject source, Func<JsonObject, bool> hasRouteSettings) =>
			input.Axis is { } axis && axes.Contains((ProfileIds.Normalize(device), axis)) && Read(source) is { } read && isMeant(read, hasRouteSettings(source));

		// Those of the route itself. Everything further in is read as in a modifier.
		static bool HasSettings(RouteDto route, JsonNode node, JsonObject source)
		{
			var place = source.GetPath()[(node.GetPath().Length + 1)..];
			return AxisReading.SourcesOf(route).Concat(route is FineAxisRouteDto fine ? AxisReading.SwitchAxesOf(fine) : [])
				.Any(own => own.Path == place && own.HasRouteSettings);
		}

		// The settings of a custom type can have anything in them. What can't be read can't be built either.
		static DeviceAxisSourceDto? Read(JsonObject source)
		{
			try
			{
				return source.Deserialize(ProfileJsonContext.Default.AxisSourceDto) as DeviceAxisSourceDto;
			}
			catch (JsonException)
			{
				return null;
			}
		}

		void Collect(JsonNode? shared, bool isCurve)
		{
			foreach (var (id, part) in shared as JsonObject ?? [])
			{
				var user = (isCurve, ProfileIds.Normalize(id));
				VisitSources(part,
					(device, input, source) =>
					{
						if (IsMeant(device, input, source, static _ => false))
						{
							reading.Add(user);
						}
					},
					(usesCurve, used) => uses.Add((user, (usesCurve, used))));
			}
		}
	}

	/// <param name="visit">Gets the id of the device, the input, and the source that names them.</param>
	/// <param name="refer">Gets each shared modifier (true) or computed input (false) that is used, by its normalized id.</param>
	private static void VisitSources(JsonNode? part, Action<string, DeviceInput, JsonObject> visit, Action<bool, string>? refer)
	{
		Visit(part);

		void Visit(JsonNode? node)
		{
			switch (node)
			{
				case JsonObject items:
					if (IsSource(items) && Text(items, "device") is { } alias && InputOf(items) is { } input)
					{
						visit(alias, input, items);
					}

					if (refer is not null)
					{
						var kind = Text(items, ProfileJson.Discriminator);
						if (kind == "ref" && Text(items, "curve") is { } curve)
						{
							refer(true, ProfileIds.Normalize(curve));
						}
						else if (kind == ComputedSourceDto.Kind && Text(items, "source") is { } computed)
						{
							refer(false, ProfileIds.Normalize(computed));
						}
					}

					foreach (var (_, value) in items)
					{
						Visit(value);
					}

					break;
				case JsonArray list:
					foreach (var item in list)
					{
						Visit(item);
					}

					break;
			}
		}

		static string? Text(JsonObject items, string name) => items[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
		static int? Number(JsonObject items, string name) => items[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

		static DeviceInput? InputOf(JsonObject items) =>
			Text(items, "axis") is { } name && ControlNames.TryParseAxis(name, out var axis) ? DeviceInput.Of(axis)
			: Number(items, "button") is { } button ? DeviceInput.OfButton(button)
			: Number(items, "hat") is { } hat && Text(items, "direction") is { } pushed && HatDto.TryParseDirection(pushed, out var direction) ? DeviceInput.OfHat(hat, direction)
			: null;
	}

	/// <param name="replace">Gets each id of a device, and gives another one or null to leave it.</param>
	private static void Walk(JsonNode? node, CustomKinds? kinds, Func<string, string?> replace, bool guesses = false)
	{
		switch (node)
		{
			case JsonObject items:
				foreach (var (name, value) in items.ToList())
				{
					if (name == "device" && IsSource(items) && value is JsonValue text && text.TryGetValue<string>(out var id))
					{
						if (replace(id) is { } other)
						{
							items[name] = other;
						}
					}
					else
					{
						Walk(value, kinds, replace, guesses);
					}
				}

				WalkCustom(items, kinds, replace, guesses);
				break;
			case JsonArray list:
				foreach (var item in list)
				{
					Walk(item, kinds, replace, guesses);
				}

				break;
		}
	}

	// An axis, a button or a hat of a device. Other things can have a "device" too, such as the output of a custom step.
	private static bool IsSource(JsonObject item) =>
		item[ProfileJson.Discriminator] is JsonValue kind && kind.TryGetValue<string>(out var name) && name is "axis" or "button" or "hat";

	// A custom type keeps its settings as "values", a computed source as "settings". A setting that is an axis or a
	// button of a device is a source like any other, which Walk finds. Left is the setting that names a whole device.
	private static void WalkCustom(JsonObject custom, CustomKinds? kinds, Func<string, string?> replace, bool guesses)
	{
		if (custom["type"] is not JsonValue typeValue || !typeValue.TryGetValue<string>(out var type)
		    || (custom["values"] ?? custom["settings"]) is not JsonObject values)
		{
			return;
		}

		var package = custom["package"] is JsonValue packageValue && packageValue.TryGetValue<string>(out var named) ? named : null;
		var kind = BuiltInSources.Find(type, package)
		           ?? kinds?.FirstOrDefault(kind => kind.Schema.Type == type && (package is null || kind.Schema.Package is null || ProfileIds.Comparer.Equals(kind.Schema.Package, package)));
		if (kind is null && kinds is not null && kinds.TryGet(type, out var exported, package))
		{
			kind = exported;
		}

		// Of a type that nobody knows, any text can be the id of a device.
		var names = kind?.Schema.Properties.OrEmpty().Where(static setting => setting.Value == CustomValueKinds.InputDevice).Select(static setting => setting.Name)
		            ?? (guesses ? values.Select(static value => value.Key) : []);
		foreach (var name in names.ToList())
		{
			if (values[name] is JsonValue text && text.TryGetValue<string>(out var id) && replace(id) is { } other)
			{
				values[name] = other;
			}
		}
	}

	private const int Exact = 3;

	/// <summary>3: product and instance on one system. 2: the product on one system. 1: the product, on different systems. 0: other hardware.</summary>
	private static int FitOf(DeviceDto one, DeviceDto other)
	{
		var best = 0;
		foreach (var (system, mine) in one.Identities ?? ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty)
		{
			foreach (var (otherSystem, theirs) in other.Identities ?? ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty)
			{
				if (mine.ProductGuid is not { } product || product != theirs.ProductGuid)
				{
					continue;
				}

				// Both systems make the product from vendor and product number in the same way. An instance means something else on each.
				var fit = system != otherSystem ? 1 : mine.InstanceGuid is { } instance && instance == theirs.InstanceGuid ? Exact : 2;
				best = Math.Max(best, fit);
			}
		}

		return best;
	}

	// Not set is the middle.
	internal static bool IsSame(NeutralDto? one, NeutralDto? other)
	{
		one ??= new() { Kind = NeutralKind.Center };
		other ??= new() { Kind = NeutralKind.Center };
		return one.Kind == other.Kind && (one.Kind != NeutralKind.Value || one.Value == other.Value);
	}

	/// <summary>The file's device with what only the profile's has: names, positions, a system's details, pictures.</summary>
	private static DeviceDto Fill(DeviceDto file, DeviceDto profile) => file with
	{
		Name = file.Name ?? profile.Name,
		Identities = Fill(file.Identities, profile.Identities, static (kept, _) => kept),
		Axes = Fill(file.Axes, profile.Axes, static (kept, added) => kept with { Name = kept.Name ?? added.Name, Neutral = kept.Neutral ?? added.Neutral, Ends = kept.Ends ?? added.Ends }, AxisKey),
		Buttons = Fill(file.Buttons, profile.Buttons, static (kept, added) => kept with { Name = kept.Name ?? added.Name }),
		Hats = Fill(file.Hats, profile.Hats, static (kept, added) => kept with { Name = kept.Name ?? added.Name }),
		Groups = Fill(file.Groups, profile.Groups),
		Ui = Fill(file.Ui, profile.Ui),
	};

	// An input is in one group at most, so one of the file's groups keeps out all that share an input with it.
	private static ImmutableSortedDictionary<string, DeviceGroupDto>? Fill(
		ImmutableSortedDictionary<string, DeviceGroupDto>? file,
		ImmutableSortedDictionary<string, DeviceGroupDto>? profile)
	{
		if (file is null || profile is null)
		{
			return file ?? profile;
		}

		var taken = file.Values.SelectMany(InputsOf).ToHashSet();
		return file.AddRange(profile.Where(group => !file.Keys.Contains(group.Key, ProfileIds.Comparer) && !InputsOf(group.Value).Any(taken.Contains)));

		static IEnumerable<DeviceInput> InputsOf(DeviceGroupDto group) => group.Parts?.Values.SelectMany(static part => part.Inputs) ?? [];
	}

	// "X" and "x" are the same axis.
	private static string AxisKey(string key) => ControlNames.TryParseAxis(key, out var axis) ? axis.ToString() : key;

	private static ImmutableSortedDictionary<string, T>? Fill<T>(
		ImmutableSortedDictionary<string, T>? file,
		ImmutableSortedDictionary<string, T>? profile,
		Func<T, T, T> both,
		Func<string, string>? keyOf = null)
	{
		if (profile is null || profile.IsEmpty)
		{
			return file;
		}

		var result = file ?? ImmutableSortedDictionary<string, T>.Empty;
		foreach (var (key, value) in profile)
		{
			var known = result.Keys.FirstOrDefault(other => string.Equals(keyOf?.Invoke(other) ?? other, keyOf?.Invoke(key) ?? key, StringComparison.OrdinalIgnoreCase));
			result = known is null ? result.Add(key, value) : result.SetItem(known, both(result[known], value));
		}

		return result;
	}

	private static JsonObject? Fill(JsonObject? file, JsonObject? profile)
	{
		if (profile is null || file is null)
		{
			return file ?? profile;
		}

		var result = (JsonObject)file.DeepClone();
		foreach (var (name, value) in profile)
		{
			if (!result.ContainsKey(name))
			{
				result[name] = value?.DeepClone();
			}
		}

		return result;
	}

	/// <summary>The wanted id, or one with a number behind it that none of these is.</summary>
	internal static string FreeId(ImmutableArray<string> taken, string wanted)
	{
		for (var number = 1;; number++)
		{
			var id = number == 1 ? wanted : $"{wanted}{number}";
			if (!taken.Contains(id, ProfileIds.Comparer))
			{
				return id;
			}
		}
	}
}
