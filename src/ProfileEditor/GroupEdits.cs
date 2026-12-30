using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Changes of the grouped inputs of a device (<see cref="DeviceGroupDto"/>). None of them touches a route or the name of
/// an input. A device or group that is not there leaves the profile as it is.
/// </summary>
public static class GroupEdits
{
	/// <summary>An id for a new group, from the name that it gets: "hat2".</summary>
	public static string NewId(DeviceDto device, DeviceGroupKind kind) =>
		DevicesEdits.NewId(device.Groups?.Keys ?? [], InputNames.NewName(device, kind), "group");

	/// <param name="id">See <see cref="NewId"/>.</param>
	public static ProfileDocument Add(ProfileDocument document, string alias, string id, DeviceGroupKind kind) => Change(document, alias, device => device with
	{
		Groups = Groups(device).SetItem(id, new() { Kind = kind, Name = InputNames.NewName(device, kind) }),
	});

	/// <summary>Says which inputs a part is. They leave whatever part they were before.</summary>
	/// <param name="part">A key of <see cref="GroupParts.Of"/>.</param>
	/// <param name="inputs">One, or a button and the direction of a hat that the device reports together.</param>
	public static ProfileDocument Fill(ProfileDocument document, string alias, string id, string part, params ImmutableArray<DeviceInput> inputs) => Change(document, alias, device =>
	{
		if (!Groups(device).ContainsKey(id))
		{
			return device;
		}

		var groups = Groups(device);
		foreach (var (other, group) in groups)
		{
			var kept = (group.Parts ?? ImmutableSortedDictionary<string, GroupPartDto>.Empty)
				.Where(entry => other != id || entry.Key != part)
				.Select(entry => KeyValuePair.Create(entry.Key, Without(entry.Value, inputs)))
				.Where(static entry => !entry.Value.Inputs.IsEmpty)
				.ToImmutableSortedDictionary();
			if (other == id && !inputs.IsEmpty)
			{
				kept = kept.SetItem(part, new()
				{
					Axis = First(inputs, static input => input.Axis),
					Button = First(inputs, static input => input.Button),
					Hat = First(inputs, static input => input.Hat),
					Direction = First(inputs, static input => input.Direction),
				});
			}

			groups = groups.SetItem(other, group with { Parts = kept.IsEmpty ? null : kept });
		}

		return LinkedZones.WithNewWhole(device, Named(device, device with { Groups = groups }));
	});

	/// <summary>Takes the inputs out of a part. They keep their names and routes.</summary>
	public static ProfileDocument Clear(ProfileDocument document, string alias, string id, string part) => Fill(document, alias, id, part);

	/// <summary>Ends a group. A zone that stands for all of it stands for nothing then.</summary>
	public static ProfileDocument Remove(ProfileDocument document, string alias, string id) => Change(document, alias, device =>
	{
		if (!Groups(device).ContainsKey(id))
		{
			return device;
		}

		var groups = Groups(device).Remove(id);
		var pictures = DevicePictures.Of(device);
		device = device with { Groups = groups.IsEmpty ? null : groups };
		return pictures.Any(picture => picture.Zones.Any(zone => zone.Group == id))
			? DevicePictures.With(device, [..pictures.Select(picture => picture with { Zones = [..picture.Zones.Select(zone => zone.Group == id ? zone.Without() : zone)] })])
			: device;
	});

	/// <summary>Another name. Without one, a group is called as if it was new.</summary>
	public static ProfileDocument Rename(ProfileDocument document, string alias, string id, string? name) => Change(document, alias, device =>
	{
		if (device.Groups?.GetValueOrDefault(id) is not { } group)
		{
			return device;
		}

		name = Filled(name);
		if (InputNames.ReportedHat(group) is { } hat)
		{
			// The name of the hat itself, so that there is only one.
			return SetHatName(device with { Groups = device.Groups.SetItem(id, group with { Name = null }) }, hat, name);
		}

		var unnamed = device with { Groups = device.Groups.SetItem(id, group with { Name = null }) };
		return device with { Groups = device.Groups.SetItem(id, group with { Name = name ?? InputNames.NewName(unnamed, group.Kind, InputNames.IsMainStick(group)) }) };
	});

	public static ProfileDocument SetShowAs(ProfileDocument document, string alias, string id, GroupShownAs showAs) => Change(document, alias, device =>
		device.Groups?.GetValueOrDefault(id) is { } group
			? device with { Groups = device.Groups.SetItem(id, group with { ShowAs = showAs == GroupShownAs.Part ? null : showAs }) }
			: device);

