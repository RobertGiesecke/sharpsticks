using System.Collections.Frozen;
using System.Collections.Immutable;

namespace SharpSticks.ProfileEditor;

/// <summary>A control of the page that an entry of a menu stands for, as the page has it right now.</summary>
/// <param name="Name">Its <c>data-menu</c>.</param>
/// <param name="Text">What it says.</param>
public sealed record MenuControl(string Name, string Text)
{
	/// <summary>Which of several controls with that name, from 0.</summary>
	public int Index { get; init; }

	/// <summary>The id of what was clicked, if only the controls in it are meant. Null for those of the whole page.</summary>
	public string? Within { get; init; }

	/// <summary>Its <c>data-menu-part</c>: which of several things it is for, such as the second input of a route.</summary>
	public string? Part { get; init; }

	/// <summary>Why it can't be used now. Null if it can.</summary>
	public string? Why { get; init; }

	/// <summary>The key that does the same, where the menu was opened.</summary>
	public string? Keys { get; init; }

	/// <summary>It is pressed, checked or chosen now.</summary>
	public bool IsOn { get; init; }
}

/// <summary>What the mark in front of an entry means.</summary>
public enum MenuMark
{
	None,

	/// <summary>On or off by itself.</summary>
	Check,

	/// <summary>One of several.</summary>
	Radio,
}

/// <summary>A line of a menu.</summary>
/// <param name="Title">What it says.</param>
/// <param name="Control">What it runs.</param>
/// <param name="StartsGroup">There is a line above it.</param>
public sealed record MenuEntry(string Title, MenuControl Control, bool StartsGroup)
{
	/// <summary>It has a mark while its control is on.</summary>
	public MenuMark Mark { get; init; }

	/// <summary>A sentence for the tooltip. Null if the entry can be used.</summary>
	public string? Why { get; } = Control.Why is { Length: > 0 } why ? $"{char.ToUpperInvariant(why[0])}{why[1..].TrimEnd('.')}." : null;
}

/// <summary>
/// What the menus have on a right-click, in one table. A menu is only another way to a control of the page: an entry says
/// which one, and what it does, whether it can be used, why not and its key come from there. The search reads the same
/// controls, see <c>PageActions</c>, so that the three can't differ.
/// <list type="bullet">
/// <item>What a menu is for has <c>data-menu-of</c> with its kind. A click on it selects it if it is a row. Anything else
/// selects itself when it is asked for its menu, and so does a row with <c>data-menu-keeps</c>.</item>
/// <item>A control that an entry stands for has <c>data-menu</c> with the name from here. One that isn't on the page has no
/// entry, and a disabled one is dimmed. It can be hidden, if what it does is on the page as something else than a button.</item>
/// <item>If several have the same name, <c>data-menu-part</c> tells them apart.</item>
/// </list>
/// </summary>
public static class Menus
{
	/// <summary>Of an element with a menu.</summary>
	public const string Of = "data-menu-of";

	/// <summary>The control that an entry stands for.</summary>
	public const string Is = "data-menu";
	public const string PartIs = "data-menu-part";

	/// <summary>F2 in the lists of inputs, outputs and states. The name is then typed in the row, so it is no control of the page.</summary>
	public const string RenameControl = "control-rename";

	/// <summary>The name of a macro in the details. An inherited one has it in the mode where it is set, so there the entry goes to that instead.</summary>
	public const string RenameRoute = "route-rename";

	/// <summary>A route that has the selected shared modifier. The details have a line for each of them instead.</summary>
	public const string GoToUse = "modifier-go-route";

	/// <param name="Name">The <c>data-menu</c> of the control.</param>
	/// <param name="Title">What the entry says. {0} is the part, or what the control says. Null: just that.</param>
	private sealed record Item(string Name, string? Title = null)
	{
		/// <summary>What the entry says if there are several of these controls. {0} is the part.</summary>
		public string? TitleOfPart { get; init; }

		public MenuMark Mark { get; init; }

