using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A setting that has another value in one state of a profile than in an earlier one.</summary>
/// <param name="Before">Null if the two values can't be told apart in a few words.</param>
public sealed record ChangedSetting(string Name, string? Before, string After)
{
	/// <summary>The setting is a line of its own that the item got (true) or lost (false), such as a block of a mode. <see cref="After"/> is empty then.</summary>
	public bool? IsAdded { get; init; }

	/// <summary>Steps at the start and at the end that are the same in both. <see cref="Before"/> and <see cref="After"/> leave them out.</summary>
	public (bool Start, bool End) Same { get; init; }

	/// <summary>
	/// The value here, for a setting of another branch that was also changed here. <see cref="Before"/> is then what both
	/// started with. Null for all others.
	/// </summary>
	public string? Here { get; init; }
}

public enum ItemChange
{
	Added,
	Edited,
	Removed,
}

/// <summary>A route, curve, mode or anything else that differs between two states of a profile, with all its settings that do.</summary>
public sealed record ChangedItem
{
	/// <summary>What it is one of, such as "Routes". Items of one kind follow each other.</summary>
	public required string Kind { get; init; }

	/// <summary>The part of the profile, and its id there. Empty for what the profile has only one of, such as its name.</summary>
	public required (string Part, string Id) Key { get; init; }

	public required string Name { get; init; }
	public required ItemChange Change { get; init; }

	/// <summary>Empty for something that was added or removed as a whole.</summary>
	public ImmutableArray<ChangedSetting> Settings { get; init; } = [];

	/// <summary>What its card is about, if the profile has it now.</summary>
	public CardSubject? Subject { get; init; }

	/// <summary>Where it is now. Null if it is gone or has no place of its own.</summary>
	public Place? Place { get; init; }

	/// <summary>The ids of the fields there that have its settings, for those that "Advanced" can hide.</summary>
	public ImmutableArray<string> Fields { get; init; } = [];

	/// <summary>It was added, and something else in the profile needs it now.</summary>
	public bool IsUsed { get; init; }
}

/// <summary>What was changed from one state of a profile to a later one, by item and in the words of the page.</summary>
public static class VersionChanges
{
	private static readonly (string Part, string Kind)[] Kinds =
	[
		("name", "Profile"), ("activation", "Profile"), ("startsIn", "Profile"), ("pausedWhile", "Profile"), ("ui", "Profile"), (CompanionEdits.Part, "Profile"), ("layers", "Modes"), ("layerControls", "Mode switches"), ("routes", "Routes"), ("curves", "Curves"),
		("computed", "Computed inputs"), ("readBack", "Inputs"), ("devices", "Devices"), ("outputs", "Outputs"), (ValueOutputEdits.Part, "Outputs"), ("packages", "Extensions"),
		("defaults", "Defaults"), ("namedSettings", "Named settings"),
	];

	/// <param name="work">For the places and cards, which are about the profile as it is now.</param>
	/// <param name="origin">
	/// For what another branch would change here: the state that both started with. A setting that was changed on both
	/// sides then says all three values.
	/// </param>
	public static ImmutableArray<ChangedItem> Compare(Workspace work, ProfileDocument before, ProfileDocument after, ProfileDocument? origin = null)
	{
		var texts = new Lazy<HashSet<string>>(() => References(work.Document));
		return
		[
			..Shown(before, after, work.Kinds)
				.GroupBy(static change => KeyOf(change))
				.Select(group => Item(work, before, after, origin, group.Key, [..group], texts))
				.OrderBy(static item => Order(item.Key.Part)),
		];
	}

	/// <summary>Whether going back from one to the other would change nothing.</summary>
	public static bool IsSame(ProfileDocument one, ProfileDocument other) => ProfileDiff.Compare(one, other).IsEmpty;

	/// <summary>Which items are different, without the words for them.</summary>
	/// <param name="kinds">For the settings of custom types. Null if they aren't known.</param>
	public static HashSet<(string Part, string Id)> Keys(ProfileDocument before, ProfileDocument after, CustomKinds? kinds = null) => [..Shown(before, after, kinds).Select(KeyOf)];

	private static IEnumerable<ProfileChange> Shown(ProfileDocument before, ProfileDocument after, CustomKinds? kinds) =>
		ShownChanges.Compare(before, after).Where(change => !ChangeText.IsSame(before, after, change, change.Path, kinds));

