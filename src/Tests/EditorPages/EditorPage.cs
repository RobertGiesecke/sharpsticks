// BL0006, BL0016: this takes the place of the browser.
#pragma warning disable BL0006, BL0016

using System.Diagnostics;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// The whole editor page without a browser. It takes clicks and keys as a browser would give them, and shows what is in the
/// page then. For what a click changes, not for how it looks: there is no layout and no CSS, see <see cref="FakeBrowser"/>.
/// </summary>
/// <remarks>
/// <code>
/// await using var page = await EditorPage.OpenAsync(EditorProfiles.Flight);   // the first profile is shown
/// await page.ClickAsync("[data-mode=landing]");
/// await page.TypeAsync("yaw");                                                // where the focus is
/// await page.PressAsync("Enter");
/// Assert.Equal("Landing", page.Text("#routes-mode"));
/// </code>
/// Each call returns when the page has done all it does at once. What it does later, such as opening a card or saving a
/// second after an edit, comes when the test lets that time pass: <see cref="PassAsync"/>, or <see cref="UntilAsync"/> for what
/// also needs the app. Nothing really waits, so give the page's own waits its clock (TimeProvider) and not Task.Delay alone.
/// An element shows the page as it was when it was asked for, so ask again after each step. What a component throws, a
/// selector that <see cref="Selector"/> can't read and a call that <see cref="FakeBrowser"/> doesn't know all fail the test.
/// Add what is missing there. Dragging, scrolling, widths and what covers what need a script in a real browser.
/// </remarks>
internal sealed class EditorPage : IAsyncDisposable
{
	/// <summary>Makes components as Blazor does without one, and counts them.</summary>
	private sealed class CountingActivator : IComponentActivator
	{
		public Dictionary<Type, int> Counts { get; } = [];

		public IComponent CreateInstance(Type componentType)
		{
			Counts[componentType] = Counts.GetValueOrDefault(componentType) + 1;
			return (IComponent)Activator.CreateInstance(componentType)!;
		}
	}

	private static readonly TimeSpan _Patience = TimeSpan.FromSeconds(10);

	/// <summary>The clock of the page goes on by so many milliseconds at once.</summary>
	private const int Step = 50;

	private readonly FakeBrowser _Browser = new();
	private readonly ManualTimers _Clock = new();
	private readonly CountingActivator _Made = new();
	private SharedDevices _Devices = new();
	private readonly CustomNames.OfPage _Names = new();
	private readonly ProfileNames _Profiles = new();
	private readonly ServiceProvider _Services;
	private PageRenderer _Renderer = null!;

	private EditorPage(EditorHost host)
	{
		Host = host;
		_Browser.PictureFiles = host.Pictures;
		_Browser.Packages = host.Packages;
		_Browser.Sounds = new(host.Sounds);
		_Services = new ServiceCollection().AddSingleton<IJSRuntime>(_Browser).AddSingleton<NavigationManager>(_Browser.Navigation)
			.AddSingleton<TimeProvider>(_Clock).AddSingleton<IComponentActivator>(_Made).BuildServiceProvider();
	}

	public EditorHost Host { get; }

	/// <summary>Opens the first of the profiles.</summary>
	public static Task<EditorPage> OpenAsync(params ProfileDocument[] profiles) => OpenAsync(new EditorHost(profiles));

	/// <param name="link">What the address says besides the key, such as "page=settings".</param>
	public static async Task<EditorPage> OpenAsync(EditorHost host, string? link = null)
	{
		var page = new EditorPage(host);
		if (link is not null)
		{
			page._Browser.Navigation.Open(link);
		}

		try
		{
			await page.ShowAsync();
			return page;
		}
		catch
		{
			// Nobody else has it yet.
			await page.DisposeAsync();
			throw;
		}
	}

	/// <summary>Loads the page again, as F5 does.</summary>
	public async Task ReloadAsync()
	{
		await _Renderer.DisposeAsync();
		_Browser.Clear();
		_Devices = new();
		await ShowAsync();
	}

