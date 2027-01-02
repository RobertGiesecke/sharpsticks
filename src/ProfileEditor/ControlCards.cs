using System.Collections.Immutable;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>What opens the card of an element.</summary>
[Flags]
public enum CardOn
{
	Hover = 1,

	/// <summary>The focus from the keyboard. A click on a button gives it the focus too, but the pointer opens it there anyway.</summary>
	Focus = 2,

	/// <summary>The arrow down goes into the card. Not for a field, which needs that key itself.</summary>
	Keys = 4,

	/// <summary>A button: whatever it does on a click stays as it is.</summary>
	Button = Hover | Focus | Keys,

	/// <summary>A select. It has the focus because somebody uses it, but the arrow keys are its own.</summary>
	Field = Hover | Focus,

	/// <summary>A link or button around it takes the focus, or the card would be in the way of typing.</summary>
	Text = Hover,
}

/// <summary>The open card and where it is.</summary>
/// <param name="Anchor">The id of the element it belongs to.</param>
/// <param name="Parts">One, or one for each control in a name that is made of several.</param>
/// <param name="Box">What the card stands at.</param>
/// <param name="Width">Of the window, as is the height.</param>
/// <param name="ByKeyboard">Opened by the focus, so it says how to get into it.</param>
public sealed record OpenCard(string Anchor, ImmutableArray<CardFacts> Parts, ModeBox Box, double Width, double Height, bool ByKeyboard)
{
	public required CardSubject Subject { get; init; }

	/// <summary>Stays the same while only what the card says changes.</summary>
	public object Key { get; } = new();

	/// <summary>The tooltip of the element, which would otherwise open on top of the card.</summary>
	public string? Hint { get; init; }

	/// <summary>Something that is in use is open below the element, so the card stands above it.</summary>
	public bool IsAbove { get; init; }

	/// <summary>Beside a list, for one of its lines: only to read, because the keys and the focus belong to the list.</summary>
	public bool IsBeside { get; init; }
}

/// <summary>
/// Opens and closes the card of the things shown on the page. There is only one, so an element needs
/// nothing but its own id until somebody points at it.
/// </summary>
/// <param name="js">For the place of an element in the window.</param>
/// <param name="pointer">Knows whether somebody moved the pointer to an element.</param>
/// <param name="clock">For the time until a card opens or closes.</param>
/// <param name="work">The open profile.</param>
/// <param name="go">Goes to a place, and puts the cursor into a field there.</param>
public sealed class ControlCards(IJSRuntime js, PointerMoves pointer, TimeProvider clock, Func<Workspace?> work, Func<Place, CardField, Task> go)
{
	private static readonly TimeSpan _OpenAfter = TimeSpan.FromMilliseconds(400);

	// Long enough to get from the link into the card.
	private static readonly TimeSpan _CloseAfter = TimeSpan.FromMilliseconds(250);

	private int _Turn;

	// Counts the elements that the pointer came to or left.
	private int _Pointed;
	private bool _HasPointer;

	// The element that has the focus, if it is one with a card.
	private string? _Focused;
	private bool _IsInside;
	private bool _IsPointerOnCard;

	// The element that gets the focus back from a closed card or picker, which must not open the card. Kept until
	// the event comes, because Blazor holds back events that happen while it handles another one.
	private string? _QuietAnchor;
	private bool _HasTakenKey;
	private string? _Title;

	public OpenCard? Shown { get; private set; }

	/// <summary>The first thing in the card gets the focus once it is drawn.</summary>
	public bool WantsFocus { get; set; }

	public event Action? Changed;

	/// <summary>
	/// In a row of a list, a plain click on a name selects the row, and only Enter, the card, and the browser's own
	/// ways to open a link in another tab lead to the thing. Most of a row is names, so otherwise one would have
	/// to aim at the gaps. This is the only place that says so.
	/// </summary>
	public const bool RowClickSelects = true;

	/// <summary>The branch that is shown, if it isn't the one that runs.</summary>
	public Func<string?>? Branch { get; init; }

	/// <summary>Goes to settings that are set once and opens them.</summary>
	public Func<Place, DefaultsStep, Task>? ShowDefaults { get; init; }

	/// <summary>Opens the menu that a right click on an element would. Gets the id of what has the menu, and that of what was clicked in it.</summary>
	public Func<string, string, Task>? OpenMenu { get; init; }

	/// <summary>The address of a place, so that the browser can open it in another tab or copy it.</summary>
	public string? Href(Place? place)
	{
		if (place is null)
		{
			return null;
		}

		var isHere = place.Branch is null && work() is { } profile && ProfileIds.Comparer.Equals(profile.ProfileId, place.Profile);
		return "#" + PlaceUrl.Of(isHere ? place with { Branch = Branch?.Invoke() } : place);
	}