	/// <summary>What makes an item of a profile look like it was in another state, together with what it needs.</summary>
	public static ImmutableArray<ProfileChange> TakeBack(ProfileDocument now, ProfileDocument then, ChangedItem item)
	{
		var all = ProfileMerge.Compare(now, then, now);
		var whole = all.Select(static change => change.Theirs).Where(static change => change.Path is ["devices", _, ..]).Select(static change => change.Path[1])
			.Distinct(ProfileIds.Comparer).Where(alias => ShownChanges.IsWhole(now, then, alias)).ToHashSet(ProfileIds.Comparer);
		if (whole.Count > 0)
		{
			all =
			[
				..all.Where(change => change.Theirs.Path is not ["devices", var alias, ..] || !whole.Contains(alias)),
				..whole.Select(alias => ShownChanges.Restore(now, then, alias)).OfType<ProfileChange>().Select(static change => new MergeChange { Theirs = change }),
			];
		}

		return [..all.Where(change => KeyOf(change.Theirs) == item.Key).SelectMany(change => ProfileMerge.WithNeeded(change.Theirs, all)).Distinct()];
	}

	/// <summary>The item that a change belongs to.</summary>
	public static (string Part, string Id) KeyOf(ProfileChange change) => (change.Path[0], change.Path.Length > 1 && HasItems(change.Path[0]) ? change.Path[1] : string.Empty);

	/// <summary>How the profile starts is one thing with settings, and no list of things. So is what pauses it.</summary>
	private static bool HasItems(string part) => part is not ("activation" or "startsIn" or "pausedWhile");

	/// <summary>The place of a part of the profile in the list.</summary>
	internal static int Order(string part)
	{
		var at = Array.FindIndex(Kinds, kind => kind.Part == part);
		return at < 0 ? Kinds.Length : at;
	}

	private static ChangedItem Item(Workspace work, ProfileDocument before, ProfileDocument after, ProfileDocument? origin, (string Part, string Id) key, ImmutableArray<ProfileChange> changes, Lazy<HashSet<string>> used)
	{
		var (part, id) = key;
		var whole = changes.FirstOrDefault(static change => change.Path.Length == 2 && !change.IsOrder && HasItems(change.Path[0]));
		var kind = whole switch
		{
			{ Before: null } => ItemChange.Added,
			{ After: null } => ItemChange.Removed,
			_ => ItemChange.Edited,
		};
		var subject = SubjectOf(work, part, id);
		Place? place = part switch
		{
			CompanionEdits.Part => new() { Profile = work.ProfileId, Tab = EditorTab.Profile },
			_ when id.Length == 0 => null,
			"routes" => work.Document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route
				? new() { Profile = work.ProfileId, Mode = route.Layer, Route = route.Id }
				: null,
			"packages" => work.Document.Packages.OrEmpty().Any(package => ProfileIds.Comparer.Equals(package.Id, id))
				? new() { Profile = work.ProfileId, Tab = EditorTab.Profile, Extension = id }
				: null,
			_ => subject is null ? null : CardFacts.PlaceOf(work, subject),
		};
		return new()
		{
			Kind = Order(part) is var at && at < Kinds.Length ? Kinds[at].Kind : "Other",
			Key = key,
			Name = part switch
			{
				"name" => "This profile",
				"packages" => id,
				CompanionEdits.Part => CompanionEdits.Title,
				_ => ChangeText.Of(after, before, changes[0]).Item,
			},
			Change = kind,
			Settings = kind == ItemChange.Edited ? [..WithGroups(before, after, changes, change => Settings(before, after, origin, change, work.Kinds, work.DefaultsOfThisPc)).Distinct()] : [],
			Subject = subject,
			Place = place,
			Fields = kind == ItemChange.Edited && place is not null ? ChangedFields.Of(work.Document, place, changes) : [],
			IsUsed = kind == ItemChange.Added && used.Value.Contains(id),
		};
	}

