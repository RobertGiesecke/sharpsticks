using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A control that somebody has pressed or moved while the app listened.</summary>
/// <param name="Candidate">What it did. The device of its control is the place in the list that was listened to.</param>
/// <param name="Device">Null for mouse and keyboard.</param>
public sealed record HeardControl(ListenCandidate Candidate, ConnectedDevice? Device)
{
	public RuntimeControl Control => Candidate.Control;
	public bool IsButton => Control.Kind is not (RuntimeControlKind.Axis or RuntimeControlKind.MouseAxis);
}

public enum ListenState
{
	/// <summary>Asked for, and the devices are not open yet.</summary>
	Starting,
	Listening,

	/// <summary>This app doesn't listen, such as the editor without the icon.</summary>
	Unavailable,
	Failed,
}

/// <summary>Where keys and clicks go right now.</summary>
public enum PageFocus
{
	/// <summary>To another window.</summary>
	Away,

	/// <summary>To this page: to the window that listens and its own text field.</summary>
	Page,

	/// <summary>To a field of this page that is not the listening window's own, where somebody types or chooses.</summary>
	OtherField,
}

/// <summary>The keys that were down when another one was pressed.</summary>
[Flags]
public enum ListenHeld
{
	None = 0,
	Alt = 1,

	/// <summary>The Windows key.</summary>
	System = 2,
	Ctrl = 4,
}

/// <summary>
/// Which presses of keys and mouse buttons are answers while the app listens. The app hears every key of the PC
/// and can't tell whose it is, so the page decides by where its focus is.
/// </summary>
public static class ListenRule
{
	/// <summary>
	/// Whether a press counts. Never: the Windows key and what is pressed with it, and what is pressed with Alt, because
	/// those change windows. In another window everything else counts. In this page (design, open point 6: "keys and
	/// mouse actions should be shown") a key counts too, but not while somebody types in a field that is not the
	/// listening window's own, and not what the page or the browser uses itself: Tab, Enter, Escape, the arrows, F2,
	/// and everything with Ctrl (Ctrl+K, Ctrl+Z, Ctrl+Y, Ctrl+F and the browser's own). Of the mouse, the right and
	/// the middle button count in this page: the left one presses what is under it, and the two at the side go
	/// back and forward.
	/// </summary>
	/// <param name="control">A key or a mouse button.</param>
	/// <param name="focus">Where keys and clicks went when it was pressed.</param>
	/// <param name="held">What else was down then.</param>
	/// <param name="takesPageKeys">
	/// The page keeps the keys from doing anything else while it listens, so what it uses itself counts too. Only Escape
	/// never does, because it ends the listening.
	/// </param>
	public static bool Counts(RuntimeControl control, PageFocus focus, ListenHeld held = ListenHeld.None, bool takesPageKeys = false)
	{
		var isKey = control.Kind == RuntimeControlKind.Key;
		if (takesPageKeys && isKey && control.Number == Escape)
		{
			return false;
		}

		if (IsSystem(control) || isKey && held.HasFlag(ListenHeld.System) || isKey && !IsAlt(control) && held.HasFlag(ListenHeld.Alt))
		{
			return false;
		}

		return focus switch
		{
			PageFocus.Away => true,
			PageFocus.OtherField => false,
			_ when !isKey => control.Number is (int)NamedMouseButton.Right or (int)NamedMouseButton.Middle,
			_ => (takesPageKeys || !IsPagesOwn(control.Number)) && (IsCtrl(control) || !held.HasFlag(ListenHeld.Ctrl)),
		};
	}

	private const int Escape = 0x29;

	/// <summary>The keys that mean something in every window of the page that listens, by their HID usage: Enter (also of the number pad), Escape, Tab, F2 and the arrows.</summary>
	public static bool IsPagesOwn(int usage) => usage is 0x28 or Escape or 0x2B or 0x3B or 0x58 or (>= 0x4F and <= 0x52);