	private async Task ShowAsync()
	{
		_Browser.Renderer = _Renderer = new(_Services, _Browser);
		await DoAsync(() =>
		{
			// Some parts of the page go on for as long as it is open, so nobody waits for the end.
			_ = _Renderer.ShowAsync<Editor>(new() { [nameof(Editor.NewHost)] = (TimeProvider clock) => new HostConnection((_, _) => Task.FromResult(Host.Connect()), clock) });
			return Task.CompletedTask;
		});
		await UntilAsync(() => Has("#frame") || Has("#unread"));
	}

	private PageElement? _Seen;
	private PageElement Body => _Seen ?? Now();
	private PageElement Now() => _Renderer.Dispatcher.InvokeAsync(() => _Renderer.Page).GetAwaiter().GetResult();

	/// <summary>
	/// Asks something about the page as it is at one moment. Otherwise it can change between two looks, because messages of the
	/// app get to it while the test does nothing.
	/// </summary>
	public bool Look(Func<bool> question)
	{
		_Seen = Now();
		try
		{
			return question();
		}
		finally
		{
			_Seen = null;
		}
	}

	public IReadOnlyList<PageElement> All(string selector) => [..Body.All(selector)];
	public PageElement One(string selector) => Body.One(selector);
	public bool Has(string selector) => Body.Find(selector) is not null;
	public string Text(string selector) => One(selector).Text;
	public string? FocusedId => _Renderer.Dispatcher.InvokeAsync(() => _Browser.Focused).GetAwaiter().GetResult()?.Id;

	/// <summary>The components that were made since the page was opened, by their type.</summary>
	public IReadOnlyDictionary<Type, int> Made => _Made.Counts;

	/// <summary>The user scrolls a list. Nothing in here has a place, so that only matters to what works with the distance itself.</summary>
	/// <param name="selector">The list.</param>
	/// <param name="top">How far it is scrolled then, in pixels.</param>
	public Task ScrollAsync(string selector, double top) => DoAsync(() =>
	{
		var list = _Renderer.Page.One(selector).Path;
		_Browser.Scrolled[list] = top;
		return RaiseAsync(list, "onscroll", EventArgs.Empty);
	});

	/// <summary>What the browser shows as the address.</summary>
	public string Address => _Browser.Navigation.Uri;

	/// <summary>Says how far below the top of the window an element is, as if the pane around it had been scrolled. All others are at 0.</summary>
	public Task PlaceAsync(string selector, double top, double height = 0.0, double width = 0.0, double left = 0.0) => DoAsync(() =>
	{
		var path = _Renderer.Page.One(selector).Path;
		(_Browser.Tops[path], _Browser.Heights[path], _Browser.Widths[path], _Browser.Lefts[path]) = (top, height, width, left);
		return Task.CompletedTask;
	});

	/// <summary>The pointer moves over an element, without a button.</summary>
	/// <param name="x">Where it is in the window.</param>
	/// <param name="y">How far below the top of the window it is.</param>
	public Task PointAtAsync(string selector, double x, double y) => DoAsync(() =>
		RaiseAsync(_Renderer.Page.One(selector).Path, "onpointermove", new PointerEventArgs { Type = "pointermove", ClientX = x, ClientY = y }));

	/// <summary>A click at a place of an element. See <see cref="PointAtAsync"/>.</summary>
	public Task ClickAtAsync(string selector, double x, double y) => DoAsync(() =>
		RaiseAsync(_Renderer.Page.One(selector).Path, "onclick", new MouseEventArgs { Type = "click", Detail = 1, ClientX = x, ClientY = y }));

	/// <inheritdoc cref="PageRenderer.Rendered"/>
	public HashSet<int> Rendered => _Renderer.Rendered;

