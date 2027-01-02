using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Everything that can be done on the page now, as actions for the search. They are read from the page itself: each
/// button, link, field and choice is one, so there is no list that a new control could be missing from. An action
/// does just what a click on its control does.
/// <list type="bullet">
/// <item><c>data-action</c>: what the control does, in words that are clear without seeing where it is. For a select,
/// what it chooses, and its options can have one of their own. Not set: its label. Empty: it is no action, for example because it is on already.</item>
/// <item><c>data-about</c>, on it or around it: what it acts on.</item>
/// <item><c>data-why</c>, on it or around it: why it is disabled.</item>
/// <item><c>data-anywhere</c>, on it or around it: it isn't about what is selected, although it is in the middle of the page.</item>
/// </list>
/// Its shortcut comes from its tooltip, see <see cref="ActionNames.KeysOf"/>.
/// </summary>
public static class PageActions
{
	private const string Unclear = "can’t be used now";

	// The lines of the lists are places, which the search has anyway. The details are for the selected one.
	private const string Controls = ":is(button, a[href], input, select, textarea):not(main .row, main .row *, .mode-row, [role=dialog] *, [data-action=\"\"])";

	private const string Modes = "#frame nav";

	// From the closest to what is selected to what is always there.
	private static readonly (string Within, bool IsHere)[] Areas =
	[
		("#frame aside", true), ("#frame main", true), (Modes, true), ("#frame > .br-bar, #frame > .br-changes", false), ("#frame > .pc", false), ("#frame > .settings-page", false), ("#frame > .toasts", false), ("#frame > header", false),
	];

	public static List<SearchItem> Of(IJSRuntime js, ModesColumn modes)
	{
		var items = new List<SearchItem>();
		if (js is not IJSInProcessRuntime browser)
		{
			return items;
		}

		foreach (var (within, isHere) in Areas)
		{
			foreach (var root in within.Split(", "))
			{
				using var controls = browser.Invoke<IJSInProcessObjectReference>("document.querySelectorAll", $"{root} {Controls}");
				var count = controls.GetValue<int>("length");
				for (var number = 0; number < count; number++)
				{
					using var control = controls.Invoke<IJSInProcessObjectReference>("item", number);
					if (CanUse(browser, control, within, modes))
					{
						var isAnywhere = !isHere || Around(control, "data-anywhere") is not null;
						items.AddRange(Read(js, control, modes).Select(item => item with { IsHere = !isAnywhere }));
					}
				}
			}
		}

		// The same place can be a link more than once.
		return [..items.DistinctBy(static item => item.Place is null ? (item.Title, item.Detail) : (item.Title, string.Empty))];
	}

	private static IEnumerable<SearchItem> Read(IJSRuntime js, IJSInProcessObjectReference control, ModesColumn modes)
	{
		var tag = control.GetValue<string>("tagName");
		var type = tag == "INPUT" ? control.GetValue<string>("type") : null;
		var name = Attribute(control, "data-action");
		var about = Around(control, "data-about") ?? string.Empty;
		var why = WhyNot(control);
		var keys = Keys(control);
		switch (tag)
		{
			case "A":
				if (PlaceUrl.Read(Attribute(control, "href")!).Place is { } place)
				{
					yield return new(SearchGroup.Actions, name ?? $"Go to {Text(control)}", about) { Place = place };
				}

				break;
			case "BUTTON":
				yield return Item(name ?? Attribute(control, "aria-label") ?? Text(control), Click);
				break;
			case "SELECT":
				name ??= Label(control);
				var choices = why is null ? Choices(control, "option") : [];
				if (choices.Count is 0 or > ActionNames.MaxChoices)
				{
					yield return Item(ActionNames.Choose(name), Focus);
					// Of a long list, those with a name of their own, if they are few.
					choices = why is null ? Choices(control, "option[data-action]") : [];
				}


				foreach (var (choice, own, value) in choices)
				{
					yield return Item(own ?? ActionNames.Set(name, choice), select => Pick(js, select, value));
				}

				break;
			default:
				if (type is "checkbox")
				{
					yield return Item(name ?? ActionNames.Toggle(Label(control), control.GetValue<bool>("checked")), Click);
				}
				else if (type is not ("file" or "hidden"))
				{
					yield return Item(name ?? ActionNames.Edit(Label(control)), type == "range" ? Focus : Select);
				}

				break;
		}

		SearchItem Item(string title, Action<IJSInProcessObjectReference> action) => new(SearchGroup.Actions, title, about)
		{
			Also = $"{title} {about}",
			Keys = keys,
			Disabled = why,
			Run = () =>
			{
				Run(js, title, about, action, modes);
				return Task.CompletedTask;
			},
		};
	}