	/// <summary>A device that comes from somewhere else now can have many groups more or less. One line says that.</summary>
	private static IEnumerable<ChangedSetting> WithGroups(ProfileDocument before, ProfileDocument after, ImmutableArray<ProfileChange> changes, Func<ProfileChange, IEnumerable<ChangedSetting>> settings)
	{
		if (!changes.Any(static change => change.Path is ["devices", _, "from"]))
		{
			return changes.SelectMany(settings);
		}

		var groups = changes.Where(static change => change.Path is [_, _, "groups", _] && (change.Before is null || change.After is null)).ToList();
		return
		[
			..changes.Except(groups).SelectMany(settings),
			..Line(after, groups.Where(static change => change.Before is null), "added"),
			..Line(before, groups.Where(static change => change.After is null), "removed"),
		];

		static IEnumerable<ChangedSetting> Line(ProfileDocument document, IEnumerable<ProfileChange> changes, string what)
		{
			var names = changes.Select(change => ChangeText.GroupName(document, change.Path[1], change.Path[3]) ?? change.Path[3]).ToList();
			var text = names.Count > 3 ? string.Create(CultureInfo.InvariantCulture, $"{names[0]}, {names[1]} and {names.Count - 2} more") : string.Join(", ", names);
			return names.Count == 0 ? [] : [new(ChangeText.GroupedInputs, null, $"{text} {what}")];
		}
	}

	private static IEnumerable<ChangedSetting> Settings(ProfileDocument before, ProfileDocument after, ProfileDocument? origin, ProfileChange change, CustomKinds kinds, StoredDefaults? ofThisPc)
	{
		if (change.Path is ["layers", var mode, "blocks"] && ChangeWords.Blocks(before, after, mode) is { IsEmpty: false } blocks)
		{
			return blocks.Select(static block => block.IsAdded is null
				? new ChangedSetting(block.Text, block.Before, block.After ?? string.Empty)
				: new ChangedSetting(block.Text, null, string.Empty) { IsAdded = block.IsAdded });
		}

		if (SharedSettingPlace.IsDefaults(change.Path))
		{
			return SharedSettingPlace.Compare(before, after, change, kinds);
		}

		if (change.Path is ["namedSettings", var named, "values"])
		{
			return SharedSettingPlace.CompareNamed(before, after, named, kinds);
		}

		if (change.Path is ["readBack"] && (ChangeWords.ReadBack(before), ChangeWords.ReadBack(after)) is var (marked, marks))
		{
			return
			[
				..marked.Except(marks).Select(static mark => new ChangedSetting(mark, null, string.Empty) { IsAdded = false }),
				..marks.Except(marked).Select(static mark => new ChangedSetting(mark, null, string.Empty) { IsAdded = true }),
			];
		}

		if (change.Path is [CompanionEdits.Part])
		{
			return CompanionEdits.Changes(before, after, kinds);
		}

		// Where both sides changed the steps, the three lists say it.
		if ((origin is null || ProfileDiff.Value(origin, change.Path) is var start && (start == change.Before || start == change.After))
		    && StepChanges.Of(before, after, change, kinds) is { IsEmpty: false } steps)
		{
			return steps;
		}

		if (ChangeWords.IsMovedName(before, after, change))
		{
			return [];
		}

		if (ChangeWords.IsLevers(change.Path) && ShownChanges.Inside(change) is { } levers)
		{
			// Where a lever has become something else, the names of all of them say it.
			return [..levers.Where(inner => !ShownChanges.IsHidden(before, after, inner) && !ChangeText.IsSame(before, after, inner, inner.Path, kinds)).Select(inner => Setting(before, after, inner.Path.Length > change.Path.Length + 1 ? null : origin, inner.Path.Length > change.Path.Length + 1 ? inner : change, kinds, ofThisPc))];
		}

		// Each axis has a choice of its own. One line for the output would read as if all of them had changed.
		if (change.Path is ["outputs", _, "whilePaused" or "smoothed" or "atStart"])
		{
			return ProfileDiff.Compare(change.Path, JsonNode.Parse(change.Before ?? "{}"), JsonNode.Parse(change.After ?? "{}"))
				.Where(axis => !ChangeText.IsSame(before, after, axis, axis.Path)).Select(axis => Setting(before, after, origin, axis, kinds, ofThisPc));
		}

		if (OwnSteps(before, after, change, kinds) is { IsEmpty: false } own)
		{
			return own;
		}

		// The editor's own data of a device came or went as a whole. The first picture and the first move of a tab do that.
		if (change.Path is ["devices", _, "ui"] && !ChangeText.IsTabOrder(change))
		{
			ChangedSetting pictures = new(ChangeText.Pictures, null, "changed");
			return ChangeText.HasTabOrder(change) ? [pictures, new(ChangeText.TabOrder, null, "changed")] : [pictures];
		}

		// Numbers of a place, or the name of a file, say nothing to anybody. A picture or zone that is new or gone is a line of its own.
		if (change.Path is ["devices", _, "ui", DevicePictures.Key, .. var picture] && !change.IsOrder && picture is not [_, "name"])
		{
			var name = ChangeText.Of(after, before, change).Setting;
			return picture.Length is 1 or 3 && (change.Before is null || change.After is null)
				? [new(name, null, string.Empty) { IsAdded = change.Before is null }]
				: [new(name, null, "changed")];
		}

		return [Setting(before, after, origin, change, kinds, ofThisPc)];
	}