	// The keys that change windows with another one: Alt with Tab or Escape, and the Windows key with nearly everything.
	internal static bool IsAlt(RuntimeControl control) => control is { Kind: RuntimeControlKind.Key, Number: 0xE2 or 0xE6 };
	internal static bool IsSystem(RuntimeControl control) => control is { Kind: RuntimeControlKind.Key, Number: 0xE3 or 0xE7 };
	internal static bool IsCtrl(RuntimeControl control) => control is { Kind: RuntimeControlKind.Key, Number: 0xE0 or 0xE4 };
	internal static bool IsShift(RuntimeControl control) => control is { Kind: RuntimeControlKind.Key, Number: 0xE1 or 0xE5 };

	/// <summary>Ctrl, Shift, Alt and the Windows key, left and right.</summary>
	internal static bool IsModifier(RuntimeControl control) => control is { Kind: RuntimeControlKind.Key, Number: >= 0xE0 and <= 0xE7 };
}

/// <summary>
/// Asks the app to listen on every connected device, whether the profile knows it or not, and keeps what
/// reacted (library design, "Listen rules"). One for each window that listens; disposing it ends the listening.
/// </summary>
public sealed class ListenClient : IDisposable
{
	private readonly HostConnection _Host;
	private readonly Func<PageFocus> _Focus;
	private readonly IDisposable[] _Listeners;
	private readonly List<HeardControl> _Heard = [];

	// By candidate, for keys and mouse buttons: how often it was pressed in all, and how many of these presses count.
	private readonly Dictionary<int, (int Presses, int Shown)> _Presses = [];

	// Presses of keys and mouse buttons that may still turn out to be the page's own, or the way to it.
	private readonly List<(ListenCandidate Candidate, int Count, TimeSpan At, bool InPage)> _Waiting = [];

	// The keys that are down, by usage, and when the others were let go.
	private readonly HashSet<int> _Down = [];
	private readonly Dictionary<int, TimeSpan> _LetGo = [];
	private readonly TimeProvider _Clock;
	private bool _HadFocus;
	private TimeSpan? _FocusChanged;
	private bool _IsWatching;
	private int? _Round;
	private bool _IsOver;

	/// <summary>
	/// A key or a mouse button counts only if the focus didn't come to the page or leave it for this long before it
	/// went down, and doesn't for this long after: a click on another window is heard a moment after the focus is
	/// gone, and the click or the keys that bring somebody back are heard before the focus is here.
	/// </summary>
	public static readonly TimeSpan FocusPause = TimeSpan.FromMilliseconds(300);

	/// <summary>A key that changes windows together with another one counts as held for this long after it was let go, because the app reports both a moment late.</summary>
	public static readonly TimeSpan SwitchPause = TimeSpan.FromMilliseconds(100);

	/// <param name="host">The app.</param>
	/// <param name="focus">
	/// Where keys and clicks go right now. The app can't tell the page's from others, so <see cref="ListenRule"/>
	/// decides by this which ones are answers.
	/// </param>
	/// <param name="clock">The clock of the page.</param>
	// Keys and mouse buttons count in another window and in the page (design, open point 6, and the prototype), except
	// for what the page uses itself. The older lines of the design that say otherwise ("Ignore clicks and keys that come
	// from the editor page itself", "Keyboard keys don't count while the filter box has the focus") are replaced by that.
	//TODO: only tried with simulated keys. Whether Alt and Tab, the Windows key and a click on the taskbar stay out with real ones has to be tried.
	public ListenClient(HostConnection host, Func<PageFocus> focus, TimeProvider clock)
	{
		_Host = host;
		_Focus = focus;
		_Clock = clock;
		_HadFocus = focus() != PageFocus.Away;
		_Listeners =
		[
			host.On(ListenMessages.ListeningType, OnListening), host.On(ListenMessages.CandidateType, OnCandidate), host.On(ListenMessages.EndedType, OnEnded),
		];
	}

	/// <summary>What the page knows by itself of the buttons that were on before. Null for nothing.</summary>
	public PressedBefore? Before { get; init; }

	// The candidates that are no press the first time, because they were on before.
	private readonly HashSet<int> _WereOn = [];

	/// <summary>One key is asked for, and whoever asks keeps the page from using it. See <see cref="ListenRule.Counts"/>.</summary>
	public bool TakesPageKeys { get; init; }

	/// <summary>Something of what is here has changed.</summary>
	public event Action? Changed;

	public ListenState State { get; private set; } = ListenState.Starting;

	/// <summary>Why it has failed, for the user.</summary>
	public string? Failure { get; private set; }

