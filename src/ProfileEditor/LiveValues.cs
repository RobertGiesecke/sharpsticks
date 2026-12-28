using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The latest values of one route of the running profile. One instance per route, changed by each message.</summary>
public sealed class LiveSample
{
	private double? _Raw, _RawMin, _RawMax;

	/// <summary>False while the running mode hides the route. Its later stages then have no value.</summary>
	public bool Active { get; private set; } = true;

	/// <summary>False if its device is missing.</summary>
	public bool Available { get; private set; } = true;

	/// <summary>What the device reports, -1 to 1 over its travel. Null for a mouse axis or a button.</summary>
	public double? Raw => _Raw is { } raw && _RawMin is { } min && _RawMax is { } max && max > min
		? (raw - min) / (max - min) * 2.0 - 1.0
		: null;

	public double? Normalized { get; private set; }
	public double? Scaled { get; private set; }
	public double? Modified { get; private set; }
	public double? Output { get; private set; }

	/// <summary>The share of the precision curve in a blended curve.</summary>
	public double? Blend { get; private set; }

	/// <summary>Whether the route works right now, so that its values take the place of the simulated input.</summary>
	public bool IsLive => Active && Available && Normalized is not null;

	/// <summary>Takes over what the message has. What it doesn't have is unchanged.</summary>
	internal void Read(JsonElement route)
	{
		foreach (var field in route.EnumerateObject())
		{
			if (field.NameEquals("active"u8))
			{
				Active = field.Value.ValueKind != JsonValueKind.False;
			}
			else if (field.NameEquals("available"u8))
			{
				Available = field.Value.ValueKind != JsonValueKind.False;
			}
			else if (field.NameEquals("raw"u8))
			{
				_Raw = Number(field.Value);
			}
			else if (field.NameEquals("rawMin"u8))
			{
				_RawMin = Number(field.Value);
			}
			else if (field.NameEquals("rawMax"u8))
			{
				_RawMax = Number(field.Value);
			}
			else if (field.NameEquals("normalized"u8))
			{
				Normalized = Number(field.Value);
			}
			else if (field.NameEquals("scaled"u8))
			{
				Scaled = Number(field.Value);
			}
			else if (field.NameEquals("modified"u8))
			{
				Modified = Number(field.Value);
			}
			else if (field.NameEquals("output"u8))
			{
				Output = Number(field.Value);
			}
			else if (field.NameEquals("blend"u8))
			{
				Blend = Number(field.Value);
			}

			//TODO: "parts", the second output of fine and absolute-relative axes.
		}
	}

	private static double? Number(JsonElement value) => value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
}

/// <summary>
/// What the running profile does right now. Holds the one subscription of the page, which covers the
/// rows on screen and the selected route, and draws only the <see cref="LivePart"/>s of routes that changed.
/// </summary>
// The values come from what runs. For a route with changes that are not applied, LivePreview works out what is shown.
public sealed class LiveValues : IDisposable
{
	/// <summary>Followed by the parts that show the running mode instead of a route. No route has this id.</summary>
	internal const string ModeKey = "\0mode";

	private const int MaxHz = 60;

	// Scrolling asks at most this often.
	private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(80);
	private static readonly TimeSpan LookAgainAfter = TimeSpan.FromSeconds(1);

	private readonly HostConnection _Host;
	private readonly IDisposable[] _Listeners;
	private readonly Dictionary<string, LiveSample> _Samples = [];
	private readonly Dictionary<string, List<LivePart>> _Parts = [];
	private readonly List<LiveScreen> _Screens = [];
	private readonly List<LivePart> _ToDraw = [];

	private HashSet<string> _Subscribed = [];
	private (string ProfileId, int Revision)? _SubscribedTo;
	private (string? RouteId, int Revision) _Shown;
	private int _ControlLists;
	private bool _HasControls;
	private long _LookedAt;
	private bool _WasRunning;