		/// <summary>No entry instead of a dimmed one, because what is clicked can't have this at all.</summary>
		public bool IsLeftOutWhenOff { get; init; }

		/// <summary>No entry for the option that is chosen already.</summary>
		public bool IsLeftOutWhenOn { get; init; }
	}

	// At most three groups, and what removes something is in the last one.
	private static readonly FrozenDictionary<string, Item[][]> _Kinds = new Dictionary<string, Item[][]>
	{
		["mode"] =
		[
			[
				new("mode-add", "Add child mode"),
				new("mode-rename", "Rename"),
				new("mode-choose-button", "Choose when it is active…"),
				new("mode-change-button", "Change its button…") { TitleOfPart = "Change its button {0}…" },
				new("mode-go-button", "Go to its button") { TitleOfPart = "Go to its button {0}" },
			],
			[new("mode-delete", "Delete mode")],
		],
		["route"] =
		[
			[
				new("route-go-input", "Go to input") { TitleOfPart = "Go to input {0}" },
				new("route-go-output", "Go to output") { TitleOfPart = "Go to output {0}" },
				new("route-go-origin", "Go to it in {0}") { TitleOfPart = "Go to it in {0}" },
			],
			[
				new(RenameRoute, "Rename"),
				new("route-change-input", "Change input…") { TitleOfPart = "Change input {0}…", IsLeftOutWhenOff = true },
				new("route-change-output", "Change output…") { TitleOfPart = "Change output {0}…", IsLeftOutWhenOff = true },
			],
			[
				new("route-override"),
				new("route-block"),
				new("route-unblock"),
				new("route-remove"),
			],
		],
		["control"] =
		[
			[
				new("control-add"), new("control-merge"), new("control-split"),
				new(RenameControl, "Rename"),
			],
			[
				new("control-group"),
				new("control-go-group", "Go to {0}"),
				new("control-show-as", "Show as {0}") { IsLeftOutWhenOn = true },
				new("control-state"), new("control-axis"),
			],
			[
				new("state-remove", "Remove state"),
				new("computed-direct", "Read it directly"),
				new("computed-remove", "Remove computed input"),
			],
		],
		["device"] =
		[
			[
				new("device-show-inputs", "Show inputs"),
				new("device-show-outputs", "Show outputs"),
				new("device-route-all"),
				new("device-add"),
				new("device-use"),
				new("device-rename", "Rename"),
				new("device-assign"),
			],
			[
				new("device-add-group", "Add {0}"),
			],
			[
				new("device-save"),
				new("device-use-library"),
				new("device-save-all", "All to the library"),
				new("device-ignore"),
				new("device-remove"),
			],
		],
		["now"] =
		[
			[new("now-save"), new("now-branch")],
		],
		// Those of other branches and the branches themselves too. Each has what its details have.
		["version"] =
		[
			[
				new("version-with-previous", "Compare with the previous version"),
				new("version-with-now", "Compare with now"),
			],
			[
				new("branch-open", "Switch to {0}"),
				new("version-back", "Go back to this version"),
				new("version-branch"),
				new("version-profile"),
				new("version-rename", "Rename"),
			],
			[new("version-delete"), new("branch-delete")],
		],
		["versions"] = [[new("versions-merge", "Merge into one")]],
		// A field that follows what is set once somewhere else. The controls are those beside it, and not those of other fields.
		["setting"] =
		[
			[new("setting-mode"), new("setting-profile"), new("setting-pc")],
			[new("setting-back", "Go back to {0}") { IsLeftOutWhenOff = true }],
		],
		["zone"] =
		[
			[new("zone-go", "Go to {0}"), new("zone-light-go", "Go to {0}"), new("zone-add-route")],
			[
				new("zone-edit", "Edit this zone"), new("zone-tilt", "Tilt") { Mark = MenuMark.Check }, new("zone-add-linked", "Add zone for {0}"), new("zone-join"), new("zone-presses", "Swap presses"), new("labels-merge"), new("labels-split"),
			],
			[new("zone-assign"), new("zone-light-set"), new("zone-light"), new("zone-rename", "Rename"), new("zone-shape", "Make it {0}"), new("zone-delete", "Delete zone")],
		],
		["picture"] =
		[
			[new("picture-add-zone", "Add zone here…"), new("picture-edit", "Edit zones") { Mark = MenuMark.Check }, new("picture-view", "Camera angle…"), new("picture-cut", "Cut in two…")],
			[new("labels-arrange"), new("labels-shown") { Mark = MenuMark.Radio }],
		],
		["label"] =
		[
			[new("labels-merge"), new("labels-split"), new("label-free", "Let it place itself"), new("labels-arrange")],
			[new("labels-shown") { Mark = MenuMark.Radio }],
		],
		// One with a name, in its tab.
		["modifier"] =
		[
			[new("modifier-rename", "Rename")],
			[new("modifier-duplicate"), new(GoToUse, "Go to a route that uses it")],
			[new("modifier-remove")],
		],
		// One of several modifiers after each other.
		["step"] =
		[
			[new("step-add-before", "Add step before…"), new("step-add-after", "Add step after…")],
			[new("step-copy", "Copy"), new("step-up", "Move up"), new("step-down", "Move down"),
				new("step-above", "Move to the list above"), new("step-below", "Move to the list below")],
			[new("step-remove", "Remove step")],
		],
	}.ToFrozenDictionary();