	/// <summary>Everything that is listened to. Null before the devices are open.</summary>
	public DeviceList? Devices { get; private set; }

	/// <summary>What reacted in this round, in the order it did.</summary>
	public IReadOnlyList<HeardControl> Heard => _Heard;

	/// <summary>The one that did something last. Null if nothing has reacted in this round.</summary>
	public HeardControl? Last { get; private set; }

	/// <param name="accept">The kinds of controls that are wanted, as <c>listen.start</c> names them.</param>
	public void Start(ImmutableArray<string> accept)
	{
		Before?.Look();

		// From the start, so that it is known when the focus went away before the first key.
		if (accept.Contains(ListenMessages.NameOf(RuntimeControlKind.Key)) || accept.Contains(ListenMessages.NameOf(RuntimeControlKind.MouseButton)))
		{
			Watch();
		}

		_ = AskAsync("listen.start", json =>
		{
			json.WriteStartArray("accept");
			foreach (var kind in accept)
			{
				json.WriteStringValue(kind);
			}

			json.WriteEndArray();
		});
	}

	/// <summary>Forgets what was found and listens anew. What is still on its way from before is dropped.</summary>
	public void Clear()
	{
		Before?.Look();
		Last = null;
		_Round = null;
		_Heard.Clear();
		Forget();
		if (State == ListenState.Listening)
		{
			_ = AskAsync("listen.restart", null);
		}
	}

	public void Dispose()
	{
		if (_IsOver)
		{
			return;
		}

		_IsOver = true;
		_Waiting.Clear();
		foreach (var listener in _Listeners)
		{
			listener.Dispose();
		}

		if (State is ListenState.Starting or ListenState.Listening)
		{
			_ = AskAsync("listen.stop", null);
		}
	}

	/// <summary>Whether two entries of lists of connected devices are the same device. The numbers of two lists needn't agree.</summary>
	public static bool IsSame(ConnectedDevice one, ConnectedDevice other) =>
		one.InstanceGuid is { } instance && other.InstanceGuid is { } otherInstance
			? instance == otherInstance && one.ProductGuid == other.ProductGuid
			: one.InstanceGuid == other.InstanceGuid && one.ProductGuid == other.ProductGuid && one.ProductName == other.ProductName && one.Number == other.Number;