	/// <summary>The parts to list: those that most controls of the kind have, and what else the group has.</summary>
	/// <param name="asked">One that is listed because it is asked for.</param>
	public static ImmutableArray<GroupPart> Listed(DeviceGroupDto group, string? asked = null)
	{
		IEnumerable<GroupPart> parts = group.Kind == DeviceGroupKind.Stages ? Stages(group) : GroupParts.Of(group.Kind);
		return [..parts.Where(part => !part.IsExtra || part.Key == asked || group.Parts?.ContainsKey(part.Key) == true)];

		// There are as many as somebody wants, so the first two are listed, those that it has, and the one that is asked for.
		IEnumerable<GroupPart> Stages(DeviceGroupDto stages) => StageNumbers(stages, asked).Append(1).Append(2).Distinct().Order().Select(GroupParts.Stage);
	}

	/// <summary>The parts that can still be added, because few controls have them.</summary>
	/// <param name="asked">One that is asked for already.</param>
	public static ImmutableArray<GroupPart> Extra(DeviceGroupDto group, string? asked = null)
	{
		// There is no last stage. The next one is enough: a stage comes after the one before it.
		IEnumerable<GroupPart> parts = group.Kind == DeviceGroupKind.Stages ? [GroupParts.Stage(StageNumbers(group, asked).Append(2).Max() + 1)] : GroupParts.Of(group.Kind);
		return [..parts.Where(part => part.IsExtra && part.Key != asked && group.Parts?.ContainsKey(part.Key) != true)];
	}

	/// <summary>
	/// The parts that an input can be: first the usual ones of the groups that exist, then those of a new group, and at the very end
	/// what few controls have, such as diagonals and later stages.
	/// </summary>
	/// <returns>The group is null for a new one.</returns>
	public static ImmutableArray<(string? Group, DeviceGroupKind Kind, GroupPart Part)> PartsFor(DeviceDto device, DeviceInput input)
	{
		var own = Groups(device).SelectMany(entry => PartsOf(entry.Value.Kind).Concat(Listed(entry.Value).Where(static part => part.IsExtra)).DistinctBy(static part => part.Key)
			.Where(part => entry.Value.Parts?.GetValueOrDefault(part.Key) is not { } has || CanJoin(has))
			.Select(part => ((string?)entry.Key, entry.Value.Kind, part)));
		var other = Enum.GetValues<DeviceGroupKind>().SelectMany(kind => PartsOf(kind).Select(part => ((string?)null, kind, part)));
		return [..own.Concat(other).Where(place => place.part.IsAxis == input.Axis is not null).OrderBy(static place => place.part.IsExtra || IsRare(place))];

		// Hardly anybody begins a stick with its button.
		static bool IsRare((string? Group, DeviceGroupKind Kind, GroupPart Part) place) => place is { Group: null, Kind: DeviceGroupKind.Thumbstick, Part.IsAxis: false };

		// A button and a direction of a hat can be one part.
		bool CanJoin(GroupPartDto part) => part is { Axis: null, Button: null } && input.Button is not null || part is { Axis: null, Hat: null } && input.Hat is not null;

		static ImmutableArray<GroupPart> PartsOf(DeviceGroupKind kind) =>
			kind == DeviceGroupKind.Stages ? [..GroupParts.Of(kind), GroupParts.Stage(3), GroupParts.Stage(4)] : GroupParts.Of(kind);
	}

	/// <summary>The next part after another one that most controls of the kind have and that has no input yet. Null if that was the last.</summary>
	/// <param name="after">Null for the first one.</param>
	public static string? Next(DeviceGroupDto group, string? after)
	{
		var parts = GroupParts.Of(group.Kind).Where(static part => !part.IsExtra).ToList();
		var from = after is null ? 0 : parts.FindIndex(part => part.Key == after) + 1;

		// After one that is not among them, such as a diagonal, nothing follows.
		return after is not null && from == 0 ? null : parts.Skip(from).FirstOrDefault(part => group.Parts?.ContainsKey(part.Key) != true)?.Key;
	}

	private static IEnumerable<int> StageNumbers(DeviceGroupDto group, string? asked) =>
		(group.Parts?.Keys ?? []).Append(asked).Select(static key => int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0)
		.Where(static number => number > 0);