	/// <summary>Whether what is clicked has the controls of its menu itself. Others are in the details of what is selected.</summary>
	public static bool HasOwnControls(string kind) => kind == "setting";

	public static IEnumerable<string> Kinds => _Kinds.Keys;

	/// <summary>The controls that the entries of a kind stand for.</summary>
	public static IEnumerable<string> NamesOf(string kind) => _Kinds.TryGetValue(kind, out var groups) ? groups.SelectMany(static group => group).Select(static item => item.Name) : [];

	/// <summary>The entries of a menu.</summary>
	/// <param name="kind">Of what was clicked.</param>
	/// <param name="controls">Those of the page that have a name of this kind.</param>
	public static ImmutableArray<MenuEntry> For(string kind, IReadOnlyCollection<MenuControl> controls)
	{
		var entries = ImmutableArray.CreateBuilder<MenuEntry>();
		foreach (var group in _Kinds.GetValueOrDefault(kind) ?? [])
		{
			var isFirst = entries.Count > 0;
			foreach (var item in group)
			{
				List<MenuControl> found = [..controls.Where(control => control.Name == item.Name && (control.Why is null || !item.IsLeftOutWhenOff) && !(control.IsOn && item.IsLeftOutWhenOn))];
				foreach (var control in found)
				{
					var title = (found.Count > 1 ? item.TitleOfPart : null) ?? item.Title ?? control.Text;
					entries.Add(new(title.Replace("{0}", control.Part ?? control.Text), control, isFirst) { Mark = item.Mark });
					isFirst = false;
				}
			}
		}

		return entries.ToImmutable();
	}

	/// <summary>The next entry that can be used, around both ends. -1 if there is none.</summary>
	/// <param name="from">-1 before the first.</param>
	/// <param name="by">1 or -1.</param>
	public static int Step(ImmutableArray<MenuEntry> entries, int from, int by)
	{
		var at = from < 0 && by < 0 ? 0 : from;
		for (var tries = 0; tries < entries.Length; tries++)
		{
			at = (at + by + entries.Length) % entries.Length;
			if (entries[at].Why is null)
			{
				return at;
			}
		}

		return -1;
	}

	/// <summary>The next entry that starts with a letter, after this one or from the start. This one if there is none.</summary>
	public static int Find(ImmutableArray<MenuEntry> entries, int from, string letter)
	{
		for (var next = 1; next <= entries.Length; next++)
		{
			var at = (from + next + entries.Length) % entries.Length;
			if (entries[at].Why is null && entries[at].Title.StartsWith(letter, StringComparison.CurrentCultureIgnoreCase))
			{
				return at;
			}
		}

		return from;
	}
}
