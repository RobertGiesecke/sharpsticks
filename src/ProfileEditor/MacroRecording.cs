using System.Collections.Immutable;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What was pressed and let go while a macro was recorded, and the steps that do the same.</summary>
public sealed class MacroRecording
{
	private sealed record Edge(RuntimeControl Control, ConnectedDevice? Device, TimeSpan At, bool IsPress, TimeSpan Heard);

	/// <summary>More than anybody presses on purpose. Each is at least one step in a list that somebody has to read.</summary>
	public const int MaxPresses = 500;

	/// <summary>
	/// What brought the focus to another window, or back, belongs to no macro: a click, or a key that changes windows. The app reports it a
	/// moment before or after the page knows.
	/// </summary>
	private static readonly TimeSpan FocusPause = ListenClient.FocusPause;

	/// <summary>While the profile runs, a button is heard together with the key that it sends. This soon after each other, both are one press.</summary>
	private static readonly TimeSpan EchoTime = TimeSpan.FromMilliseconds(100);

	/// <summary>Holding Escape for this long ends it.</summary>
	public static readonly TimeSpan EscapeTime = TimeSpan.FromSeconds(1);

	private const int Escape = 0x29;
	private const int Tab = 0x2B;

	private readonly List<Edge> _Edges = [];

	// By candidate of the round.
	private readonly Dictionary<int, (int Presses, bool IsHeld)> _Known = [];
	private readonly HashSet<int> _WereOn = [];
	private TimeSpan? _FocusChanged;
	private TimeSpan? _EscapeSince;

	public int Presses => _Edges.Count(static edge => edge.IsPress);
	public bool IsFull => Presses >= MaxPresses;

	/// <summary>Everything that was pressed, each once.</summary>
	public IEnumerable<(RuntimeControl Control, ConnectedDevice? Device)> Used => _Edges.Where(static edge => edge.IsPress).Select(static edge => (edge.Control, edge.Device)).Distinct();

	/// <summary>What the steps press, in order.</summary>
	/// <inheritdoc cref="Steps"/>
	public ImmutableArray<ButtonTargetDto> Pressed(Func<RuntimeControl, ConnectedDevice?, ButtonTargetDto?> target) =>
		[..Changes(target).Where(static change => change.IsPress).Select(static change => change.Target)];

	/// <summary>Forgets everything, for a new round of the app.</summary>
	public void Clear()
	{
		_Edges.Clear();
		_Known.Clear();
		_WereOn.Clear();
		_EscapeSince = null;
	}

	/// <summary>A control has done something.</summary>
	/// <param name="candidate">All that it has done so far. The app puts what happens within 50 ms into one message.</param>
	/// <param name="device">Null for keys and mouse buttons.</param>
	/// <param name="isInPage">Keys and clicks go to the page.</param>
	/// <param name="now">The clock of the page, which is another one than that of the candidate.</param>
	public void Take(ListenCandidate candidate, ConnectedDevice? device, bool isInPage, TimeSpan now)
	{
		var control = candidate.Control;
		var (presses, wasHeld) = _Known.GetValueOrDefault(candidate.Number);
		_Known[candidate.Number] = (candidate.Presses, candidate.Held);
		if (candidate.Unsure)
		{
			// On in the first report of its device. Letting it go counts as a press for who looks for a control, but nobody pressed it here.
			_WereOn.Add(candidate.Number);
			return;
		}

		if (_WereOn.Remove(candidate.Number))
		{
			return;
		}

		if (control is { Kind: RuntimeControlKind.Key, Number: Escape })
		{
			_EscapeSince = candidate.Held ? _EscapeSince ?? now : null;
		}

		var fresh = candidate.Presses - presses;
		if (fresh <= 0)
		{
			if (wasHeld && !candidate.Held)
			{
				Add(false, candidate.ReleasedAt ?? candidate.At);
			}

			return;
		}

		if (wasHeld)
		{
			// Let go and pressed again within one message.
			Add(false, candidate.ReleasedAt is { } between && between < candidate.At ? between : candidate.At);
		}

		for (var lost = 1; lost < fresh; lost++)
		{
			// Only how many there were is known of these.
			Add(true, candidate.At);
			Add(false, candidate.At);
		}

		Add(true, candidate.At);
		if (!candidate.Held)
		{
			Add(false, candidate.ReleasedAt is { } released && released > candidate.At ? released : candidate.At);
		}

		void Add(bool isPress, TimeSpan at)
		{
			// A click in the page is for what is under it. What is let go without having been pressed here is left out later.
			if (isPress && (IsFull || isInPage && IsMouse(control) || ChangesWindow(control) && now - _FocusChanged < FocusPause))
			{
				return;
			}

			_Edges.Add(new(control, device, at, isPress, now));
		}
	}