	private async Task AskAsync(string type, Action<Utf8JsonWriter>? write)
	{
		try
		{
			await _Host.AskAsync(type, write);
		}
		catch (HostException exception)
		{
			// An app from before it could listen doesn't know the request.
			if (!_IsOver && exception.Code != "listen.stopped")
			{
				(State, Failure) = exception.Code is "listen.unavailable" or "request.unknown" ? (ListenState.Unavailable, null) : (ListenState.Failed, exception.Message);
				Changed?.Invoke();
			}
		}
		catch (Exception exception) when (exception is System.Net.WebSockets.WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
		{
			// The page says that the connection is gone.
		}
	}

	internal void OnListening(JsonElement message)
	{
		int round;
		try
		{
			(round, Devices) = ListenMessages.ReadListening(message);
		}
		catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
		{
			return;
		}

		// Said again in the same round: a device was plugged in or pulled out. What was heard stays, also from one that is gone.
		if (round == _Round)
		{
			Changed?.Invoke();
			return;
		}

		_Round = round;
		Last = null;
		_Heard.Clear();
		Forget();
		(State, Failure) = (ListenState.Listening, null);
		Changed?.Invoke();
	}

	internal void OnCandidate(JsonElement message)
	{
		ListenCandidate candidate;
		try
		{
			candidate = ListenMessages.ReadCandidate(message);
		}
		catch (JsonException)
		{
			return;
		}

		// After Clear, what belongs to the round before may still arrive.
		if (candidate.Round != _Round)
		{
			return;
		}

		var control = candidate.Control;
		ConnectedDevice? device = null;
		if (control.Kind is RuntimeControlKind.Axis or RuntimeControlKind.Button or RuntimeControlKind.Hat)
		{
			device = (Devices?.Devices ?? []).FirstOrDefault(known => known.Number == control.DeviceId);
			if (device is null)
			{
				return;
			}
		}
		else if (control.Kind is RuntimeControlKind.Key or RuntimeControlKind.MouseButton)
		{
			Take(candidate);
			return;
		}

		if (device is not null && Sure(candidate, device) is { } sure)
		{
			Show(sure, device);
		}
		else if (device is null)
		{
			Show(candidate, null);
		}
	}

	/// <summary>The same, by what the page knows of the time before.</summary>
	/// <returns>Null if nobody has done anything.</returns>
	private ListenCandidate? Sure(ListenCandidate candidate, ConnectedDevice device)
	{
		if (candidate.Unsure && Before?.WasOn(device, candidate.Control) is { } wasOn)
		{
			if (!wasOn)
			{
				return candidate with { Unsure = false, Presses = candidate.Presses + 1 };
			}

			_WereOn.Add(candidate.Number);
			return null;
		}

		return !_WereOn.Contains(candidate.Number) ? candidate : candidate.Presses > 1 ? candidate with { Presses = candidate.Presses - 1 } : null;
	}

	private void Forget()
	{
		_Presses.Clear();
		_Waiting.Clear();
		_Down.Clear();
		_LetGo.Clear();
		_WereOn.Clear();
	}

	private TimeSpan Now => _Clock.GetElapsedTime(0);

	private bool IsDown(int usage, TimeSpan now) => _Down.Contains(usage) || _LetGo.TryGetValue(usage, out var at) && now - at < SwitchPause;

	private bool IsDown(int left, int right, TimeSpan now) => IsDown(left, now) || IsDown(right, now);

	/// <summary>A key or a mouse button has done something.</summary>
	private void Take(ListenCandidate candidate)
	{
		var now = Now;
		var focus = Look(now);
		var control = candidate.Control;
		var (presses, shown) = _Presses.GetValueOrDefault(candidate.Number);
		var fresh = candidate.Presses - presses;
		_Presses[candidate.Number] = (candidate.Presses, shown);
		if (control.Kind == RuntimeControlKind.Key)
		{
			if (candidate.Held)
			{
				_Down.Add(control.Number);
			}
			else if (_Down.Remove(control.Number))
			{
				_LetGo[control.Number] = now;
			}
		}

		if (fresh > 0 && !(_FocusChanged is { } changed && now - changed < FocusPause))
		{
			var isKey = control.Kind == RuntimeControlKind.Key;
			var inPage = focus != PageFocus.Away;
			var held = (isKey && !ListenRule.IsAlt(control) && IsDown(0xE2, 0xE6, now) ? ListenHeld.Alt : ListenHeld.None)
			           | (isKey && IsDown(0xE3, 0xE7, now) ? ListenHeld.System : ListenHeld.None)
			           | (isKey && !ListenRule.IsCtrl(control) && IsDown(0xE0, 0xE4, now) ? ListenHeld.Ctrl : ListenHeld.None);
			if ((held & (ListenHeld.Alt | ListenHeld.System)) != 0)
			{
				// Both are the way to another window, and Alt was down first.
				_Waiting.RemoveAll(static waiting => ListenRule.IsAlt(waiting.Candidate.Control));
			}

			if (inPage && isKey && !ListenRule.IsModifier(control))
			{
				// In the page, Ctrl and Shift that are held are the way to this key: a shortcut, or a capital letter.
				_Waiting.RemoveAll(waiting => waiting.InPage && IsHeldForOthers(waiting.Candidate.Control) && IsDown(waiting.Candidate.Control.Number, now));
			}

			if (ListenRule.Counts(control, focus, held, TakesPageKeys))
			{
				_Waiting.Add((candidate, fresh, now, inPage));
			}
		}

		// The newest state of one that waits: whether it is still down.
		for (var index = 0; index < _Waiting.Count; index++)
		{
			if (_Waiting[index].Candidate.Number == candidate.Number)
			{
				_Waiting[index] = _Waiting[index] with { Candidate = candidate };
			}
		}

		Settle(now);
	}

	// In the page these wait until they are let go, as Alt does everywhere: another key may still follow.
	private static bool IsHeldForOthers(RuntimeControl control) => ListenRule.IsCtrl(control) || ListenRule.IsShift(control);

	/// <summary>Notices when the focus comes to the page or leaves it, and says where it is.</summary>
	private PageFocus Look(TimeSpan now)
	{
		var focus = _Focus();
		var hasFocus = focus != PageFocus.Away;
		if (hasFocus != _HadFocus)
		{
			(_HadFocus, _FocusChanged) = (hasFocus, now);

			// What was pressed a moment before the page got the focus has brought somebody here, and what was pressed a
			// moment before it lost it has taken somebody away.
			_Waiting.Clear();
		}

		return focus;
	}

	/// <summary>Shows the presses that have waited long enough. Called often while something waits.</summary>
	internal void Settle() => Settle(Now);

	private void Settle(TimeSpan now)
	{
		Look(now);
		for (var index = 0; index < _Waiting.Count;)
		{
			var (candidate, count, at, inPage) = _Waiting[index];

			// Alt waits until it is let go: Tab may still follow. So do Ctrl and Shift in the page, for the key they are held for.
			if (now - at < FocusPause || (ListenRule.IsAlt(candidate.Control) || inPage && IsHeldForOthers(candidate.Control)) && _Down.Contains(candidate.Control.Number))
			{
				index++;
				continue;
			}

			_Waiting.RemoveAt(index);
			if (_Presses.TryGetValue(candidate.Number, out var known))
			{
				_Presses[candidate.Number] = known with { Shown = known.Shown + count };
				Show(candidate with { Presses = known.Shown + count }, null);
			}
		}
	}

	/// <summary>Looks at the focus all the time, because it is when it changed that says which presses count.</summary>
	private void Watch()
	{
		if (!_IsWatching)
		{
			_IsWatching = true;
			_ = WatchAsync();
		}
	}

	private async Task WatchAsync()
	{
		while (!_IsOver)
		{
			await Task.Delay(ListenDetector.UpdatePause, _Clock);
			if (!_IsOver)
			{
				Settle();
			}
		}
	}

	private void Show(ListenCandidate candidate, ConnectedDevice? device)
	{
		var heard = Last = new HeardControl(candidate, device);
		var at = _Heard.FindIndex(known => known.Candidate.Number == candidate.Number);
		if (at < 0)
		{
			_Heard.Add(heard);
		}
		else
		{
			_Heard[at] = heard;
		}

		Changed?.Invoke();
	}

	internal void OnEnded(JsonElement message)
	{
		if (message.TryGetProperty("reason", out var reason) && reason.GetString() == ListenMessages.Failed)
		{
			State = ListenState.Failed;
			Failure = message.TryGetProperty("message", out var text) ? text.GetString() : null;
			Changed?.Invoke();
		}
	}
}

/// <summary>
/// The controls that reacted while a window was open, in the order they did, each with a line of the window.
/// It marks the one that was probably meant, and never chooses: one control can trigger others, and a hand
/// on a stick moves its axes a little.
/// </summary>
/// <typeparam name="T">The line.</typeparam>
/// <param name="clock">Null for the time of the system.</param>
public sealed class HeardList<T>(TimeProvider? clock = null)
	where T : class
{
	/// <summary>A button that is pressed again within this time keeps its place. Some go on and off by themselves for as long as they are held.</summary>
	public static readonly TimeSpan Blink = TimeSpan.FromSeconds(1);

	private readonly TimeProvider _Clock = clock ?? TimeProvider.System;

	/// <summary>An axis that went this share of its travel was moved on purpose. A stick that rests in the middle only gets to about a half.</summary>
	public const double Meant = 0.4;

	public sealed class Entry(string key, T item, bool isButton)
	{
		public string Key => key;
		public T Item => item;
		public bool IsButton => isButton;

		/// <summary>For an axis: the share of its travel that it went.</summary>
		public double Amount { get; internal set; }

		/// <summary>Goes up with every press of any button, so the highest one was pressed last.</summary>
		internal long PressedAt { get; set; }

		internal int Presses { get; set; }

		/// <summary>Where it stands among the others: as <see cref="PressedAt"/>, but it doesn't move with each press of one that blinks.</summary>
		internal long Place { get; set; }

		internal long? LastPress { get; set; }

		/// <summary>How many presses came soon after the one before.</summary>
		internal int Blinks { get; set; }

		/// <summary>A button that is down now.</summary>
		public bool IsHeld { get; internal set; }

		/// <summary>See <see cref="ListenCandidate.Unsure"/>. It is listed last and never meant.</summary>
		public bool IsUnsure { get; internal set; }
	}

	private readonly Dictionary<string, Entry?> _ByKey = [];
	private readonly List<Entry> _Entries = [];
	private long _Presses;

	public IReadOnlyList<Entry> Entries => _Entries;

	/// <summary>In the order they reacted, with those last that may have been on before.</summary>
	public IEnumerable<Entry> Listed => _Entries.OrderBy(static entry => entry.IsUnsure);

	/// <summary>
	/// The newest one that is on now, and if none is, the newest. A switch that was moved away and back is on where it is. One that may have
	/// been on before is only meant if it is the only one.
	/// </summary>
	public Entry? LikelyButton(IEnumerable<Entry> entries)
	{
		var buttons = entries.Where(static entry => entry.IsButton).ToList();
		return buttons is [var only] ? only : buttons.Where(static entry => !entry.IsUnsure).MaxBy(entry => (IsOn(entry), entry.PressedAt));
	}

	/// <summary>It is down now, or it blinks and was a moment ago.</summary>
	public bool IsOn(Entry entry) => entry.IsHeld || entry is { Blinks: > 1, LastPress: { } at } && _Clock.GetElapsedTime(at) < Blink;

	/// <summary>
	/// The one that was probably meant: the axis that went furthest if that is at least <see cref="Meant"/>, else
	/// the button by <see cref="LikelyButton"/>, else the axis that went furthest.
	/// </summary>
	public Entry? Likely
	{
		get
		{
			var axis = _Entries.Where(static entry => !entry.IsButton).MaxBy(static entry => entry.Amount);
			return axis is { Amount: >= Meant } ? axis : LikelyButton(_Entries) ?? axis;
		}
	}

	/// <summary>A button was pressed or let go.</summary>
	/// <param name="key">The same for the same control, from whatever source.</param>
	/// <param name="presses">How often the source has seen it pressed. Only a higher number than its last one is a new press.</param>
	/// <param name="make">Makes the line for a control that is new here. Null if the control is no answer.</param>
	/// <param name="isHeld">See <see cref="Entry.IsHeld"/>.</param>
	/// <param name="isUnsure">See <see cref="Entry.IsUnsure"/>.</param>
	/// <returns>Whether anything has changed.</returns>
	public bool Press(string key, int presses, Func<T?> make, bool isHeld = false, bool isUnsure = false)
	{
		if (presses <= 0 && !isUnsure || Of(key, isButton: true, make) is not { } entry)
		{
			return false;
		}

		var hasChanged = entry.IsHeld != isHeld;
		entry.IsHeld = isHeld;
		if (presses > entry.Presses)
		{
			(entry.Presses, entry.PressedAt, entry.IsUnsure) = (presses, ++_Presses, false);
			var isBack = entry.LastPress is { } last && _Clock.GetElapsedTime(last) < Blink;
			entry.Blinks = isBack ? entry.Blinks + 1 : 0;
			entry.Place = isBack ? entry.Place : entry.PressedAt;
			entry.LastPress = _Clock.GetTimestamp();
			return true;
		}

		if (isUnsure && entry is { Presses: 0, IsUnsure: false })
		{
			return entry.IsUnsure = true;
		}

		return hasChanged;
	}

	/// <summary>An axis was moved.</summary>
	/// <param name="key">The same for the same control, from whatever source.</param>
	/// <param name="amount">The share of its travel that it went. It only counts if it is more than before.</param>
	/// <param name="make">Makes the line for a control that is new here. Null if the control is no answer.</param>
	/// <returns>Whether anything has changed.</returns>
	public bool Move(string key, double amount, Func<T?> make)
	{
		if (Of(key, isButton: false, make) is not { } entry || amount <= entry.Amount)
		{
			return false;
		}

		entry.Amount = amount;
		return true;
	}

	public void Clear()
	{
		_ByKey.Clear();
		_Entries.Clear();
	}

	private Entry? Of(string key, bool isButton, Func<T?> make)
	{
		if (!_ByKey.TryGetValue(key, out var entry))
		{
			// One that is no answer is not asked about again.
			_ByKey[key] = entry = make() is { } item ? new(key, item, isButton) : null;
			if (entry is not null)
			{
				_Entries.Add(entry);
			}
		}

		return entry;
	}
}