	/// <summary>One event of a drag with the left button.</summary>
	/// <param name="name">"down", "move" or "up".</param>
	/// <param name="y">How far below the top of the window the pointer is.</param>
	/// <param name="x">How far from its left side.</param>
	public Task PointerAsync(string selector, string name, double y, bool isCtrl = false, double x = 0.0) => DoAsync(() =>
	{
		var path = name is "move" or "up" && _Browser.Captured is { } captured ? captured : _Renderer.Page.One(selector).Path;
		if (name != "move")
		{
			_Browser.Captured = null;
		}

		return RaiseAsync(path, $"onpointer{name}", new PointerEventArgs { Type = $"pointer{name}", ClientX = x, ClientY = y, Buttons = name == "up" ? 0 : 1, CtrlKey = isCtrl });
	});

	/// <inheritdoc cref="PageNavigation.Open"/>
	public Task FollowAsync(string link) => DoAsync(() =>
	{
		_Browser.Navigation.Open(link);
		return Task.CompletedTask;
	});

	/// <inheritdoc cref="FakeBrowser.ResizePictures"/>
	public Task ResizePicturesAsync(double width, double height) => DoAsync(() =>
	{
		_Browser.ResizePictures(width, height);
		return Task.CompletedTask;
	});

	/// <summary>What the browser keeps for the page.</summary>
	public string? Local(string key) => _Browser.Local(key);

	/// <inheritdoc cref="FakeBrowser.Light"/>
	public double[][] PictureLight { set => _Browser.Light = value; }

	/// <inheritdoc cref="FakeBrowser.ClearPictures"/>
	public HashSet<string> ClearPictures => _Browser.ClearPictures;

	/// <inheritdoc cref="FakeBrowser.PictureClearsTo"/>
	public string? PictureClearsTo { set => _Browser.PictureClearsTo = value; }

	/// <inheritdoc cref="FakeBrowser.PictureCutsTo"/>
	public (string First, string Second)? PictureCutsTo { set => _Browser.PictureCutsTo = value; }

	/// <inheritdoc cref="FakeBrowser.PicturesAsked"/>
	public int PicturesAsked => _Browser.PicturesAsked;

	/// <inheritdoc cref="FakeBrowser.GivePicture"/>
	public Task GivePictureAsync(string file, bool isChosen = false) => DoAsync(() =>
	{
		_Browser.GivePicture(file, isChosen);
		return Task.CompletedTask;
	});

	/// <inheritdoc cref="FakeBrowser.Show"/>
	public Task ShowWindowAsync(bool isInFront) => DoAsync(() =>
	{
		_Browser.Show(isInFront);
		return Task.CompletedTask;
	});

	/// <inheritdoc cref="FakeBrowser.GiveFileAsync"/>
	public Task GiveFileAsync(string name, byte[] content) => DoAsync(() => _Browser.GiveFileAsync(name, content));

	/// <summary>The sounds that the page has played, by name, and how loud.</summary>
	public IReadOnlyList<(string Name, double Volume)> SoundsHeard => _Browser.Sounds.Heard;

	/// <inheritdoc cref="FakeBrowser.Downloads"/>
	public IReadOnlyList<(string Name, byte[] Content)> Downloads => _Browser.Downloads;

	/// <summary>The browser asks before the page is closed or loaded again.</summary>
	public bool AsksBeforeLeaving => _Browser.AsksBeforeLeaving;

	/// <inheritdoc cref="FakeBrowser.Reloads"/>
	public int Reloads => _Browser.Reloads;
	public int Prints => _Browser.Prints;

	/// <summary>The field's whole text is selected.</summary>
	public bool IsSelected(string selector) => One(selector).Path == _Browser.Selected;

	/// <summary>The page has handled the last key itself, so that the browser doesn't scroll for example.</summary>
	public bool HasTakenKey => _Browser.IsPrevented;

	public Task ClickAsync(string selector) => ClickAsync(One(selector));

	public Task ClickAsync(PageElement element) => DoAsync(() => ClickNowAsync(element, 1));

	/// <summary>Clicks while Shift is held.</summary>
	public Task ShiftClickAsync(PageElement element) => DoAsync(() => ClickNowAsync(element, 1, isShift: true));

	/// <summary>What was copied last.</summary>
	public string? Clipboard => _Browser.Clipboard;

