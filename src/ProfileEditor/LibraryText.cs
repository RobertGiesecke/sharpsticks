using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the page says about the things that only a profile has, and not the device library.</summary>
public static class LibraryText
{
	/// <summary>Why a name can't be dropped, for the search and the menus.</summary>
	public const string Needed = "the library does not have it, and this profile uses it";

	/// <summary>What helps a device that the library doesn't have.</summary>
	public const string AssignLost = "Assign it to a device, and its routes work again.";

	public static string Count(int count) => $"{count} only in this profile";

	/// <summary>After an axis rests elsewhere in the open profile, whether a route reads it itself or a lever does. Null for no route.</summary>
	public static string? BehaveDifferently(int routes) => routes switch
	{
		0 => null,
		1 => "1 route now behaves differently.",
		_ => $"{routes} routes now behave differently.",
	};

	/// <summary>What the library has for a device whose settings are only in the profile.</summary>
	public static string AlsoThere(Workspace work, string alias, DevicePair twin)
	{
		// Which one it is isn't known before the user has said it.
		if (twin.Kind == DevicePairKind.ToConfirm || twin.FileAlias is not { } id || LibraryEdits.Library(work)?.GetValueOrDefault(id) is not { } theirs
		    || work.Document.Devices?.GetValueOrDefault(alias) is not { } mine)
		{
			return "The library has this device too.";
		}

		var difference = DeviceThings.Difference(theirs, mine with { From = null });
		var missing = difference.Removed ?? [];
		if (Amounts(missing) is { } amounts)
		{
			return $"The library has this device too, with {amounts.Text} that {(amounts.Count == 1 ? "is" : "are")} missing here.";
		}

		return $"The library has this device too, with {(missing.Concat(DeviceThings.Of(difference).Values.Keys).Any(IsSetting) ? "other" : "the same")} settings.";

		// Not when it was seen last, or its place in the list.
		static bool IsSetting(string thing) =>
			!thing.StartsWith("identities.", StringComparison.Ordinal) && (!thing.StartsWith("ui.", StringComparison.Ordinal) || thing.StartsWith(DeviceThings.PicturesPrefix, StringComparison.Ordinal));
	}

	/// <summary>"2 groups, 1 resting position and 3 pictures". Null if none of them is something to count.</summary>
	/// <param name="things">See <see cref="DeviceDifference.Thing"/>.</param>
	public static (string Text, int Count)? Amounts(IEnumerable<string> things)
	{
		var counts = things.CountBy(static thing => thing.StartsWith("groups.", StringComparison.Ordinal) ? "group"
			: thing.StartsWith(DeviceThings.PicturesPrefix, StringComparison.Ordinal) ? "picture"
			: DeviceThings.IsInputName(thing) ? "name"
			: DeviceThings.InputOf(thing) is not null ? "resting position"
			: string.Empty).ToDictionary();
		string[] parts = [..((string[])["group", "resting position", "name", "picture"]).Where(counts.ContainsKey).Select(what => $"{counts[what]} {what}{(counts[what] == 1 ? null : "s")}")];
		return parts.Length == 0 ? null : (parts.Length == 1 ? parts[0] : $"{string.Join(", ", parts[..^1])} and {parts[^1]}", counts.Where(static count => count.Key.Length > 0).Sum(static count => count.Value));
	}

	/// <summary>"2 names and 2 groups were removed from the library, also for Combat and Racing." Null if nothing is.</summary>
	/// <param name="removed">What the open profile has removed until now, and the library is about to.</param>
	/// <param name="others">The other profiles that follow the library for the device.</param>
	public static string? RemovedFromLibrary(ProfileDocument document, IReadOnlyList<DeviceDifference> removed, ImmutableArray<string> others = default)
	{
		if (removed.Count == 0)
		{
			return null;
		}

		var (what, count) = Amounts(removed.Select(static difference => difference.Thing)) is { } amounts
			? amounts.Count == removed.Count ? amounts : ($"{amounts.Text}, and {(removed.Count - amounts.Count == 1 ? "1 other setting" : $"{removed.Count - amounts.Count} other settings")},", removed.Count)
			: (removed.Count == 1 ? Title(document, removed[0]) : $"{removed.Count} settings", removed.Count);
		return $"{what} {(count == 1 ? "was" : "were")} removed from the library{(others.IsDefaultOrEmpty ? null : $", also for {Names(others)}")}.";
	}