	public string? Href(CardSubject? subject) => subject is not null && work() is { } profile ? Href(CardFacts.PlaceOf(profile, subject)) : null;

	/// <summary>With one of these keys, the browser opens a link in another tab or window, or saves it.</summary>
	public static bool IsForBrowser(MouseEventArgs args) => args.CtrlKey || args.ShiftKey || args.MetaKey || args.AltKey;

	/// <summary>A click on a link. Without a key it stays in this page, which doesn't have to load again for that.</summary>
	/// <param name="args">The click.</param>
	/// <param name="follow">Goes there.</param>
	/// <param name="isInRow">See <see cref="RowClickSelects"/>. The row gets the click too, because the link lets it through.</param>
	public Task FollowAsync(MouseEventArgs args, Func<Task> follow, bool isInRow = false)
	{
		if (IsForBrowser(args))
		{
			return Task.CompletedTask;
		}

		ModeDom.PreventDefault(js);
		return isInRow && RowClickSelects ? Task.CompletedTask : follow();
	}

	/// <summary>The page goes to another place, so whatever lies over it should close.</summary>
	public event Action? Leaving;

	/// <summary>
	/// The events of an element that shows something with a card. Its own click and keys stay as they are, and
	/// none of these draws the component it is in.
	/// </summary>
	/// <param name="id">The id of the element.</param>
	/// <param name="subject">Null if there is nothing to say.</param>
	/// <param name="on">What opens the card.</param>
	/// <param name="hint">What the tooltip starts with that the card says too.</param>
	public Dictionary<string, object>? On(string id, CardSubject? subject, CardOn on = CardOn.Button, string? hint = null)
	{
		if (subject is null)
		{
			return null;
		}

		// The mark tells the tooltip that the card says what it would, see TipBox.
		var events = new Dictionary<string, object> { ["data-card-of"] = id };
		if (on.HasFlag(CardOn.Hover))
		{
			// With a button of the mouse down, something is being dragged over it.
			events["onmouseenter"] = Callback<MouseEventArgs>(args => args.Buttons == 0 ? PointAsync(id, subject, hint) : Task.CompletedTask);
			events["onmouseleave"] = Callback<MouseEventArgs>(_ => UnpointAsync());
		}

		if (on.HasFlag(CardOn.Focus))
		{
			events["onfocus"] = Callback<FocusEventArgs>(_ => FocusAsync(id, subject, hint, isLink: false));
			events["onblur"] = Callback<FocusEventArgs>(_ => BlurAsync());
		}

		if (on.HasFlag(CardOn.Keys))
		{
			events["onkeydown"] = Callback<KeyboardEventArgs>(args =>
			{
				if (!args.CtrlKey && !args.AltKey && !args.MetaKey)
				{
					OnKey(args.Key, id, subject, hint);
				}

				return Task.CompletedTask;
			});
		}

		return events;

		static object Callback<T>(Func<T, Task> handler) => new EventCallback<T>(Quiet.Instance, handler);
	}

	/// <summary>
	/// Whether the key that is being handled was for a link or the card. The lists around a link handle keys
	/// too, and get them after it. Escape closes a card that the pointer has opened, wherever the focus is.
	/// </summary>
	public bool TakeKey(string key)
	{
		var hasTaken = _HasTakenKey;
		_HasTakenKey = false;
		if (!hasTaken && key == "Escape" && Shown is not null)
		{
			Close();
			return true;
		}

		return hasTaken;
	}

	/// <summary>The pointer is on a link.</summary>
	public async Task PointAsync(string anchor, CardSubject subject, string? hint = null)
	{
		var pointed = ++_Pointed;
		if (pointer.Rests)
		{
			// The page has moved under the pointer. The card opens once somebody moves it and it is still there.
			await pointer.MovedAsync();
			if (pointed != _Pointed)
			{
				return;
			}
		}

		_HasPointer = true;
		if (_LeftPicker.Anchor != anchor || clock.GetElapsedTime(_LeftPicker.Since) >= _CloseAfter)
		{
			await OpenSoonAsync(anchor, subject, hint, byKeyboard: false);
		}
	}

	/// <summary>An element has the focus.</summary>
	/// <param name="anchor">Its id.</param>
	/// <param name="subject">What it shows.</param>
	/// <param name="hint">See <see cref="On"/>.</param>
	/// <param name="isLink">A click on a link leaves the page, so its focus is always meant. Everything else has to look focused.</param>
	public Task FocusAsync(string anchor, CardSubject subject, string? hint = null, bool isLink = true)
	{
		var isQuiet = _QuietAnchor == anchor;
		_QuietAnchor = null;
		if (isQuiet)
		{
			return Task.CompletedTask;
		}

		_Focused = anchor;
		return OpenSoonAsync(anchor, subject, hint, byKeyboard: true, isLink);
	}