	public Task DoubleClickAsync(string selector) => DoAsync(async () =>
	{
		var element = _Renderer.Page.One(selector);
		await ClickNowAsync(element, 1);
		await ClickNowAsync(element, 2);
		await RaiseAsync(element.Path, "ondblclick", new MouseEventArgs { Type = "dblclick", Detail = 2 });
	});

	private async Task ClickNowAsync(PageElement element, int times, bool isShift = false)
	{
		if ((element.Closest("button, input, select") ?? element).IsDisabled)
		{
			throw new InvalidOperationException($"{element} is disabled.");
		}

		// The pointer has to get there first, which can open and close things on its way.
		await HoverNowAsync(element);
		await RaiseAsync(element.Path, "onpointerdown", new PointerEventArgs { Type = "pointerdown", Buttons = 1 });
		await RaiseAsync(element.Path, "onmousedown", new MouseEventArgs { Type = "mousedown", Buttons = 1 });
		if (element.Closest("[__internal_preventDefault_onmousedown]") is null)
		{
			await FocusNowAsync(element.Closest("button, input, select, textarea, a[href], [tabindex]"));
		}

		await RaiseAsync(element.Path, "onpointerup", new PointerEventArgs { Type = "pointerup" });
		await RaiseAsync(element.Path, "onmouseup", new MouseEventArgs { Type = "mouseup" });
		await RaiseAsync(element.Path, "onclick", new MouseEventArgs { Type = "click", Detail = times, ShiftKey = isShift });
		if (element is { Tag: "input" } && element["type"] == "checkbox")
		{
			await RaiseAsync(element.Path, "onchange", new ChangeEventArgs { Value = !element.IsChecked });
		}
		else if (element is { Tag: "input", IsChecked: false } && element["type"] == "radio")
		{
			await RaiseAsync(element.Path, "onchange", new ChangeEventArgs { Value = element["value"] });
		}
	}

	/// <summary>Clicks with the right button, as Windows does: a menu that is open closes first.</summary>
	/// <returns>See <see cref="Menu"/>. If that is empty, <see cref="HasTakenKey"/> says whether the browser shows its own.</returns>
	public Task<string[]> MenuAsync(string selector) => MenuAsync(One(selector));

	public async Task<string[]> MenuAsync(PageElement element)
	{
		await DoAsync(async () =>
		{
			if (_Renderer.Page.Find("#menu-back") is { } back)
			{
				await RaiseAsync(back.Path, "onpointerdown", new PointerEventArgs { Type = "pointerdown", Button = 2, Buttons = 2 });
			}
		});
		await DoAsync(async () =>
		{
			await HoverNowAsync(element);
			await RaiseAsync(element.Path, "onpointerdown", new PointerEventArgs { Type = "pointerdown", Button = 2, Buttons = 2 });
			await RaiseAsync(element.Path, "onmousedown", new MouseEventArgs { Type = "mousedown", Button = 2, Buttons = 2 });
			await FocusNowAsync(element.Closest("button, input, select, textarea, a[href], [tabindex]"));
			await RaiseAsync(element.Path, "onpointerup", new PointerEventArgs { Type = "pointerup", Button = 2 });
			await RaiseAsync(element.Path, "onmouseup", new MouseEventArgs { Type = "mouseup", Button = 2 });
			_Browser.IsPrevented = false;
			await RaiseAsync(element.Path, "oncontextmenu", new MouseEventArgs { Type = "contextmenu", Button = 2 });
		});
		// Some lists select a row only after a moment.
		await PassAsync(100);
		return Menu;
	}

	/// <summary>The entries of the open menu, such as "/ ✓ Rename [F2] (Why it is dimmed.)". The slash starts a group. Empty without a menu.</summary>
	public string[] Menu =>
	[
		..All("#menu .menu-item").Select(static entry => (entry.HasClass("menu-group") ? "/ " : null) + (entry.One(".menu-mark").Text is { Length: > 0 } mark ? $"{mark} " : null) + entry.One(".nm").Text
			+ (entry.One(".m").Text is { Length: > 0 } keys ? $" [{keys}]" : null) + (entry.Has("aria-disabled") ? $" ({entry["title"] ?? entry["aria-description"]})" : null)),
	];