	/// <summary>The controls that the entries of a menu stand for, see <see cref="Menus"/>.</summary>
	/// <param name="within">See <see cref="MenuControl.Within"/>.</param>
	public static List<MenuControl> MenuControls(IJSRuntime js, IEnumerable<string> names, string? within = null)
	{
		var found = new List<MenuControl>();
		foreach (var name in names)
		{
			using var controls = WithName(js, name, within);
			var count = controls.GetValue<int>("length");
			for (var index = 0; index < count; index++)
			{
				using var control = controls.Invoke<IJSInProcessObjectReference>("item", index);
				found.Add(new(name, Text(control))
				{
					Index = index,
					Within = within,
					Part = Attribute(control, Menus.PartIs),
					Why = WhyNot(control),
					Keys = Keys(control),
					IsOn = control.Invoke<bool>("matches", "[aria-pressed=true], [aria-checked=true], :checked"),
				});
			}
		}

		return found;
	}

	/// <summary>
	/// Does what the control does. It doesn't get the focus for that unless it is a field: the list keeps it, so that the
	/// keys go on there.
	/// </summary>
	public static void Run(IJSRuntime js, MenuControl entry, ModesColumn modes)
	{
		using var controls = WithName(js, entry.Name, entry.Within);
		using var control = controls.Invoke<IJSInProcessObjectReference?>("item", entry.Index);
		if (control is null || WhyNot(control) is not null || Attribute(control, Menus.PartIs) != entry.Part)
		{
			return;
		}

		modes.ShowFor(control);
		if (control.Invoke<bool>("matches", "input:not([type=checkbox], [type=radio])"))
		{
			Select(control);
		}
		else if (control.GetValue<string>("tagName") == "OPTION")
		{
			using var select = control.Invoke<IJSInProcessObjectReference>("closest", "select");
			Choose(js, select, control.GetValue<string>("value"));
		}
		else
		{
			control.InvokeVoid("click");
		}
	}

	private static IJSInProcessObjectReference WithName(IJSRuntime js, string name, string? within) =>
		((IJSInProcessRuntime)js).Invoke<IJSInProcessObjectReference>("document.querySelectorAll", $"#frame {(within is null ? null : $"[id=\"{within}\"] ")}[{Menus.Is}=\"{name}\"]");

	private static string? WhyNot(IJSInProcessObjectReference control) =>
		control.GetValue<string>("tagName") != "A" && control.GetValue<bool>("disabled") ? Around(control, "data-why") ?? Unclear : null;

	private static string? Keys(IJSInProcessObjectReference control) => ActionNames.KeysOf(Attribute(control, "title") ?? Attribute(control, TipBox.Taken));