	/// <summary>The element gets the focus because a picker has closed, which is no reason to open its card.</summary>
	public void KeepQuiet(string anchor) => (_QuietAnchor, _LeftPicker) = (anchor, (anchor, clock.GetTimestamp()));

	// With the picker gone, the pointer is on what was below it, and the browser says so although nobody moved it.
	private (string? Anchor, long Since) _LeftPicker;

	public Task UnpointAsync()
	{
		_Pointed++;
		_HasPointer = _IsPointerOnCard = false;
		return CloseSoonAsync();
	}

	public Task BlurAsync()
	{
		_IsInside = false;
		_Focused = null;
		return CloseSoonAsync();
	}

	/// <summary>The pointer is on the card.</summary>
	public void Hold() => (_HasPointer, _IsPointerOnCard, _Turn) = (true, true, _Turn + 1);

	/// <summary>The focus is in the card.</summary>
	public void HoldFocus() => (_IsInside, _Turn) = (true, _Turn + 1);

	/// <summary>A button of the mouse went down somewhere. Whatever that does, the card is not to be in its way.</summary>
	public void Press()
	{
		if (!_IsPointerOnCard)
		{
			_Pointed++;
			Close();
		}
	}

	/// <summary>The line of a picker or of the search that somebody is on. Its card opens beside the list after a pause.</summary>
	/// <param name="anchor">The id of the line.</param>
	/// <param name="list">The id of what the card stands beside.</param>
	/// <param name="subject">Null closes the card.</param>
	public async Task PeekAsync(string anchor, string list, CardSubject? subject)
	{
		if (subject is not null && Shown?.Anchor == anchor && Shown.Parts.Length > 0 && _PeekedAt == subject)
		{
			return;
		}

		Close();
		_PeekedAt = subject;
		if (subject is null)
		{
			return;
		}

		var turn = _Turn;
		await Task.Delay(_OpenAfter, clock);
		if (turn == _Turn && ModeDom.Box(js, list) is { } box && ModeDom.Box(js, anchor) is { } line)
		{
			// At the height of its line.
			Open(anchor, subject, hint: null, byKeyboard: false, box with { Top = line.Top, Bottom = line.Bottom });
			_PeekedAt = subject;
		}
	}

	/// <summary>
	/// Somebody types. The card of a field would cover what is below it. That of a line in a list stands beside the
	/// list, and the list has already asked for the one that fits the new text.
	/// </summary>
	public void Type()
	{
		if (_PeekedAt is null)
		{
			Close();
		}
	}

	/// <summary>A list was scrolled. The card of a line goes with it once that is out of sight.</summary>
	/// <param name="list">The id of what scrolls.</param>
	public void Scroll(string list)
	{
		if (_PeekedAt is not null && Shown is { } card && ModeDom.Box(js, list) is { } seen && (ModeDom.Box(js, card.Anchor) is not { } line || line.Bottom < seen.Top || line.Top > seen.Bottom))
		{
			Close();
		}
	}

	private CardSubject? _PeekedAt;

	private async Task OpenSoonAsync(string anchor, CardSubject subject, string? hint, bool byKeyboard, bool isLink = true)
	{
		var turn = ++_Turn;
		// Somebody works in the open card, which must not disappear under them.
		if (Shown?.Anchor == anchor || _IsInside)
		{
			return;
		}

		await Task.Delay(_OpenAfter, clock);
		if (turn == _Turn && (isLink || !byKeyboard || ModeDom.Matches(js, anchor, ":focus-visible")))
		{
			Open(anchor, subject, hint, byKeyboard);
		}
	}

	private async Task CloseSoonAsync()
	{
		var turn = ++_Turn;
		await Task.Delay(_CloseAfter, clock);
		// The focus holds only the card of its own element, not one that the pointer has opened elsewhere.
		if (turn == _Turn && !_HasPointer && !_IsInside && (_Focused is null || _Focused != Shown?.Anchor))
		{
			Close();
		}
	}