	/// <summary>The focus came to the page or left it.</summary>
	public void OnFocusChanged(TimeSpan now)
	{
		_FocusChanged = now;
		_Edges.RemoveAll(edge => ChangesWindow(edge.Control) && now - edge.Heard < FocusPause);
	}

	/// <summary>Whether Escape was held long enough. It is no step then.</summary>
	public bool IsEnded(TimeSpan now)
	{
		if (_EscapeSince is not { } since || now - since < EscapeTime)
		{
			return false;
		}

		if (_Edges.FindLastIndex(static edge => edge is { IsPress: true, Control: { Kind: RuntimeControlKind.Key, Number: Escape } }) is >= 0 and var last)
		{
			_Edges.RemoveAt(last);
		}

		return true;
	}

	/// <summary>A click in the page has ended it. That is no step either, also if the page only got the focus with it.</summary>
	public void OnClick(TimeSpan now) => _Edges.RemoveAll(edge => IsMouse(edge.Control) && now - edge.Heard < FocusPause);

	/// <summary>
	/// When an output goes down and up. Two controls can press the same one, and then it is down from the first to the last of them. That is also
	/// so for a button of a running profile and the key that it sends, but a short press can be over before that key comes.
	/// </summary>
	private IEnumerable<(ButtonTargetDto Target, TimeSpan At, bool IsPress)> Changes(Func<RuntimeControl, ConnectedDevice?, ButtonTargetDto?> target)
	{
		var held = new List<(ButtonTargetDto Target, int Count)>();

		// By output: who pressed it last, as long as nothing else was heard that belongs to it.
		var last = new Dictionary<ButtonTargetDto, Edge>();
		var echoes = new HashSet<(RuntimeControl, ConnectedDevice?)>();
		foreach (var edge in _Edges.OrderBy(static edge => edge.At))
		{
			if (target(edge.Control, edge.Device) is not { } pressed)
			{
				continue;
			}

			var at = held.FindIndex(one => one.Target.Equals(pressed));
			if (edge.IsPress)
			{
				var isEcho = last.TryGetValue(pressed, out var before) && edge.Device is null != before.Device is null && edge.At - before.At < EchoTime;
				if (isEcho)
				{
					last.Remove(pressed);
				}

				if (at >= 0)
				{
					held[at] = held[at] with { Count = held[at].Count + 1 };
				}
				else if (isEcho)
				{
					echoes.Add((edge.Control, edge.Device));
				}
				else
				{
					last[pressed] = edge;
					held.Add((pressed, 1));
					yield return (pressed, edge.At, true);
				}
			}
			else if (!echoes.Remove((edge.Control, edge.Device)) && at >= 0)
			{
				if (held[at].Count > 1)
				{
					held[at] = held[at] with { Count = held[at].Count - 1 };
				}
				else
				{
					held.RemoveAt(at);
					yield return (pressed, edge.At, false);
				}
			}
		}
	}