	/// <summary>
	/// Looks for the control again, because the page can have replaced it since. Nothing happens if it is gone.
	/// </summary>
	private static void Run(IJSRuntime js, string title, string about, Action<IJSInProcessObjectReference> action, ModesColumn modes)
	{
		foreach (var (within, _) in Areas)
		{
			foreach (var root in within.Split(", "))
			{
				using var controls = ((IJSInProcessRuntime)js).Invoke<IJSInProcessObjectReference>("document.querySelectorAll", $"{root} {Controls}");
				var count = controls.GetValue<int>("length");
				for (var number = 0; number < count; number++)
				{
					using var control = controls.Invoke<IJSInProcessObjectReference>("item", number);
					if (CanUse((IJSInProcessRuntime)js, control, within, modes) && Read(js, control, modes).Any(item => item.Title == title && item.Detail == about && item.Disabled is null))
					{
						modes.ShowFor(control);
						action(control);
						return;
					}
				}
			}
		}
	}

	/// <summary>Whether the control is shown, or in the modes that are hidden while the rest of the page is shown.</summary>
	private static bool CanUse(IJSInProcessRuntime browser, IJSInProcessObjectReference control, string within, ModesColumn modes)
	{
		if (within != Modes || !modes.IsHidden)
		{
			return control.Invoke<bool>("checkVisibility");
		}

		using var page = browser.Invoke<IJSInProcessObjectReference>("document.getElementById", DetailsSplit.RowId);
		return page.Invoke<bool>("checkVisibility");
	}

	// As if it was clicked by hand: a picker gives the focus back to what had it.
	private static void Click(IJSInProcessObjectReference control)
	{
		control.InvokeVoid("focus");
		control.InvokeVoid("click");
	}

	private static void Focus(IJSInProcessObjectReference control) => control.InvokeVoid("focus");

	private static void Select(IJSInProcessObjectReference control)
	{
		control.InvokeVoid("focus");
		control.InvokeVoid("select");
	}

	private static void Pick(IJSRuntime js, IJSInProcessObjectReference select, string value)
	{
		select.InvokeVoid("focus");
		Choose(js, select, value);
	}

	private static void Choose(IJSRuntime js, IJSInProcessObjectReference select, string value)
	{
		select.SetValue("value", value);
		using var change = ((IJSInProcessRuntime)js).InvokeConstructor("Event", "change", new Dictionary<string, bool> { ["bubbles"] = true });
		select.Invoke<bool>("dispatchEvent", change);
	}

	/// <summary>All but the one that is chosen.</summary>
	private static List<(string Text, string? Name, string Value)> Choices(IJSInProcessObjectReference select, string which)
	{
		var choices = new List<(string, string?, string)>();
		using var options = select.Invoke<IJSInProcessObjectReference>("querySelectorAll", which);
		var count = options.GetValue<int>("length");
		if (count > ActionNames.MaxChoices + 1)
		{
			return choices;
		}

		for (var number = 0; number < count; number++)
		{
			using var option = options.Invoke<IJSInProcessObjectReference>("item", number);
			if (!option.GetValue<bool>("selected") && !option.GetValue<bool>("disabled"))
			{
				choices.Add((option.GetValue<string>("text"), Attribute(option, "data-action"), option.GetValue<string>("value")));
			}
		}

		return choices;
	}

	private static string Label(IJSInProcessObjectReference field)
	{
		if (Attribute(field, "aria-label") is { } name)
		{
			return name;
		}

		using var labels = field.GetValue<IJSInProcessObjectReference?>("labels");
		using var label = labels?.GetValue<int>("length") > 0 ? labels.Invoke<IJSInProcessObjectReference>("item", 0) : null;

		// The choices of a select are in the label around it too.
		using var span = label?.Invoke<IJSInProcessObjectReference?>("querySelector", "span");
		return (span ?? label) is { } text ? Text(text) : Attribute(field, "title") ?? "field";
	}

	private static string Text(IJSInProcessObjectReference element) => element.GetValue<string>("textContent").Trim();

	private static string? Attribute(IJSInProcessObjectReference element, string name) => element.Invoke<string?>("getAttribute", name);

	private static string? Around(IJSInProcessObjectReference element, string name)
	{
		using var found = element.Invoke<IJSInProcessObjectReference?>("closest", $"[{name}]");
		return found is null ? null : Attribute(found, name);
	}
}