	/// <summary>Clicks an entry of the open menu.</summary>
	public Task ChooseInMenuAsync(string title) => ClickAsync(All("#menu .menu-item").Single(entry => entry.One(".nm").Text == title));

	public Task FocusAsync(string selector) => FocusAsync(One(selector));

	public Task FocusAsync(PageElement element) => DoAsync(() =>
	{
		_Browser.Focus(element);
		return Task.CompletedTask;
	});

	/// <summary>The page hears of the new focus before anything else happens there. Otherwise it would think that the field where a text was just typed has been left.</summary>
	private Task FocusNowAsync(PageElement? element)
	{
		_Browser.Focus(element);
		return RaiseCausedAsync();
	}

	/// <summary>Chooses an option of a select by its text.</summary>
	public Task ChooseAsync(string selector, string text) => ChooseAsync(One(selector), text);

	/// <inheritdoc cref="ChooseAsync(string, string)"/>
	public Task ChooseAsync(PageElement select, string text) => DoAsync(async () =>
	{
		var option = select.All("option").FirstOrDefault(option => option.Text == text) ?? throw new InvalidOperationException($"“{text}” is no option of {select}.");
		await FocusNowAsync(select);
		await RaiseAsync(select.Path, "onchange", new ChangeEventArgs { Value = option["value"] ?? option.Text });
	});

	/// <summary>Presses keys one after the other where the focus is, such as "ArrowDown", "a", "Shift+Tab" or "Ctrl+k".</summary>
	public async Task PressAsync(params string[] keys)
	{
		foreach (var key in keys)
		{
			// The last one can be a plus itself.
			var end = key.LastIndexOf('+', Math.Max(0, key.Length - 2));
			string[] held = end > 0 ? key[..end].Split('+') : [];
			await PressAsync(new KeyboardEventArgs { Key = key[(end > 0 ? end + 1 : 0)..], CtrlKey = held.Contains("Ctrl"), ShiftKey = held.Contains("Shift"), AltKey = held.Contains("Alt") });
		}
	}

	/// <summary>Types a text where the focus is.</summary>
	public Task TypeAsync(string text) => PressAsync([..text.Select(static letter => letter.ToString())]);

	/// <summary>A key goes up. The others only go down, because the page asks for it in one place only.</summary>
	public Task ReleaseAsync(string key) => DoAsync(() =>
		_Browser.Focused is { } target ? RaiseAsync(target.Path, "onkeyup", new KeyboardEventArgs { Type = "keyup", Key = key }) : Task.CompletedTask);