	private static ProfileDocument Change(ProfileDocument document, string alias, Func<DeviceDto, DeviceDto> change) =>
		document.Devices?.GetValueOrDefault(alias) is { } device && change(device) is var changed && !ReferenceEquals(changed, device)
			? document with { Devices = document.Devices.SetItem(alias, changed) }
			: document;

	private static ImmutableSortedDictionary<string, DeviceGroupDto> Groups(DeviceDto device) => device.Groups ?? ImmutableSortedDictionary<string, DeviceGroupDto>.Empty;

	private static GroupPartDto Without(GroupPartDto part, ImmutableArray<DeviceInput> inputs) => part with
	{
		Axis = inputs.Any(input => input.Axis is { } axis && axis == part.Axis) ? null : part.Axis,
		Button = inputs.Any(input => input.Button is { } button && button == part.Button) ? null : part.Button,
		Hat = IsIn(part, inputs) ? null : part.Hat,
		Direction = IsIn(part, inputs) ? null : part.Direction,
	};

	private static bool IsIn(GroupPartDto part, ImmutableArray<DeviceInput> inputs) => inputs.Any(input => input.Hat is { } hat && hat == part.Hat && input.Direction == part.Direction);

	private static T? First<T>(ImmutableArray<DeviceInput> inputs, Func<DeviceInput, T?> of)
		where T : struct
	{
		foreach (var input in inputs)
		{
			if (of(input) is { } value)
			{
				return value;
			}
		}

		return null;
	}

	/// <summary>
	/// Moves the names of hat groups to where they belong now: into the hat, once a group has a direction of one that the
	/// device reports, and out of it when it has none anymore.
	/// </summary>
	private static DeviceDto Named(DeviceDto before, DeviceDto device)
	{
		foreach (var id in Groups(device).Keys)
		{
			var group = device.Groups![id];
			var was = before.Groups?.GetValueOrDefault(id) is { } old ? InputNames.ReportedHat(old) : null;
			if (InputNames.ReportedHat(group) is { } hat)
			{
				if (Filled(group.Name) is not { } name)
				{
					continue;
				}

				device = device with { Groups = device.Groups.SetItem(id, group with { Name = null }) };
				if (!IsAutomatic(name) && Filled(device.Hats?.GetValueOrDefault(Key(hat))?.Name) is null)
				{
					device = SetHatName(device, hat, name);
				}
			}
			else if (group.Kind == DeviceGroupKind.Thumbstick && HasAxis(group) && !HasAxis(before.Groups?.GetValueOrDefault(id)) && (Filled(group.Name) is not { } given || IsAutomatic(given)))
			{
				// Its first axis says which stick it is. After that, the name stays.
				var unnamed = device with { Groups = device.Groups.SetItem(id, group with { Name = null }) };
				device = device with { Groups = device.Groups.SetItem(id, group with { Name = InputNames.NewName(unnamed, group.Kind, InputNames.IsMainStick(group)) }) };
			}
			else if (was is not null && Filled(group.Name) is null)
			{
				device = device with { Groups = device.Groups.SetItem(id, group with { Name = InputNames.NewName(device, group.Kind) }) };
			}
		}

		return device;

		static bool HasAxis(DeviceGroupDto? group) => group?.Parts?.Values.Any(static part => part.Axis is not null) == true;
	}

	/// <summary>"Hat 2" or "Thumbstick", as a new group is called. The number was only the next free one.</summary>
	private static bool IsAutomatic(string name)
	{
		return name == "Thumbstick" || IsNumbered("Hat ") || IsNumbered("Thumbstick ");

		bool IsNumbered(string word) => name.StartsWith(word, StringComparison.Ordinal) && int.TryParse(name.AsSpan(word.Length), NumberStyles.None, CultureInfo.InvariantCulture, out _);
	}

	private static DeviceDto SetHatName(DeviceDto device, int hat, string? name)
	{
		var hats = device.Hats ?? ImmutableSortedDictionary<string, HatDto>.Empty;
		var changed = (hats.GetValueOrDefault(Key(hat)) ?? new()) with { Name = name };
		hats = name is null && changed.Directions is null ? hats.Remove(Key(hat)) : hats.SetItem(Key(hat), changed);
		return device with { Hats = hats.IsEmpty ? null : hats };
	}

	private static string? Filled(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();
	private static string Key(int number) => number.ToString(CultureInfo.InvariantCulture);
}
