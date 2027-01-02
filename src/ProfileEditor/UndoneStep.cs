using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What Undo or Redo has done, or would do.</summary>
public sealed record UndoneStep
{
	/// <summary>The profile before Undo or Redo.</summary>
	public required ProfileDocument Before { get; init; }

	/// <summary>The profile after it.</summary>
	public required ProfileDocument After { get; init; }

	public bool IsRedo { get; init; }

	/// <summary>Another window had made the change.</summary>
	public bool IsForeign { get; init; }

	/// <summary>
	/// What the step does to the device library, as two profiles that have the devices of the library for their own. Null if it does nothing there.
	/// </summary>
	public (ProfileDocument Before, ProfileDocument After)? Library =>
		Before.Followed?.Library is { } was && After.Followed?.Library is { } now && FollowedDevices.IsSameFile(Before, After) && !SharedDevices.IsSame(was, now)
			? (Of(was), Of(now))
			: null;

	private ProfileDocument Of(ImmutableSortedDictionary<string, DeviceDto> library) => After with { DeviceFile = null, Followed = null, Devices = library };

	/// <summary>The same step the other way round.</summary>
	public UndoneStep Turned => this with { Before = After, After = Before };
}

/// <summary>What Undo and Redo say, in the words of the comparison of versions.</summary>
/// <param name="Text">"Undone: mode “Low”" or "Undone: 3 routes in Landing and more".</param>
/// <param name="Changes">What is another in the one thing that the text names. Empty if there are several.</param>
public sealed record UndoneText(string Text, ImmutableArray<ChangedSetting> Changes)
{
	/// <summary>How many settings of one thing a notice and a tooltip name. Counting a single one more would take as much room as its name.</summary>
	public static int Named(int changes) => changes > 4 ? 3 : changes;

	/// <summary>How many settings aren't named: "and 2 more". Null if all are.</summary>
	public static string? Rest(int changes) => changes > Named(changes) ? string.Create(CultureInfo.InvariantCulture, $"and {changes - Named(changes)} more") : null;

	/// <summary>For the notice after the step. Null if it has changed nothing that anybody could see.</summary>
	public static UndoneText? Of(Workspace work, UndoneStep step)
	{
		if (Find(work, step) is not var (what, item, isOfLibrary))
		{
			return null;
		}

		return new($"{(step.IsRedo ? "Redone" : "Undone")}{Where(step, isOfLibrary)}: {what}", item switch
		{
			null => [],
			{ Change: ItemChange.Edited } => item.Settings,
			_ => [new(item.Change == ItemChange.Added ? "Added" : "Removed", null, string.Empty) { IsAdded = item.Change == ItemChange.Added }],
		});
	}

	/// <summary>For the tooltip of the button, before the step: "Undo: mode “Lower”, name". Null if there is nothing to say.</summary>
	public static string? Tip(Workspace work, UndoneStep step)
	{
		// The names are those that the page shows, which is the state before the step.
		if (Find(work, step.Turned) is not var (what, item, isOfLibrary))
		{
			return null;
		}

		// In the order of the notice that comes after the step.
		var order = Find(work, step)?.Item?.Settings.Select(static setting => setting.Name).ToList() ?? [];
		var changes = item switch
		{
			null => [],
			{ Change: ItemChange.Edited } => [..item.Settings.OrderBy(setting => (uint)order.IndexOf(setting.Name)).Take(Named(item.Settings.Length)).Select(setting => Lower(setting.Name, item.Key.Part)), ..Rest(item.Settings.Length) is { } rest ? [rest] : Array.Empty<string>()],
			_ => new[] { item.Change == ItemChange.Added ? "added" : "removed" },
		};
		return $"{(step.IsRedo ? "Redo" : "Undo")}{Where(step, isOfLibrary)}: {string.Join(", ", changes.Where(static change => change.Length > 0).Prepend(what))}";
	}

	private static string Where(UndoneStep step, bool isOfLibrary) => $"{(isOfLibrary ? " in the device library" : null)}{(step.IsForeign ? ", from another window" : null)}";

	/// <returns>What was changed, and the item if it is only one.</returns>
	private static (string What, ChangedItem? Item, bool IsOfLibrary)? Find(Workspace work, UndoneStep step)
	{
		var own = VersionChanges.Compare(work, step.Before, step.After);
		var library = step.Library is var (was, now) ? VersionChanges.Compare(work, was, now) : [];
		switch (own.Length + library.Length)
		{
			case 0:
				return null;
			case 1:
				var item = own.IsEmpty ? library[0] : own[0];
				return (NameOf(work, step, item), item, own.IsEmpty);
		}

		if (own.IsEmpty)
		{
			return (VersionText.About(step.Library!.Value.Before, step.Library.Value.After)!, null, true);
		}

		var about = VersionText.About(step.Before, step.After, source => ComputedInputs.IsButton(work.Kinds, source))!;
		return (library.IsEmpty || about.EndsWith(More, StringComparison.Ordinal) ? about : about + More, null, false);
	}

	private const string More = " and more";

	private static string NameOf(Workspace work, UndoneStep step, ChangedItem item)
	{
		if (item.Key is ("routes", { Length: > 0 } id) && (InMode(step.After, id) ?? InMode(step.Before, id)) is { } route)
		{
			return route;
		}

		if (item.Key.Part is "startsIn" or "pausedWhile")
		{
			return item.Key.Part == "startsIn" ? "the mode it starts in" : "what pauses it";
		}

		var word = item.Key.Part switch
		{
			_ when item.Key.Id.Length == 0 => null,
			"routes" => "route",
			"curves" => "modifier",
			"computed" => (ComputedInputs.Find(step.After, item.Key.Id) ?? ComputedInputs.Find(step.Before, item.Key.Id)) is { } source && (States.Is(source) || ComputedInputs.IsButton(work.Kinds, source)) ? "state" : "computed input",
			"layers" => "mode",
			"layerControls" => "mode switch",
			"devices" => "device",
			"outputs" or ValueOutputEdits.Part => "output",
			"packages" => "extension",
			_ => null,
		};
		return word is null ? Lower(item.Name, item.Key.Part) : $"{word} “{item.Name}”";
	}

	/// <summary>The mode is no part of the name, so it stands after it.</summary>
	private static string? InMode(ProfileDocument document, string id) =>
		document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route && new RouteText(document) is var text
			? $"route “{text.TitleWithoutMode(route)}” in {text.Mode(route.Layer)}"
			: null;

	/// <summary>Not for the name of an input, which a setting of a device can start with.</summary>
	private static string Lower(string text, string part) =>
		text.Length == 0 || part == "devices" && text.Contains(", ", StringComparison.Ordinal) ? text : char.ToLowerInvariant(text[0]) + text[1..];
}