	public Task PressAsync(KeyboardEventArgs args) => DoAsync(async () =>
	{
		args.Type = "keydown";
		_Browser.IsPrevented = false;
		if (_Browser.Focused is not { } target)
		{
			// The page hears nothing of what goes to the body.
			return;
		}

		await RaiseAsync(target.Path, "onkeydown", args);
		if (!_Browser.IsPrevented && args is { CtrlKey: true, AltKey: false, Key: "z" or "Z" or "y" } && target.Tag is "input" or "textarea")
		{
			await TakeBackAsync(target, args.Key == "z" && !args.ShiftKey ? -1 : 1);
			return;
		}

		if (_Browser.IsPrevented || args.CtrlKey || args.AltKey || args.MetaKey)
		{
			return;
		}

		var isText = target.Tag == "textarea" || target.Tag == "input" && target["type"] is null or "text" or "search";
		switch (args.Key)
		{
			case "ContextMenu":
			case "F10" when args.ShiftKey:
				await RaiseAsync(target.Path, "oncontextmenu", new MouseEventArgs { Type = "contextmenu" });
				break;
			case "Enter" when target.Tag is "button" or "a":
			case " " when target.Tag == "button":
				await RaiseAsync(target.Path, "onclick", new MouseEventArgs { Type = "click" });
				break;
			case " " when target["type"] is "checkbox" or "radio":
				await RaiseAsync(target.Path, "onclick", new MouseEventArgs { Type = "click" });
				await RaiseAsync(target.Path, "onchange", new ChangeEventArgs { Value = !target.IsChecked });
				break;
			case "ArrowRight" or "ArrowUp" or "ArrowLeft" or "ArrowDown" when target["type"] == "range":
				// The browser moves the slider itself, and the page can then put another value there.
				await InputAsync(target, SliderAfter(target, args.Key is "ArrowRight" or "ArrowUp" ? 1.0 : -1.0));
				await LeaveFieldAsync(target);
				await RaiseAsync(target.Path, "onkeyup", new KeyboardEventArgs { Type = "keyup", Key = args.Key });
				break;
			case "Enter" when isText:
				await LeaveFieldAsync(target);
				break;
			case "Tab":
				await LeaveFieldAsync(target);
				// The page may have moved the focus on this key, and the browser goes on from there.
				_Browser.Focus(Next(_Browser.Focused ?? target, args.ShiftKey));
				break;
			case { Length: 1 } letter when isText:
				await ReplaceAsync(target, letter);
				break;
			case "Backspace" when isText && ValueOf(target) is { Length: > 0 } text:
				if (_Browser.RangeIn(target) is var (from, to) && from == to)
				{
					if (from == 0)
					{
						break;
					}

					_Browser.Selected = null;
					_Browser.Range = (target.Path, from - 1, to);
				}

				await ReplaceAsync(target, string.Empty);
				break;
		}
	});

	/// <summary>Types something where the caret is, or in place of what is selected.</summary>
	private Task ReplaceAsync(PageElement field, string typed)
	{
		var (text, (from, to)) = (ValueOf(field), _Browser.RangeIn(_Renderer.At(field.Path)!));
		_Browser.Range = to == text.Length ? null : (field.Path, from + typed.Length, from + typed.Length);
		return InputAsync(field, text[..from] + typed + text[to..]);
	}

	/// <summary>Clicks between two letters of a field.</summary>
	public async Task ClickAtAsync(string selector, int caret)
	{
		_Browser.Selected = null;
		_Browser.Range = (One(selector).Path, caret, caret);
		await ClickAsync(selector);
	}

	/// <summary>What is selected in a field.</summary>
	public (int From, int To) RangeIn(string selector) => _Browser.RangeIn(One(selector));

