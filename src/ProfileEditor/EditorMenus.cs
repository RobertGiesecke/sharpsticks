using System.Collections.Immutable;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

// The menus of a right-click, of the menu key and of a long press. What is in them is in Menus.
public partial class Editor
{
	/// <summary>The browser has the better menu for these: to paste, to correct a word, to copy what is selected.</summary>
	private const string KeepsBrowserMenu = "input:not([type=checkbox], [type=radio], [type=range]), textarea, select, [contenteditable], [role=dialog], [role=dialog] *";


	/// <param name="Id">Another one is another menu, also at the same place.</param>
	private sealed record OpenMenu(int Id, string Kind, ImmutableArray<MenuEntry> Entries, double X, double Y)
	{
		/// <summary>See <see cref="MenuControl.Within"/>.</summary>
		public string? Within { get; init; }

		/// <summary>For a screen reader.</summary>
		public string Label => Kind == "setting" ? "Menu of the field" : $"Menu of the selected {Kind switch { "control" => "line", "now" => "state", _ => Kind }}";
	}

	private OpenMenu? _Menu;
	private int _Menus;

	/// <summary>What the entries for a version say is known only once the app has sent it.</summary>
	private VersionsView? _MenuVersions;

	private EventCallback<MouseEventArgs> RootMenu => new(Quiet.Instance, (Func<MouseEventArgs, Task>)OnMenuAsync);

	private EventCallback<MouseEventArgs> MainClick => new(Quiet.Instance, (Action)(() => ShowDetailsOf(".row")));

	private EventCallback<KeyboardEventArgs> MainKey => new(Quiet.Instance, (Action<KeyboardEventArgs>)(args =>
	{
		if (args is { Key: "ArrowUp" or "ArrowDown", CtrlKey: false, AltKey: false })
		{
			ShowDetailsOf("[tabindex='0']");
		}
	}));

	/// <summary>Whoever goes to a line of a list wants to see its details. The list of problems is where they are, also if the line was selected before.</summary>
	/// <param name="what">Where the event has to come from.</param>
	private void ShowDetailsOf(string what)
	{
		if (!_ShowProblems)
		{
			return;
		}

		using var target = ModeDom.EventTarget((IJSInProcessRuntime)Js);
		using var line = target?.Invoke<IJSInProcessObjectReference?>("closest", what);
		if (line is not null)
		{
			_ShowProblems = false;
			StateHasChanged();
		}
	}

	/// <summary>
	/// Selects what was clicked, as a click does, and opens its menu. Whatever has none keeps the menu of the browser.
	/// </summary>
	private async Task OnMenuAsync(MouseEventArgs args)
	{
		var browser = (IJSInProcessRuntime)Js;
		using var target = ModeDom.EventTarget(browser);
		if (_Work is null || target is null)
		{
			return;
		}

		if (target.Invoke<bool>("matches", "[role=menu], [role=menu] *"))
		{
			// The menu key again, or the right button on an entry.
			ModeDom.PreventDefault(Js);
			return;
		}

		if (target.Invoke<bool>("matches", KeepsBrowserMenu) || IsSelectedText(browser, target))
		{
			return;
		}

		var (x, y) = (args.ClientX, args.ClientY);
		var row = target.Invoke<IJSInProcessObjectReference?>("closest", $"[{Menus.Of}]");
		if (row is null && args.Button != 2 && PointerOf(browser) is not ("touch" or "pen"))
		{
			// From the keyboard, where the list has the focus and not its row.
			row = target.Invoke<IJSInProcessObjectReference?>("querySelector", $"[{Menus.Of}].on");
			if (row is not null)
			{
				var box = row.Invoke<System.Text.Json.JsonElement>("getBoundingClientRect");
				(x, y) = (box.GetProperty("left").GetDouble() + 60.0, box.GetProperty("bottom").GetDouble());
			}
		}

		if (row is null)
		{
			return;
		}

		ModeDom.PreventDefault(Js);
		using (row)
		{
			var kind = row.Invoke<string>("getAttribute", Menus.Of);
			_Cards.Close();
			_Tips?.Hide();
			// The browser reports the click that selects the row only once this has returned.
			await Task.Yield();
			if (row.Invoke<bool>("matches", ".row:not(.on)") && !row.Invoke<bool>("matches", "[data-menu-keeps]"))
			{
				row.InvokeVoid("click");
				// Some lists select only after a moment. The menu is about what is selected, so without that there is none.
				for (var tries = 0; !row.Invoke<bool>("matches", ".on"); tries++)
				{
					if (tries == 50)
					{
						return;
					}

					await Task.Delay(TimeSpan.FromMilliseconds(10), Clock);
				}
			}

			using var list = row.Invoke<IJSInProcessObjectReference?>("closest", "[tabindex='0']");
			list?.InvokeVoid("focus", new Dictionary<string, bool> { ["preventScroll"] = true });
			if (_ShowProblems && target.Invoke<bool>("matches", "main *"))
			{
				// The list of problems is where the details are, and with them the controls that the entries stand for.
				_ShowProblems = false;
				StateHasChanged();
			}

			await Task.Yield();
			ShowMenu(kind, Menus.HasOwnControls(kind) ? row.GetValue<string>("id") : null, x, y);
		}
	}