	// A message can still be on its way when the page learns that the profile has stopped. Not the
	// same as "not running": simulated values come without a running profile.
	private bool _IsStopped;
	private bool _IsDue;
	private bool _IsBusy;
	private bool _IsOver;

	public LiveValues(HostConnection host)
	{
		_Host = host;
		_Listeners =
		[
			host.On("telemetry", OnTelemetry), host.On("controls", OnControls), host.On("layer.changed", OnLayerChanged),
			host.On("events.dropped", OnDropped),
		];
	}

	/// <summary>What the devices report, for as long as somebody has asked with <see cref="ShowControls"/>.</summary>
	public LiveControls Controls { get; } = new();

	/// <summary>There are controls that weren't reported before, or another one moved last (then it is true).</summary>
	public event Action<bool>? ControlsChanged;

	/// <summary>Asks for every control of the devices, not only for routes. Dispose the result to stop that.</summary>
	public IDisposable ShowControls()
	{
		_ControlLists++;
		SubscribeSoon();
		return new ControlsRequest(this);
	}

	private sealed class ControlsRequest(LiveValues values) : IDisposable
	{
		public void Dispose()
		{
			values._ControlLists--;
			values.SubscribeSoon();
		}
	}

	// A lost change would never come again. The first message after subscribing has all values and the mode.
	private void OnDropped(JsonElement message)
	{
		_SubscribedTo = null;
		SubscribeSoon();
	}

	public Workspace? Work { get; private set; }

	/// <summary>The id of the mode the running profile is in. Null if nothing runs, as far as the page knows.</summary>
	public string? Mode { get; private set; }

	/// <summary>
	/// The values come from a profile that doesn't run: its inputs are read, and nothing goes out. Parts
	/// that show the mode are drawn again when this changes.
	/// </summary>
	public bool IsWatch { get; private set; }

	private static bool IsFromWatch(JsonElement message) =>
		message.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String && source.ValueEquals("watch"u8);

	public LiveSample? Of(string? routeId) => routeId is null ? null : _Samples.GetValueOrDefault(routeId);

	/// <summary>Called each time the page is drawn.</summary>
	public void Show(Workspace work, bool isRunning)
	{
		var shown = (work.RouteId, work.Revision);
		var isOther = !ReferenceEquals(work, Work) || shown.Revision != _Shown.Revision;
		if (!isOther && shown == _Shown && isRunning == _WasRunning)
		{
			return;
		}

		// Values of another profile or revision, or of one that has stopped, are not true any more.
		var hasStopped = _WasRunning && !isRunning;
		var isStale = isOther || hasStopped;
		var isOtherProfile = !ReferenceEquals(work, Work);
		(Work, _Shown, _WasRunning) = (work, shown, isRunning);
		if (hasStopped)
		{
			_IsStopped = true;
			// A watcher may have sent its first values already, and they are cleared below.
			_SubscribedTo = null;
		}
		else if (_IsStopped && isRunning)
		{
			// The first values may have come before the news that it runs again, so ask for all of them.
			_IsStopped = false;
			_SubscribedTo = null;
		}

		if (isStale)
		{
			_Samples.Clear();
			if (isOtherProfile)
			{
				Controls.Clear(Collect);
			}
			else
			{
				Controls.Reset(Collect);
			}

			IsWatch = false;
			SetMode(null);
			foreach (var id in _Parts.Keys)
			{
				Collect(id);
			}

			Draw();
		}

		SubscribeSoon();
	}

	internal void Add(string routeId, LivePart part)
	{
		if (!_Parts.TryGetValue(routeId, out var parts))
		{
			_Parts[routeId] = parts = [];
		}

		parts.Add(part);
	}

	internal void Remove(string routeId, LivePart part)
	{
		if (_Parts.TryGetValue(routeId, out var parts) && parts.Remove(part) && parts.Count == 0)
		{
			_Parts.Remove(routeId);
		}
	}