	private string SliderAfter(PageElement slider, double direction)
	{
		double Read(string? text, double otherwise) => double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : otherwise;
		var value = Read(ValueOf(slider), 0.0) + direction * Read(slider["step"], 1.0);
		return Math.Clamp(value, Read(slider["min"], 0.0), Read(slider["max"], 100.0)).ToString(System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>Where Tab goes: in the order of the page. That some of it may be hidden isn't known here.</summary>
	private PageElement? Next(PageElement from, bool isBack)
	{
		List<PageElement> stops = [.._Renderer.Page.Descendants.Where(element => element.Path == from.Path
			|| !element.IsDisabled && element["tabindex"] != "-1" && (element["tabindex"] is not null || element.Tag is "button" or "input" or "select" or "textarea" || element is { Tag: "a" } && element["href"] is not null))];
		return stops.ElementAtOrDefault(stops.FindIndex(element => element.Path == from.Path) + (isBack ? -1 : 1));
	}

	private ElementPath? _Typed;

	private string ValueOf(PageElement field) => _Renderer.At(field.Path)!.Value;

	private Task InputAsync(PageElement field, string text)
	{
		var before = ValueOf(field);
		if (!_Texts.TryGetValue(field.Path, out var known) || known.All[known.At] != before)
		{
			// The page has put another text there, and with that the browser forgets what was typed.
			known = ([before], 0);
		}

		// What is typed without a break is taken back at once.
		var kept = _Typed == field.Path && known.At > 0 ? known.At : known.At + 1;
		_Texts[field.Path] = ([..known.All.Take(kept), text], kept);
		return PutAsync(field, text);
	}

	private Task PutAsync(PageElement field, string text)
	{
		(_Browser.Selected, _Typed) = (null, field.Path);
		_Browser.Type(field, text);
		return RaiseAsync(field.Path, "oninput", new ChangeEventArgs { Value = text });
	}

	// The browser's own undo for each field.
	private readonly Dictionary<ElementPath, (string[] All, int At)> _Texts = [];

	private async Task TakeBackAsync(PageElement field, int step)
	{
		if (_Texts.TryGetValue(field.Path, out var known) && known.All[known.At] == ValueOf(field) && known.All.ElementAtOrDefault(known.At + step) is { } text)
		{
			_Texts[field.Path] = (known.All, known.At + step);
			await PutAsync(field, text);
		}
	}

	private async Task LeaveFieldAsync(PageElement field)
	{
		if (_Typed == field.Path)
		{
			_Typed = null;
			// The key itself can have taken the field out of the page.
			if (_Renderer.At(field.Path) is { } now)
			{
				await RaiseAsync(field.Path, "onchange", new ChangeEventArgs { Value = now.Value });
				_Browser.Settle(field.Path);
			}
		}
	}

	/// <summary>Lets time pass for the page, without waiting for it.</summary>
	public async Task PassAsync(int milliseconds)
	{
		// In steps, because what happens at one time can start the wait for the next.
		for (var left = milliseconds; left > 0; left -= Step)
		{
			await DoAsync(() =>
			{
				_Clock.Pass(TimeSpan.FromMilliseconds(Math.Min(left, Step)));
				return Task.CompletedTask;
			});
		}
	}

	/// <summary>Moves the pointer onto an element. Null moves it off the page.</summary>
	public Task HoverAsync(string? selector) => HoverAsync(selector is null ? null : One(selector));

	public Task HoverAsync(PageElement? element) => DoAsync(() => HoverNowAsync(element));

	private async Task HoverNowAsync(PageElement? element)
	{
		var before = Around(_Browser.Hovered);
		var now = Around(element);
		_Browser.Hovered = element;
		foreach (var left in before.Where(old => now.TrueForAll(other => other.Path != old.Path)))
		{
			await RaiseAsync(left.Path, "onpointerleave", new PointerEventArgs { Type = "pointerleave" });
			await RaiseAsync(left.Path, "onmouseleave", new MouseEventArgs { Type = "mouseleave" });
		}

		foreach (var entered in now.Where(other => before.TrueForAll(old => old.Path != other.Path)).Reverse())
		{
			await RaiseAsync(entered.Path, "onpointerenter", new PointerEventArgs { Type = "pointerenter" });
			await RaiseAsync(entered.Path, "onmouseenter", new MouseEventArgs { Type = "mouseenter" });
		}

		if (element is not null)
		{
			await RaiseAsync(element.Path, "onmouseover", new MouseEventArgs { Type = "mouseover" });
		}

		static List<PageElement> Around(PageElement? inner)
		{
			var all = new List<PageElement>();
			for (; inner is not null; inner = inner.Parent)
			{
				all.Add(inner);
			}

			return all;
		}
	}

	/// <summary>Points at an element until its card is there.</summary>
	/// <returns>What the card says, see <see cref="PageElement.Parts"/>. Empty without a card.</returns>
	public Task<string> CardAsync(string selector) => CardAsync(One(selector));

	public async Task<string> CardAsync(PageElement element)
	{
		await AwayAsync();
		await HoverAsync(element);
		await PassAsync(500);
		return Card;
	}

	/// <summary>Moves the pointer away until the card is gone.</summary>
	public async Task AwayAsync()
	{
		await HoverAsync((string?)null);
		await PassAsync(300);
	}

	/// <summary>What the open card says. Empty without one.</summary>
	public string Card => Body.Find("#control-card-text")?.Parts ?? string.Empty;

	/// <summary>Puts a text into a field in place of what was there.</summary>
	public Task FillAsync(string selector, string text) => DoAsync(async () =>
	{
		var field = _Renderer.Page.One(selector);
		await FocusNowAsync(field);
		await InputAsync(field, text);
	});

	/// <summary>Puts a text into a field and leaves it.</summary>
	public async Task EnterAsync(string selector, string text)
	{
		await FillAsync(selector, text);
		await PressAsync("Tab");
	}

	/// <summary>Opens another profile the way a user does.</summary>
	public async Task OpenProfileAsync(string name)
	{
		await ClickAsync("#profile");
		await TypeAsync(name);
		await PressAsync("Enter");
		await UntilAsync(() => !Has("#profile-picker") && Text("#profile") == name);
	}

	/// <summary>Waits for something that takes the page a moment.</summary>
	public async Task UntilAsync(Func<bool> isDone, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(isDone))] string? what = null)
	{
		var start = Stopwatch.GetTimestamp();
		while (!Look(isDone))
		{
			_Renderer.Failure?.Throw();
			if (Stopwatch.GetElapsedTime(start) > _Patience)
			{
				throw new TimeoutException($"It never was: {what}. The page says: {Body.Text}");
			}

			// Nothing on the page changes before its next timer, so nobody has to look until then. What the page waits for without a
			// timer gets real time, and at most a second of the page's.
			await PassAsync(_Clock.UntilNext is { } next ? (int)Math.Clamp(Math.Ceiling(next.TotalMilliseconds / Step) * Step, Step, 1000) : Step);
			await Task.Delay(1);
		}
	}

