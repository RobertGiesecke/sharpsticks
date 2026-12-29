using System.Collections.Immutable;
using System.Text.Json;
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

/// <summary>
/// Asks the app to listen on every connected device, whether the profile knows it or not, and keeps what
/// reacted (library design, "Listen rules"). One for each window that listens; disposing it ends the listening.
/// </summary>
public sealed class ListenClient : IDisposable
{
	private readonly HostConnection _Host;
	private readonly Func<bool> _HasFocus;
	private readonly IDisposable[] _Listeners;
	private readonly List<HeardControl> _Heard = [];

	// By candidate: how often it was pressed in all, and how many of these presses were the page's own.
	private readonly Dictionary<int, (int Presses, int Own)> _Presses = [];
	private int? _Round;
	private bool _IsOver;

	/// <param name="host">The app.</param>
	/// <param name="hasFocus">
	/// Whether keys and clicks go to this page right now. The app can't tell them from others, so a key or a
	/// mouse button that goes down then is the page's own and no answer.
	/// </param>
	public ListenClient(HostConnection host, Func<bool> hasFocus)
	{
		_Host = host;
		_HasFocus = hasFocus;
		_Listeners =
		[
			host.On(ListenMessages.ListeningType, OnListening), host.On(ListenMessages.CandidateType, OnCandidate), host.On(ListenMessages.EndedType, OnEnded),
		];
	}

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
	public void Start(ImmutableArray<string> accept) => _ = AskAsync("listen.start", json =>
	{
		json.WriteStartArray("accept");
		foreach (var kind in accept)
		{
			json.WriteStringValue(kind);
		}

		json.WriteEndArray();
	});

	/// <summary>Forgets what was found and listens anew. What is still on its way from before is dropped.</summary>
	public void Clear()
	{
		Last = null;
		_Round = null;
		_Heard.Clear();
		_Presses.Clear();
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
		try
		{
			(_Round, Devices) = ListenMessages.ReadListening(message);
		}
		catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
		{
			return;
		}

		Last = null;
		_Heard.Clear();
		_Presses.Clear();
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
			var (presses, own) = _Presses.GetValueOrDefault(candidate.Number);
			if (candidate.Presses > presses && _HasFocus())
			{
				own += candidate.Presses - presses;
			}

			_Presses[candidate.Number] = (candidate.Presses, own);
			if (candidate.Presses <= own)
			{
				return;
			}

			candidate = candidate with { Presses = candidate.Presses - own };
		}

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
public sealed class HeardList<T>
	where T : class
{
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
	}

	private readonly Dictionary<string, Entry?> _ByKey = [];
	private readonly List<Entry> _Entries = [];
	private long _Presses;

	public IReadOnlyList<Entry> Entries => _Entries;

	/// <summary>
	/// The one that was probably meant: the axis that went furthest if that is at least <see cref="Meant"/>, else
	/// the button that was pressed last, else the axis that went furthest.
	/// </summary>
	public Entry? Likely
	{
		get
		{
			var axis = _Entries.Where(static entry => !entry.IsButton).MaxBy(static entry => entry.Amount);
			return axis is { Amount: >= Meant } ? axis : _Entries.Where(static entry => entry.IsButton).MaxBy(static entry => entry.PressedAt) ?? axis;
		}
	}

	/// <summary>A button was pressed.</summary>
	/// <param name="key">The same for the same control, from whatever source.</param>
	/// <param name="presses">How often the source has seen it pressed. Only a higher number than its last one is a new press.</param>
	/// <param name="make">Makes the line for a control that is new here. Null if the control is no answer.</param>
	/// <returns>Whether anything has changed.</returns>
	public bool Press(string key, int presses, Func<T?> make)
	{
		if (Of(key, isButton: true, make) is not { } entry || presses <= entry.Presses)
		{
			return false;
		}

		entry.Presses = presses;
		entry.PressedAt = ++_Presses;
		return true;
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