	/// <param name="target">What a control presses. Null if it is nothing that a step can do.</param>
	/// <param name="withTimes">With the time between two of them. Otherwise only in their order, and each is held as long as a key usually is.</param>
	public ImmutableArray<MacroActionDto> Steps(Func<RuntimeControl, ConnectedDevice?, ButtonTargetDto?> target, bool withTimes)
	{
		var steps = ImmutableArray.CreateBuilder<MacroActionDto>();
		var held = new List<ButtonTargetDto>();

		// By output: how many steps there were when it was pressed or let go last.
		var changed = new Dictionary<ButtonTargetDto, int>();
		var (waited, last) = (-1, (TimeSpan?)null);
		foreach (var (pressed, at, isPress) in Changes(target))
		{
			if (withTimes && last is { } before && Math.Round((at - before).TotalMilliseconds) is >= 1.0 and var milliseconds)
			{
				waited = steps.Count;
				steps.Add(new WaitDto { DurationMs = milliseconds });
			}

			last = at;
			if (isPress)
			{
				held.Add(pressed);
				Press(pressed);
			}
			else
			{
				held.Remove(pressed);
				Release(pressed);
			}
		}

		// Nothing stays down.
		foreach (var pressed in held)
		{
			Release(pressed);
		}

		return steps.ToImmutable();

		void Press(ButtonTargetDto pressed) => Do(pressed, ModeStepKind.Press);

		void Release(ButtonTargetDto pressed)
		{
			if (pressed is not (ScrollTargetDto or MouseMoveTargetDto))
			{
				Do(pressed, ModeStepKind.Release);
			}
		}

		void Do(ButtonTargetDto pressed, ModeStepKind kind)
		{
			// A game looks at its keys once in a frame, so what happens without any time between is missed.
			if (changed.TryGetValue(pressed, out var place) && waited < place && pressed is not (ScrollTargetDto or MouseMoveTargetDto))
			{
				waited = steps.Count;
				steps.Add(new WaitHeldDto());
			}

			steps.AddRange(ModeSteps.Actions(pressed, kind));
			changed[pressed] = steps.Count;
		}
	}

	private static bool IsMouse(RuntimeControl control) => control.Kind == RuntimeControlKind.MouseButton;
	private static bool ChangesWindow(RuntimeControl control) => IsMouse(control) || ListenRule.IsAlt(control) || ListenRule.IsSystem(control) || control is { Kind: RuntimeControlKind.Key, Number: Tab };
}

/// <summary>Listens for a <see cref="MacroRecording"/> until somebody ends it.</summary>
public sealed class MacroRecorder : IDisposable
{
	private readonly HostConnection _Host;
	private readonly Func<PageFocus> _Focus;
	private readonly TimeProvider _Clock;
	private readonly IDisposable[] _Listeners;
	private bool _HadFocus;
	private int? _Round;
	private bool _IsOver;

	/// <param name="host">The app, which hears every key of the PC.</param>
	/// <param name="focus">Where keys and clicks go right now.</param>
	/// <param name="clock">The clock of the page.</param>
	public MacroRecorder(HostConnection host, Func<PageFocus> focus, TimeProvider clock)
	{
		(_Host, _Focus, _Clock) = (host, focus, clock);
		_HadFocus = focus() != PageFocus.Away;
		_Listeners = [host.On(ListenMessages.ListeningType, OnListening), host.On(ListenMessages.CandidateType, OnCandidate), host.On(ListenMessages.EndedType, OnEnded)];
	}

	public MacroRecording Recording { get; } = new();
	public ListenState State { get; private set; } = ListenState.Starting;

	/// <summary>Why it has failed, for the user.</summary>
	public string? Failure { get; private set; }

	/// <summary>Everything that is listened to. Null before the devices are open.</summary>
	public DeviceList? Devices { get; private set; }

	public event Action? Changed;

	/// <summary>Escape was held, or there is no room for more.</summary>
	public event Action? Ended;

	public void Start()
	{
		_ = AskAsync("listen.start", static json =>
		{
			json.WriteStartArray("accept");
			foreach (var kind in (ReadOnlySpan<RuntimeControlKind>)[RuntimeControlKind.Button, RuntimeControlKind.Hat, RuntimeControlKind.Key, RuntimeControlKind.MouseButton])
			{
				json.WriteStringValue(ListenMessages.NameOf(kind));
			}

			json.WriteEndArray();
		});
		_ = WatchAsync();
	}