	private static ChangedSetting Setting(ProfileDocument before, ProfileDocument after, ProfileDocument? origin, ProfileChange change, CustomKinds kinds, StoredDefaults? ofThisPc)
	{
		// The library is the item itself, and has nothing but its name. So are these.
		var name = change.Path is ["deviceFile"] || ChangeText.IsSaidWhole(change.Path) ? string.Empty : change.Path.Length == 1 ? "Name" : ChangeText.Of(after, before, change, kinds).Setting;
		if (change.IsOrder)
		{
			return new("Order", null, "changed");
		}

		if (ChangeText.IsTabOrder(change))
		{
			return new(ChangeText.TabOrder, null, "changed");
		}

		var (was, now) = (ChangeText.Value(before, change.Path, change.Before, change.After, kinds: kinds), ChangeText.Value(after, change.Path, change.After, change.Before, kinds: kinds));

		// Changed here too, and to something else. Where the other side only has what both started with, taking it over undoes the change here, which the two values say.
		if (origin is not null && ShownChanges.Value(origin, before, after, change) is var start && start != change.Before && start != change.After)
		{
			var first = ChangeText.Value(origin, change.Path, start, kinds: kinds);
			for (var detail = 1; detail <= 2 && ChangeText.Steps(origin, change.Path) is not null && (first == now || first == was || was == now); detail++)
			{
				first = ChangeText.Value(origin, change.Path, start, detail: detail);
				(was, now) = (ChangeText.Value(before, change.Path, change.Before, change.After, detail), ChangeText.Value(after, change.Path, change.After, change.Before, detail));
			}

			if (first != now)
			{
				return new(name, first, now) { Here = was };
			}
		}

		if (ChangeText.Steps(before, change.Path) is { } old && ChangeText.Steps(after, change.Path) is { } steps)
		{
			return Steps(name, (before, Timed(before, old)), (after, Timed(after, steps)));
		}

		return was == now ? new(name, null, "changed") : new(name, was, now);

		ImmutableArray<ModeStep> Timed(ProfileDocument document, ImmutableArray<ModeStep> steps) => MacroStepNames.WithTimes(steps, document, ofThisPc,
			change.Path is ["routes", var id, ..] ? document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id))?.Layer : change.Path[1]);
	}

	/// <summary>What is another in steps of the user's own code: "On press, step 2, count: 2 → 3".</summary>
	/// <returns>Empty if anything else in the list is another too.</returns>
	private static ImmutableArray<ChangedSetting> OwnSteps(ProfileDocument before, ProfileDocument after, ProfileChange change, CustomKinds kinds)
	{
		if (ChangeText.Steps(before, change.Path) is not { } old || ChangeText.Steps(after, change.Path) is not { } steps || old.Length != steps.Length)
		{
			return [];
		}

		var name = ChangeText.Of(after, before, change).Setting;
		var lines = ImmutableArray.CreateBuilder<ChangedSetting>();
		for (var index = 0; index < steps.Length; index++)
		{
			if (ModeSteps.IsSame(old[index], steps[index]))
			{
				continue;
			}

			// A press, a release or a tap of an output has the settings of that output. How long a tap is isn't one of them.
			if (old[index].Actions[0] is not ICustomDto was || steps[index].Actions[0] is not ICustomDto now || old[index].Kind != steps[index].Kind || was.Type != now.Type || was.Package != now.Package
			    || !Waits(old[index]).SequenceEqual(Waits(steps[index])))
			{
				return [];
			}

			foreach (var setting in was.Values.Select(static value => value.Key).Union(now.Values.Select(static value => value.Key)))
			{
				var label = CustomSetting.Of(now, setting, kinds)?.Label ?? CustomText.Words(setting);
				var (first, second) = (Say(before, was, setting), Say(after, now, setting));
				if (first != second)
				{
					lines.Add(new(string.Create(CultureInfo.InvariantCulture, $"{name}, step {index + 1}, {char.ToLowerInvariant(label[0])}{label[1..]}"), first, second));
				}
			}
		}

		return lines.ToImmutable();

		string Say(ProfileDocument document, ICustomDto step, string setting) =>
			CustomSetting.Of(step, setting, kinds)?.Say(document) ?? (step.Values.TryGetPropertyValue(setting, out var value) ? value?.ToJsonString() ?? "none" : "not set");
	}

	private static IEnumerable<MacroActionDto> Waits(ModeStep step) => step.Actions.Skip(1).Where(static action => action is WaitDto or WaitHeldDto);

	/// <summary>Of two lists of steps, only what is different: "… + press F9 key, release F9 key".</summary>
	private static ChangedSetting Steps(string name, (ProfileDocument Document, ImmutableArray<ModeStep> Steps) old, (ProfileDocument Document, ImmutableArray<ModeStep> Steps) other)
	{
		var (before, after) = (old.Steps, other.Steps);
		var (start, end) = (0, 0);
		var shorter = Math.Min(before.Length, after.Length);
		while (start < shorter && ModeSteps.IsSame(before[start], after[start]))
		{
			start++;
		}

		while (end < shorter - start && ModeSteps.IsSame(before[^(end + 1)], after[^(end + 1)]))
		{
			end++;
		}

		var (gone, come) = (before[start..^end], after[start..^end]);
		// The lines of two steps can be the same although they do something else. Then they say more.
		var detail = 0;
		while (detail < 2 && gone.Any(one => come.Any(next => !ModeSteps.IsSame(one, next) && ModeSteps.Say(old.Document, one, detail) == ModeSteps.Say(other.Document, next, detail))))
		{
			detail++;
		}

		var (was, now) = (ChangeText.Join(old.Document, gone, detail), ChangeText.Join(other.Document, come, detail));
		return was == now ? new(name, null, "changed")
			: start + end == 0 ? new(name, was, now)
			: new(name, before.Length == start + end ? null : was, after.Length == start + end ? string.Empty : before.Length == start + end ? $"+ {now}" : now) { Same = (start > 0, end > 0) };
	}

	private static CardSubject? SubjectOf(Workspace work, string part, string id)
	{
		var document = work.Document;
		return part switch
		{
			_ when id.Length == 0 => null,
			"routes" or "computed" or ValueOutputEdits.Part => ChangeText.EndOf(document, part, id),
			"layers" when ModeTree.Find(work.Layers, id) is not null => new CardSubject.Mode(id),
			"curves" when document.Curves?.ContainsKey(id) == true => new CardSubject.Modifier(id),
			"devices" when document.Devices?.ContainsKey(id) == true => new CardSubject.Device(PlaceText.DeviceKey(id)),
			"outputs" when document.Outputs?.ContainsKey(id) == true => new CardSubject.Device(PlaceText.OutputKey(id)),
			_ => null,
		};
	}

	/// <summary>All texts that can name another item. An item's own id and name don't.</summary>
	private static HashSet<string> References(ProfileDocument document)
	{
		var found = new HashSet<string>(ProfileIds.Comparer);
		Collect(JsonNode.Parse(ProfileJson.Write(document)), string.Empty);
		return found;

		void Collect(JsonNode? node, string name)
		{
			switch (node)
			{
				case JsonObject map:
					foreach (var (key, value) in map)
					{
						Collect(value, key);
					}

					break;
				case JsonArray list:
					foreach (var item in list)
					{
						Collect(item, name);
					}

					break;
				case JsonValue value when name is not ("id" or "name") && value.TryGetValue<string>(out var text):
					found.Add(text);
					break;
			}
		}
	}
}