	internal void Add(LiveScreen screen)
	{
		_Screens.Add(screen);
		SubscribeSoon();
	}

	internal void Remove(LiveScreen screen)
	{
		_Screens.Remove(screen);
		SubscribeSoon();
	}

	/// <summary>The rows on screen may be others now.</summary>
	internal async void SubscribeSoon()
	{
		_IsDue = true;
		if (_IsBusy || _IsOver)
		{
			return;
		}

		_IsBusy = true;
		try
		{
			while (_IsDue && !_IsOver)
			{
				await Task.Delay(Pause);
				_IsDue = false;
				if (!_IsOver)
				{
					await SubscribeAsync();
				}
			}
		}
		catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The connection is gone, and the page says so.
			_IsOver = true;
		}
		finally
		{
			_IsBusy = false;
		}
	}

	private async Task SubscribeAsync()
	{
		_LookedAt = Stopwatch.GetTimestamp();
		if (Work is not { } work)
		{
			return;
		}

		var wanted = new HashSet<string>();
		foreach (var screen in _Screens)
		{
			wanted.UnionWith(screen.Visible());
		}

		if (work.RouteId is { } selected)
		{
			wanted.Add(selected);
		}

		if (wanted.Count == 0 && work.Document.Routes.OrEmpty() is [var any, ..])
		{
			// An empty list would end the subscription, and with it the running mode in the tree.
			wanted.Add(any.Id);
		}

		var target = (work.ProfileId, work.Revision);
		var controls = _ControlLists > 0;
		if (_SubscribedTo == target && _HasControls == controls && _Subscribed.SetEquals(wanted))
		{
			return;
		}

		if (!controls)
		{
			Controls.Reset(Collect);
		}

		// Their values won't be kept up to date any more.
		foreach (var id in _Subscribed.Except(wanted))
		{
			if (_Samples.Remove(id))
			{
				Collect(id);
			}
		}

		Draw();
		(_SubscribedTo, _Subscribed, _HasControls) = (target, wanted, controls);
		try
		{
			await _Host.AskAsync("telemetry.subscribe", json =>
			{
				json.WriteString("profile", work.ProfileId);
				json.WriteStartArray("routes");
				foreach (var id in wanted)
				{
					json.WriteStringValue(id);
				}

				json.WriteEndArray();
				json.WriteNumber("maxHz", MaxHz);
				json.WriteBoolean("controls", controls);
			});
		}
		catch (HostException exception)
		{
			// Without live values the page works with the simulated input. That is no problem to report.
			_IsOver |= exception.Code == "telemetry.unavailable";
		}
	}

	/// <summary>Whether a message with values is about what the page shows. Also learns from it who sends the values.</summary>
	private bool IsCurrent(JsonElement message)
	{
		// Another revision runs until the page has the reply to its Apply. It subscribes again then and gets all values.
		// After a stop, only a watcher still sends something true.
		var isWatch = IsFromWatch(message);
		if (_IsStopped && !isWatch || Work is null || !message.TryGetProperty("revision", out var revision) || !revision.TryGetInt32(out var number)
		    || number != Work.Revision)
		{
			return false;
		}

		if (IsWatch != isWatch)
		{
			IsWatch = isWatch;
			Collect(ModeKey);
		}

		return true;
	}

	private void OnControls(JsonElement message)
	{
		// Without the check for the subscription, a late message would show values that are not kept up to date.
		if (!_HasControls || !IsCurrent(message))
		{
			return;
		}

		var version = Controls.Version;
		var isOther = Controls.Read(message, Collect);
		Draw();
		if (isOther || version != Controls.Version)
		{
			ControlsChanged?.Invoke(isOther);
		}
	}

	private void OnTelemetry(JsonElement message)
	{
		if (!IsCurrent(message))
		{
			return;
		}

		if (message.TryGetProperty("layer", out var layer) && layer.ValueKind == JsonValueKind.String)
		{
			SetMode(layer.GetString());
		}

		if (message.TryGetProperty("routes", out var routes) && routes.ValueKind == JsonValueKind.Array)
		{
			foreach (var route in routes.EnumerateArray())
			{
				if (route.GetProperty("route").GetString() is not { } id || !_Subscribed.Contains(id))
				{
					continue;
				}

				if (!_Samples.TryGetValue(id, out var sample))
				{
					_Samples[id] = sample = new();
				}

				sample.Read(route);
				Collect(id);
			}
		}

		Draw();

		// The browser tells no component when the window gets taller.
		if (Stopwatch.GetElapsedTime(_LookedAt) > LookAgainAfter)
		{
			SubscribeSoon();
		}
	}

	private void OnLayerChanged(JsonElement message)
	{
		if ((!_IsStopped || IsFromWatch(message)) && message.TryGetProperty("layer", out var layer) && layer.ValueKind == JsonValueKind.String)
		{
			SetMode(layer.GetString());
			Draw();
		}
	}

	private void SetMode(string? mode)
	{
		if (mode != Mode)
		{
			Mode = mode;
			Collect(ModeKey);
		}
	}

	private void Collect(string routeId)
	{
		if (_Parts.TryGetValue(routeId, out var parts))
		{
			_ToDraw.AddRange(parts);
		}
	}

	// From a list of its own, because drawing a part can add and remove others.
	private void Draw()
	{
		if (_ToDraw.Count == 0)
		{
			return;
		}

		LivePart[] parts = [.._ToDraw];
		_ToDraw.Clear();
		foreach (var part in parts)
		{
			part.Refresh();
		}
	}

	public void Dispose()
	{
		_IsOver = true;
		foreach (var listener in _Listeners)
		{
			listener.Dispose();
		}
	}
}