	/// <summary>Somebody has clicked on Stop.</summary>
	public void End()
	{
		Recording.OnClick(Now);
		Dispose();
	}

	public void Dispose()
	{
		if (_IsOver)
		{
			return;
		}

		_IsOver = true;
		foreach (var listener in _Listeners)
		{
			listener.Dispose();
		}

		if (State is ListenState.Starting or ListenState.Listening)
		{
			_ = AskAsync("listen.stop", null);
		}
	}

	private TimeSpan Now => _Clock.GetElapsedTime(0);

	private async Task AskAsync(string type, Action<System.Text.Json.Utf8JsonWriter>? write)
	{
		try
		{
			await _Host.AskAsync(type, write);
		}
		catch (HostException exception)
		{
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

	private void OnListening(System.Text.Json.JsonElement message)
	{
		try
		{
			(var round, Devices) = ListenMessages.ReadListening(message);
			if (round != _Round)
			{
				_Round = round;
				Recording.Clear();
			}
		}
		catch (Exception exception) when (exception is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
		{
			return;
		}

		(State, Failure) = (ListenState.Listening, null);
		Changed?.Invoke();
	}

	private void OnCandidate(System.Text.Json.JsonElement message)
	{
		ListenCandidate candidate;
		try
		{
			candidate = ListenMessages.ReadCandidate(message);
		}
		catch (System.Text.Json.JsonException)
		{
			return;
		}

		if (_IsOver || candidate.Round != _Round)
		{
			return;
		}

		var isOfDevice = candidate.Control.Kind is RuntimeControlKind.Button or RuntimeControlKind.Hat;
		var device = isOfDevice ? (Devices?.Devices ?? []).FirstOrDefault(known => known.Number == candidate.Control.DeviceId) : null;
		if (isOfDevice && device is null)
		{
			return;
		}

		var now = Now;
		Recording.Take(candidate, device, Look(now), now);
		Changed?.Invoke();
		if (Recording.IsFull)
		{
			Ended?.Invoke();
		}
	}

	private void OnEnded(System.Text.Json.JsonElement message)
	{
		if (message.TryGetProperty("reason", out var reason) && reason.GetString() == ListenMessages.Failed)
		{
			State = ListenState.Failed;
			Failure = message.TryGetProperty("message", out var text) ? text.GetString() : null;
			Changed?.Invoke();
		}
	}

	/// <returns>Whether the page has the focus.</returns>
	private bool Look(TimeSpan now)
	{
		var hasFocus = _Focus() != PageFocus.Away;
		if (hasFocus != _HadFocus)
		{
			_HadFocus = hasFocus;
			Recording.OnFocusChanged(now);
		}

		return hasFocus;
	}

	private async Task WatchAsync()
	{
		while (!_IsOver)
		{
			await Task.Delay(ListenDetector.UpdatePause, _Clock);
			if (_IsOver)
			{
				return;
			}

			var now = Now;
			Look(now);
			if (Recording.IsEnded(now))
			{
				Ended?.Invoke();
				return;
			}
		}
	}
}

/// <summary>What the controls press that somebody uses while a macro is recorded.</summary>
/// <param name="work">The profile, and the mode that is edited.</param>
/// <param name="devices">What was listened to.</param>
public sealed class RecordedTargets(Workspace work, DeviceList? devices)
{
	private readonly Dictionary<(RuntimeControl, ConnectedDevice?), ButtonTargetDto?> _Found = [];

	/// <summary>A key and a mouse button press themselves, and a button of a device presses what it does in this mode.</summary>
	/// <returns>Null for a button that does nothing that a step can do.</returns>
	public ButtonTargetDto? Of(RuntimeControl control, ConnectedDevice? device)
	{
		if (!_Found.TryGetValue((control, device), out var target))
		{
			_Found[(control, device)] = target = control.Kind switch
			{
				RuntimeControlKind.Key => new KeyTargetDto { Key = Key.FromKeyboard(control.Number) },
				RuntimeControlKind.MouseButton => control.Number is >= (int)OutputMouseButton.Left and <= (int)OutputMouseButton.X2 ? new MouseButtonTargetDto { Button = (OutputMouseButton)control.Number } : null,
				_ => SourceOf(control, device) is { } source
					? ModeRoutes.For(work).Where(static row => row.Block is null).Select(static row => row.Line.Route).OfType<ButtonRouteDto>()
						.FirstOrDefault(route => route.Source.Equals(source) && route.Target is not IUnsupportedDto)?.Target
					: null,
			};
		}

		return target;
	}

	/// <summary>What was pressed and becomes no step, each once.</summary>
	public ImmutableArray<LeftOutControl> LeftOut(MacroRecording recording) =>
		[..recording.Used.Where(used => Of(used.Control, used.Device) is null).Select(used => new LeftOutControl(NameOf(used.Control, used.Device), WhyNot(used.Control, used.Device))).Distinct()];

	private string NameOf(RuntimeControl control, ConnectedDevice? device) => SourceOf(control, device) is { } source
		? new RouteText(work.Document).SourceOf(source).Full
		: $"{device?.ProductName ?? "Mouse"}, button {control.Number}";

	private LeftOutReason WhyNot(RuntimeControl control, ConnectedDevice? device)
	{
		if (device is null)
		{
			return LeftOutReason.NoStep;
		}

		// A macro, a mode that it switches, or a second function: none of them is one output that is down for as long as the button.
		return SourceOf(control, device) is { } source && DocumentParts.Of(work.Document with { Routes = [..ModeRoutes.For(work).Where(static row => row.Block is null).Select(static row => row.Line.Route)] }).Contains(source)
			? LeftOutReason.DoesMore
			: LeftOutReason.DoesNothing;
	}

	private ButtonSourceDto? SourceOf(RuntimeControl control, ConnectedDevice? device)
	{
		if (device is null || devices is null || DevicesModel.Match(work.Document, devices).FirstOrDefault(match => match.Current is { } current && ListenClient.IsSame(current, device))?.Alias is not { } alias)
		{
			return null;
		}

		return control.Kind == RuntimeControlKind.Hat && ListenMessages.HatOf(control) is var (hat, direction)
			? new HatSourceDto { Device = alias, Hat = hat, Direction = direction }
			: new DeviceButtonSourceDto { Device = alias, Button = control.Number };
	}
}

/// <summary>Why a control that was pressed while a macro was recorded is no step.</summary>
public enum LeftOutReason
{
	DoesNothing,
	DoesMore,

	/// <summary>No step can press it.</summary>
	NoStep,
}

/// <param name="Name">As everywhere on the page.</param>
/// <param name="Reason">Why it is no step.</param>
public readonly record struct LeftOutControl(string Name, LeftOutReason Reason)
{
	/// <summary>While it is recorded.</summary>
	public string Now => $"{Name} {Why(Reason, true)}";

	/// <summary>Once the recording is over. Null if nothing was left out.</summary>
	public static string? Afterwards(IEnumerable<LeftOutControl> controls) =>
		string.Join(' ', controls.GroupBy(static control => control.Reason).Select(static group => group.Count() == 1
			? $"{group.First().Name} wasn’t recorded. It {Why(group.Key, true)}."
			: $"{string.Join(", ", group.Select(static control => control.Name))} weren’t recorded. They {Why(group.Key, false)}.")) is { Length: > 0 } text ? text : null;

	private static string Why(LeftOutReason reason, bool isOne) => reason switch
	{
		LeftOutReason.DoesNothing => isOne ? "does nothing in this mode" : "do nothing in this mode",
		LeftOutReason.DoesMore => isOne ? "does more in this mode than a step can do" : "do more in this mode than a step can do",
		_ => "can’t be pressed by a step",
	};
}