	/// <summary>Does something as the browser would, and all that follows from it at once. What a component throws fails the test.</summary>
	private async Task DoAsync(Func<Task> action)
	{
		// Other tests have pages of their own at the same time. This doesn't get out of here again.
		SharedDevices.Use(_Devices);
		ProfileNames.Use(_Profiles);
		CustomNames.UseFor(_Names);
		await _Renderer.Dispatcher.InvokeAsync(async () =>
		{
			await action();
			await RaiseCausedAsync();
		});
		// Some parts of the page let the rest go first with Task.Yield.
		for (var round = 0; round < 5; round++)
		{
			await _Renderer.Dispatcher.InvokeAsync(RaiseCausedAsync);
		}

		_Renderer.Failure?.Throw();
		// Who looks for one of them gets the first, which can be the wrong one.
		if (_Renderer.Page.All("[id]").CountBy(static element => element.Id!).FirstOrDefault(static id => id.Value > 1).Key is { } twice)
		{
			throw new InvalidOperationException($"The id '{twice}' is on the page more than once.");
		}

		if (Host.Stray is { } stray)
		{
			throw new InvalidOperationException(stray);
		}
	}

	private async Task RaiseCausedAsync()
	{
		while (_Browser.Caused.TryDequeue(out var caused))
		{
			await RaiseAsync(caused.Path, caused.Name, caused.Args);
		}
	}

	/// <summary>Gives an event to an element and then to those around it. The page can change in between.</summary>
	private async Task RaiseAsync(ElementPath path, string name, EventArgs args)
	{
		var target = _Renderer.At(path);
		var before = _Browser.EventTarget;
		for (var element = target; element is not null; element = element.Parent)
		{
			var now = _Renderer.At(element.Path);
			if (now?.HandlerOf(name) is > 0 and var handler)
			{
				_Browser.EventTarget = target;
				// Not awaited: a handler can wait for a time, or for something the test does next. What it throws gets to HandleException.
				_ = _Renderer.RaiseAsync(now, handler, args);
				_Browser.EventTarget = before;
			}

			if (element.Stops(name) || name is "onfocus" or "onblur" or "onmouseenter" or "onmouseleave" or "onpointerenter" or "onpointerleave")
			{
				break;
			}
		}

		await Task.CompletedTask;
	}

	public async ValueTask DisposeAsync()
	{
		await _Renderer.DisposeAsync();
		await _Services.DisposeAsync();
		Host.Dispose();
	}
}