	/// <summary>The same menu with a plain click, below what was clicked.</summary>
	/// <param name="owner">The id of what has the menu.</param>
	/// <param name="anchor">The id of what was clicked.</param>
	private async Task OpenMenuAsync(string owner, string anchor)
	{
		if (_Work is null || ModeDom.Box(Js, anchor) is not { } box)
		{
			return;
		}

		_Cards.Close();
		_Tips?.Hide();
		await Task.Yield();
		ShowMenu("setting", owner, box.Left, box.Bottom);
	}

	private void ShowMenu(string kind, string? within, double x, double y)
	{
		var entries = MenuEntries(kind, within);
		if (entries.IsEmpty)
		{
			return;
		}

		KeepFocus();
		_Menu = new(++_Menus, kind, entries, x, y) { Within = within };
		_MenuVersions = VersionsView.Of(_Work!);
		_MenuVersions.Changed += OnMenuVersions;
		StateHasChanged();
	}

	private ImmutableArray<MenuEntry> MenuEntries(string kind, string? within = null)
	{
		MenuControl[] commands = [..MenuCommands(kind)];
		return Menus.For(kind, [..PageActions.MenuControls(Js, Menus.NamesOf(kind).Except(commands.Select(static command => command.Name)), within), ..commands]);
	}

	private async void OnMenuVersions()
	{
		// The page shows it first.
		await Task.Yield();
		if (_Menu is { } menu && MenuEntries(menu.Kind, menu.Within) is { IsEmpty: false } entries && !entries.SequenceEqual(menu.Entries))
		{
			_Menu = menu with { Entries = entries };
			StateHasChanged();
		}
	}

	/// <summary>Without giving the focus back, because the page goes on with something else.</summary>
	private void DropMenu()
	{
		_Menu = null;
		if (_MenuVersions is not null)
		{
			_MenuVersions.Changed -= OnMenuVersions;
			_MenuVersions = null;
		}
	}

	/// <summary>What works on the selected row but has no control on the page, or a disabled one.</summary>
	private IEnumerable<MenuControl> MenuCommands(string kind)
	{
		if (kind == "control" && RenameSelected() is { } rename)
		{
			yield return new(Menus.RenameControl, rename.Title) { Why = rename.Disabled, Keys = rename.Keys };
		}

		if (kind == "route" && RenameElsewhere() is { } elsewhere)
		{
			yield return new(Menus.RenameRoute, elsewhere.Title) { Keys = elsewhere.Keys };
		}

		if (kind == "modifier" && _Work is { } work && ShownModifier(work) is { } modifier)
		{
			yield return new(Menus.GoToUse, "Go to a route that uses it") { Why = ModifierUses.RouteOf(work, modifier) is null ? "no route uses it" : null };
		}
	}

	private void CloseMenu()
	{
		if (_Menu is not null)
		{
			DropMenu();
			ReturnFocus();
			StateHasChanged();
		}
	}

	private async Task RunMenuAsync(MenuEntry entry)
	{
		CloseMenu();
		// First the menu has to be gone and the focus back in the list, because a picker opens over that.
		await Task.Yield();
		if (entry.Control.Name == Menus.RenameControl)
		{
			await (RenameSelected()?.Run?.Invoke() ?? Task.CompletedTask);
		}
		else if (entry.Control.Name == Menus.RenameRoute && RenameElsewhere()?.Run is { } rename)
		{
			await rename();
		}
		else if (entry.Control.Name == Menus.GoToUse && _Work is { } work && ShownModifier(work) is { } modifier && ModifierUses.RouteOf(work, modifier) is { } route)
		{
			await GoAsync(ModifierUses.PlaceOf(work, route, modifier));
		}
		else
		{
			PageActions.Run(Js, entry.Control, _Modes);
		}
	}

	/// <summary>What the event came from. Not reliable for the keyboard: Edge says "mouse" there.</summary>
	private static string? PointerOf(IJSInProcessRuntime browser)
	{
		using var current = browser.GetValue<IJSInProcessObjectReference?>("window.event");
		return current?.GetValue<string?>("pointerType");
	}

	private static bool IsSelectedText(IJSInProcessRuntime browser, IJSInProcessObjectReference target)
	{
		using var selection = browser.Invoke<IJSInProcessObjectReference?>("getSelection");
		return selection?.GetValue<bool>("isCollapsed") == false && selection.Invoke<bool>("containsNode", target, true);
	}
}