/// <summary>A small component that shows something of one route and draws itself again when that changes.</summary>
public abstract class LivePart : ComponentBase, IDisposable
{
	// A press can last a single message, which is too short to see.
	private static readonly TimeSpan ShowPressFor = TimeSpan.FromMilliseconds(150);

	private (LiveValues Values, string Key)? _Followed;
	private long? _PressedAt;
	private bool _IsWaiting;

	/// <summary>Null where nothing is live, for example without a connection.</summary>
	[CascadingParameter] public LiveValues? Values { get; set; }

	[Parameter] public string? RouteId { get; set; }

	protected virtual string? Key => RouteId;

	protected LiveSample? Sample => Values?.Of(Key);

	protected override void OnParametersSet()
	{
		(LiveValues, string)? next = Values is { } values && Key is { } key ? (values, key) : null;
		if (_Followed != next)
		{
			Dispose();
			_Followed = next;
			_Followed?.Values.Add(_Followed.Value.Key, this);
		}

		Update();
	}

	/// <summary>Works out what to show.</summary>
	/// <returns>False if that looks as before.</returns>
	protected virtual bool Update() => true;

	/// <summary>Whether to show a button as pressed: for a moment longer than it is, if the press was very short.</summary>
	protected bool ShowsPress(bool isPressed)
	{
		if (isPressed)
		{
			_PressedAt ??= Stopwatch.GetTimestamp();
			return true;
		}

		if (_PressedAt is { } start && ShowPressFor - Stopwatch.GetElapsedTime(start) is var left && left > TimeSpan.Zero)
		{
			RefreshAfter(left);
			return true;
		}

		_PressedAt = null;
		return false;
	}

	private async void RefreshAfter(TimeSpan time)
	{
		if (_IsWaiting)
		{
			return;
		}

		_IsWaiting = true;
		await Task.Delay(time);
		_IsWaiting = false;
		if (_Followed is not null)
		{
			Refresh();
		}
	}

	internal void Refresh()
	{
		if (Update())
		{
			StateHasChanged();
		}
	}

	public void Dispose()
	{
		_Followed?.Values.Remove(_Followed.Value.Key, this);
		_Followed = null;
		_PressedAt = null;
	}
}