	private void Open(string anchor, CardSubject subject, string? hint, bool byKeyboard, ModeBox? beside = null)
	{
		Close();
		if (work() is not { } profile || ModeDom.IsBehindDialog(js, anchor) || ModeDom.Box(js, anchor) is not { } box
		    || CardFacts.Of(profile, subject) is not { IsEmpty: false } parts)
		{
			return;
		}

		var browser = (IJSInProcessRuntime)js;
		_Title = beside is null ? ModeDom.GetAttribute(js, anchor, "title") : null;
		if (_Title is not null)
		{
			ModeDom.SetAttribute(js, anchor, "title", null);
		}

		Shown = new(anchor, parts, beside ?? box, browser.GetValue<double>("innerWidth"), browser.GetValue<double>("innerHeight"), byKeyboard)
		{
			Subject = subject,
			Hint = HintOf(_Title, hint, parts, _Title is null ? null : ModeDom.Text(js, anchor)),
			IsBeside = beside is not null,
			IsAbove = beside is null && ModeDom.Matches(js, anchor, ".has-list *"),
		};

		// Set in the page itself: telling every element about each card would draw all of them.
		ModeDom.SetAttribute(js, anchor, "aria-describedby", "control-card-text");
		if (beside is null)
		{
			ModeDom.SetAttribute(js, anchor, "aria-expanded", "true");
		}

		Changed?.Invoke();
	}

	/// <summary>What the tooltip says and neither the card nor the element itself.</summary>
	/// <param name="shown">The text of the element. Its tooltip repeats that where the text can be cut.</param>
	internal static string? HintOf(string? title, string? said, ImmutableArray<CardFacts> parts, string? shown = null)
	{
		var text = title?.Trim() ?? string.Empty;
		if (said is { Length: > 0 } && text.StartsWith(said, StringComparison.Ordinal))
		{
			text = text[said.Length..].TrimStart('.', ' ');
		}

		// Of a select, whose name can be cut too. The card begins with it.
		if (parts.FirstOrDefault(part => text.StartsWith($"{part.Name}. ", StringComparison.Ordinal)) is { } named)
		{
			text = text[(named.Name.Length + 2)..];
		}

		return text.Length == 0 || text == shown?.Trim() || parts.Any(part => part.Name == text || part.About == text) ? null : text;
	}

	/// <summary>Says again what is known, for example after the app has told which devices are connected.</summary>
	public void Refresh()
	{
		if (Shown is { } card && work() is { } profile && CardFacts.Of(profile, card.Subject) is { IsEmpty: false } parts)
		{
			Shown = card with { Parts = parts };
		}
	}

	public void Close()
	{
		_Turn++;
		_PeekedAt = null;
		if (Shown is not { } card)
		{
			return;
		}

		Shown = null;
		_IsInside = WantsFocus = _IsPointerOnCard = false;
		if (_Title is { } title && ModeDom.GetAttribute(js, card.Anchor, "title") is null)
		{
			ModeDom.SetAttribute(js, card.Anchor, "title", title);
		}

		_Title = null;
		ModeDom.SetAttribute(js, card.Anchor, "aria-expanded", null);
		ModeDom.SetAttribute(js, card.Anchor, "aria-describedby", null);
		Changed?.Invoke();
	}

	/// <summary>Back from the card to its link.</summary>
	public void FocusLink(bool close)
	{
		if (Shown is not { } card)
		{
			return;
		}

		_QuietAnchor = close ? card.Anchor : null;
		ModeDom.Focus(js, card.Anchor);
		if (close)
		{
			_HasPointer = false;
			Close();
		}
	}

	/// <summary>Enter goes there, the arrow down goes into the card, Escape closes it.</summary>
	public Task OnLinkKeyAsync(string key, string anchor, CardSubject subject, string? hint = null)
	{
		if (key == "Enter")
		{
			// The browser would click the link as well, which in a row means something else.
			ModeDom.PreventDefault(js);
			_HasTakenKey = true;
			return GoAsync(subject);
		}

		OnKey(key, anchor, subject, hint);
		return Task.CompletedTask;
	}

	private void OnKey(string key, string anchor, CardSubject subject, string? hint)
	{
		switch (key)
		{
			case "ArrowDown":
				_HasTakenKey = true;
				ModeDom.PreventDefault(js);
				if (Shown?.Anchor != anchor)
				{
					Open(anchor, subject, hint, byKeyboard: true);
				}

				if (Shown is not null)
				{
					WantsFocus = true;
					Changed?.Invoke();
				}

				break;
			case "Escape" when Shown is not null:
				_HasTakenKey = true;
				Close();
				break;
			case "Enter" or " ":
				// The element does what it does. A picker is not to have a card over it.
				Close();
				break;
		}
	}

	/// <summary>To the thing itself.</summary>
	public Task GoAsync(CardSubject subject) =>
		work() is { } profile && CardFacts.Of(profile, subject) is [{ Go: { } step }, ..] ? GoAsync(step) : Task.CompletedTask;

	public Task GoAsync(CardStep step)
	{
		_HasPointer = false;
		_Focused = null;
		Close();
		Leaving?.Invoke();
		if (step.ShowsUsed && work() is { } profile)
		{
			ControlsView.Of(profile).Scope = ControlScope.Profile;
		}

		return step.Defaults is { } defaults && ShowDefaults is { } show ? show(step.Place, defaults) : go(step.Place, step.Field);
	}
}