	/// <summary>"Combat, Racing and 2 other profiles". More than three would make a notice that nobody reads.</summary>
	public static string Names(ImmutableArray<string> profiles)
	{
		string[] parts = profiles.Length > 4 ? [..profiles[..3], $"{profiles.Length - 3} other profiles"] : [..profiles];
		return parts.Length == 1 ? parts[0] : $"{string.Join(", ", parts[..^1])} and {parts[^1]}";
	}

	/// <summary>A device file without its endings: "My devices".</summary>
	public static string FileLabel(string file) =>
		((string[])[".devices.json", ".json"]).FirstOrDefault(ending => file.Length > ending.Length && file.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) is { } end ? file[..^end.Length] : file;

	/// <summary>What is wrong with the shared file that a profile has no devices from: it "is missing" or "can’t be read".</summary>
	public static string Unavailable(string file) => SharedDevices.Current.Find(file) is { Failure: not null } ? "can’t be read" : "is missing";

	/// <summary>After a change of the library: "2 routes in Training and 1 route in Racing now behave differently".</summary>
	public static string ChangedRoutes(IReadOnlyList<(string Name, int Routes)> profiles)
	{
		// More than three would make a notice that nobody reads.
		const int most = 3;
		var parts = profiles.Take(most).Select(static profile => $"{(profile.Routes == 1 ? "1 route" : $"{profile.Routes} routes")} in {profile.Name}").ToList();
		if (profiles.Count > most)
		{
			var rest = profiles.Skip(most).ToList();
			parts.Add($"{rest.Sum(static profile => profile.Routes)} in {(rest.Count == 1 ? "another profile" : $"{rest.Count} other profiles")}");
		}

		var text = parts.Count == 1 ? parts[0] : $"{string.Join(", ", parts.SkipLast(1))} and {parts[^1]}";
		return $"{text} now {(profiles is [{ Routes: 1 }] ? "behaves" : "behave")} differently, because an axis rests elsewhere in the library.";
	}

	/// <summary>Where a new name of an input or a device goes, for the tooltip of its field.</summary>
	/// <param name="alias">The id of the device. Null for an input that is none of a device, such as a key.</param>
	public static string Where(ProfileDocument document, string? alias) =>
		alias is null || !LibraryEdits.Follows(document, alias) ? "It applies to this profile."
		: SharedDevices.Current.GoesToLibrary ? "It is saved in the library and changes in every profile that follows it."
		: "It changes only in this profile. The library keeps its own.";

	/// <summary>The same for the device of an input.</summary>
	/// <param name="control">What a route has as its source.</param>
	public static string WhereOf(ProfileDocument document, object? control) => Where(document, States.AliasOf(control));

	/// <summary>"Only in this profile, the library says “Trigger”". Null if the input has its name from the library, or none.</summary>
	public static string? OwnName(ProfileDocument document, string alias, DeviceInput input)
	{
		foreach (var difference in LibraryEdits.Differences(document, alias))
		{
			if (DeviceThings.IsInputName(difference.Thing) && DeviceThings.InputOf(difference.Thing) == input)
			{
				return difference.IsSame ? "Only in this profile, same as the library"
					: Value(difference.Library) is { } theirs ? $"Only in this profile, the library says “{theirs}”"
					: "Only in this profile";
			}
		}

		return null;
	}

	/// <summary>What it is about: "Name of Hat 2 right", "Z rests at", "Picture Back".</summary>
	/// <param name="document">With the devices in effect.</param>
	public static string Title(ProfileDocument document, DeviceDifference difference)
	{
		var (device, thing) = (Device(document, difference), difference.Thing);
		if (DeviceThings.HatOf(thing) is { } hat)
		{
			return $"Name of Hat {hat.ToString(CultureInfo.InvariantCulture)}";
		}

		if (DeviceThings.InputOf(thing) is { } input)
		{
			return DeviceThings.IsInputName(thing) ? $"Name of {InputNames.Shown(device, input)}" : $"{InputNames.Word(input)} rests at";
		}

		return thing.Split('.', 2) switch
		{
			[DeviceThings.Name] => "Device name",
			["identities", var system] => $"Assigned device on {DevicesModel.SystemName(system)}",
			["groups", _] => "Grouped inputs",
			_ when thing == DeviceThings.PictureOrder => "Order of the pictures",
			_ when thing.StartsWith(DeviceThings.PicturesPrefix, StringComparison.Ordinal) => $"Picture {NameIn(difference.Own) ?? NameIn(difference.Library)}".TrimEnd(),
			["ui", DevicesEdits.OrderKey] => "Place among the devices",
			_ => CustomText.Words(thing[(thing.LastIndexOf('.') + 1)..]),
		};
	}

	/// <summary>The value of the library, null if there is nothing to say about it, and that of the profile.</summary>
	/// <inheritdoc cref="Title"/>
	public static (string? Library, string Own) Values(ProfileDocument document, DeviceDifference difference)
	{
		var (library, own) = (difference.Library, difference.Own);
		var thing = difference.Thing;
		if (thing.StartsWith("groups.", StringComparison.Ordinal))
		{
			var (theirs, mine) = (document.Followed?.Library?.GetValueOrDefault(difference.Device), Device(document, difference));
			var id = thing["groups.".Length..];

			// Its own group takes the place of those that it hides.
			string[] hidden = [..(library is null ? [] : (string[])[id]).Concat(difference.Hides).Select(group => InputNames.OfGroup(theirs!, group)).Distinct()];
			var name = own is null ? "removed" : InputNames.OfGroup(mine!, id);
			return Said(hidden.Length == 0 ? null : string.Join(", ", hidden), library is not null && hidden.Contains(name) ? $"{name}, other parts" : name);
		}

		if (thing.StartsWith("identities.", StringComparison.Ordinal))
		{
			var (theirs, mine) = (NameIn(library, "productName"), NameIn(own, "productName"));
			return Said(theirs, own is null ? "removed" : mine == theirs ? "other details" : mine ?? "not named");
		}

		if (thing.StartsWith("ui.", StringComparison.Ordinal))
		{
			return Said(null, own is null ? "removed" : library is null ? "new" : thing.StartsWith(DeviceThings.PicturesPrefix, StringComparison.Ordinal) ? "other zones or labels" : "another one");
		}

		// Nobody has to have removed a resting position: a profile from another PC can be without it.
		return Said(Value(library), Value(own) ?? (DeviceThings.InputOf(thing) is not null && !DeviceThings.IsInputName(thing) ? "not set" : "removed"));

		(string?, string) Said(string? theirs, string mine) => difference.IsSame ? (null, $"{(mine is "other details" or "other zones or labels" or "another one" ? null : mine)}, same as the library".TrimStart(',', ' ')) : (theirs, mine);
	}

	private static DeviceDto? Device(ProfileDocument document, DeviceDifference difference) => document.Devices?.GetValueOrDefault(difference.Device);

	/// <summary>A name, or where an axis rests.</summary>
	private static string? Value(string? json) => json is null ? null : JsonNode.Parse(json) switch
	{
		JsonValue value when value.TryGetValue<string>(out var text) => text,
		// The measured ends of an axis.
		JsonObject map when map.ContainsKey("max") => JsonSerializer.Deserialize(json, ProfileJsonContext.Default.AxisEndsDto) is { } ends
			? string.Create(CultureInfo.InvariantCulture, $"{ends.Min:0.###} to {ends.Max:0.###}{(ends.Rest is { } rest ? string.Create(CultureInfo.InvariantCulture, $", rests at {rest:0.###}") : null)}") : null,
		JsonObject => JsonSerializer.Deserialize(json, ProfileJsonContext.Default.NeutralDto) switch
		{
			{ Kind: NeutralKind.Min } => "low end",
			{ Kind: NeutralKind.Max } => "high end",
			{ Kind: NeutralKind.Value, Value: var at } => (at ?? 0).ToString("0.###", CultureInfo.InvariantCulture),
			_ => "center",
		},
		var other => other?.ToJsonString(),
	};

	private static string? NameIn(string? json, string property = "name") =>
		json is not null && JsonNode.Parse(json) is JsonObject item && item[property] is JsonValue value && value.TryGetValue<string>(out var name) ? name : null;
}
