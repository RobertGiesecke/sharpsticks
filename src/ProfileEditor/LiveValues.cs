using System.Collections.Immutable;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One output of a route with two, such as the fine one of a fine axis. They share the input, so that is only in the route.</summary>
public sealed class LiveOutput
{
	/// <summary>Which output: "coarse" or "fine", "increase" or "decrease", "target" for a merged axis.</summary>
	public required string Target { get; init; }

	public bool Active { get; internal set; } = true;
	public double? Scaled { get; internal set; }
	public double? Modified { get; internal set; }
	public double? Output { get; internal set; }

	/// <inheritdoc cref="LiveSample.Position"/>
	public double? Position { get; internal set; }
}

/// <summary>What one of several modifiers of a route does that apply one after the other.</summary>
/// <param name="Input">What goes into it. Null while the running mode hides the route, like the others.</param>
/// <param name="Output">What comes out of it.</param>
/// <param name="Blend">The share of the precision curve in it, or the center of a trim. Null as well if it is neither.</param>
public readonly record struct LiveStep(double? Input, double? Output, double? Blend);

/// <summary>The latest values of one route of the running profile. One instance per route, changed by each message.</summary>
public sealed class LiveSample
{
	private readonly List<LiveOutput> _Parts = [];
	private readonly List<LiveStep> _Steps = [];
	private double? _Raw, _RawMin, _RawMax;

	/// <summary>Empty for a route with one output.</summary>
	public IReadOnlyList<LiveOutput> Parts => _Parts;

	/// <summary>
	/// If the route has several modifiers one after the other, as they run: those of a list inside of the list are among the
	/// others. Empty if it has one or none, and if the profile runs with a library that doesn't report them.
	/// </summary>
	public IReadOnlyList<LiveStep> Steps => _Steps;

	/// <summary>Null if the running profile reports no such output of the route.</summary>
	public LiveOutput? Part(string target)
	{
		foreach (var part in _Parts)
		{
			if (part.Target == target)
			{
				return part;
			}
		}

		return null;
	}

	/// <summary>False while the running mode hides the route. Its later stages then have no value.</summary>
	public bool Active { get; private set; } = true;

	/// <summary>Where the axis of the route was first is known, see <see cref="LiveControls.SeenAtRest"/>.</summary>
	internal bool IsSeen { get; set; }

	/// <summary>False if its device is missing.</summary>
	public bool Available { get; private set; } = true;

	/// <summary>Where the axis is, -1 to 1 over its travel, or over what was measured of that. Null for a mouse axis or a button.</summary>
	public double? Raw => _Raw is not { } raw || _RawMin is not { } min || _RawMax is not { } max || !(max > min) ? null
		: (raw - min) / (max - min) * 2.0 - 1.0 is var reported && _Ends is { } ends ? ends.Stretch(reported) : reported;

	// What the axis of the route really reaches, and the profile that says so.
	private AxisEnds? _Ends;
	private ProfileDocument? _EndsOf;

	internal void SetEnds(ProfileDocument document, string id)
	{
		if (!ReferenceEquals(document, _EndsOf))
		{
			(_Ends, _EndsOf) = (AxisMeasuring.OfRoute(document, id), document);
		}
	}

	public double? Normalized { get; private set; }
	public double? Scaled { get; private set; }
	public double? Modified { get; private set; }
	public double? Output { get; private set; }

	/// <summary>Where the output really is, if it is smoothed and doesn't have what the route wants. Otherwise null.</summary>
	public double? Position { get; private set; }

	/// <summary>The share of the precision curve in a blended curve.</summary>
	public double? Blend { get; private set; }

	/// <summary>For a macro: the output buttons, keys and mouse buttons that it holds down right now. Null if the running profile doesn't say.</summary>
	public IReadOnlyList<ButtonTargetDto>? Held { get; private set; }

	/// <summary>Whether the route goes on without its input, because the device of that is gone. Nothing is read then, and it has the value at rest.</summary>
	public bool IsLost { get; internal set; }

	// While the profile doesn't run, nobody gets the value at rest of a device that is gone.
	private bool _IsWatch;

	/// <summary>Whether the route works right now, so that its values take the place of the simulated input.</summary>
	public bool IsLive => Active && Available && Normalized is not null && !(IsLost && _IsWatch);

	/// <summary>Whether the running mode hides the route while its input is there and reports where it is.</summary>
	public bool IsIdle => !Active && Available && Raw is not null;

	/// <summary>Whether it is known where the input is, also while the running mode hides the route.</summary>
	public bool HasInput => IsLive || IsIdle;

	/// <summary>
	/// No device reports a computed axis, so the message has only its value after the route's invert and
	/// deadzone. The position it had before is worked out from that.
	/// </summary>
	internal void ReadPosition(AxisSourceDto source) =>
		(_Raw, _RawMin, _RawMax) = (Normalized is { } value ? DetailsInput.Raw(value, source) : null, -1.0, 1.0);

	/// <summary>Takes over the route that the message is at.</summary>
	internal void Read(LiveLayout layout, LiveRoutesReader message)
	{
		var sample = message.Sample;
		(Active, Available, _IsWatch) = (sample.Active, sample.Available, layout.IsWatch);
		(_Raw, _RawMin, _RawMax) = (sample.Raw, sample.RawMin, sample.RawMax);
		(Normalized, Scaled, Modified, Output, Blend) = (sample.Normalized, sample.Scaled, sample.Modified, sample.Output, sample.Blend);
		Position = sample.Position;
		var route = layout.Routes[message.Index];
		if (route.IsMacro)
		{
			var held = ImmutableArray.CreateBuilder<ButtonTargetDto>(message.Held.Count);
			foreach (var control in message.Held)
			{
				if (TargetOf(layout, control) is { } target)
				{
					held.Add(target);
				}
			}

			Held = held.DrainToImmutable();
		}

		// Another state of the profile can have fewer of them.
		_Steps.Clear();
		foreach (var values in message.Parts)
		{
			var target = route.Parts[values.Index];
			if (LiveSteps.NumberOf(target) is not null)
			{
				var (input, output, blend) = LiveSteps.Read(values);
				_Steps.Add(new(input, output, blend));
				continue;
			}

			var part = Part(target);
			if (part is null)
			{
				part = new() { Target = target };
				_Parts.Add(part);
			}

			(part.Active, part.Scaled, part.Modified, part.Output, part.Position) = (values.Active, values.Scaled, values.Modified, values.Output, values.Position);
		}
	}

	private static ButtonTargetDto? TargetOf(LiveLayout layout, LiveHeldControl held) => held.Kind switch
	{
		HeldControlKind.OutputButton => new OutputButtonTargetDto { Output = layout.Outputs[held.Output], Button = held.Number },
		HeldControlKind.OutputHat when held.Hat is var (hat, direction) => new OutputHatTargetDto { Output = layout.Outputs[held.Output], Hat = hat, Direction = direction },
		HeldControlKind.Key => new KeyTargetDto { Key = new(held.Number) },
		HeldControlKind.ExtensionOutput => layout.Targets[held.Number],
		_ when (InputSynthesis.Mouse.OutputMouseButton)held.Number is var button && Enum.IsDefined(button) => new MouseButtonTargetDto { Button = button },
		_ => null,
	};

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

	/// <summary>Followed by the parts that say why there are no values. No route has this id.</summary>
	internal const string TroubleKey = "\0trouble";

	private const int MaxHz = 60;

	// Most of what is in the way at first is over by then, such as the start of the process.
	private static readonly TimeSpan TroublePatience = TimeSpan.FromSeconds(2);

	// Scrolling asks at most this often.
	private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(80);
	private static readonly TimeSpan LookAgainAfter = TimeSpan.FromSeconds(1);

	// Longer than a process needs that has to be started again.
	private static readonly TimeSpan OldPatience = TimeSpan.FromSeconds(3);

	private readonly HostConnection _Host;
	private readonly IDisposable[] _Listeners;
	private readonly Dictionary<string, LiveSample> _Samples = [];
	private readonly Dictionary<string, List<LivePart>> _Parts = [];
	private readonly List<LiveScreen> _Screens = [];
	private readonly List<LiveUser> _Users = [];
	private List<LivePart> _ToDraw = [];

	/// <summary>The list that was drawn last, for the next message. Null while it is being drawn.</summary>
	private List<LivePart>? _Drawn = [];

	/// <summary><see cref="Collect"/>, made once.</summary>
	private readonly Action<string> _Collect;

	private HashSet<string> _Subscribed = [];
	private (string ProfileId, string? Branch, int Revision)? _SubscribedTo;
	private (string? RouteId, int Revision, bool IsOtherBranch) _Shown;
	private ProfileDocument? _ShownApplied;

	// The state before the one that is stored now, while the watcher still gives the values of that one.
	private (int Revision, ProfileDocument Document)? _Old;
	private bool _HasNewSource;
	private int _SeenCount;
	private bool _HasOldControls;
	private int _ControlLists;
	private bool _HasControls;

	/// <summary>Drawn again when <see cref="HasControls"/> gets true. No route has such an id.</summary>
	internal const string ControlsKey = "\0controls";

	/// <summary>The controls are asked for, and the first message with them is here. What isn't in it has no data.</summary>
	internal bool HasControls => _HasControls && _IsControlsRead;

	private bool _IsControlsRead;

	/// <summary>The packages whose lists are on screen. One can be there twice for a moment, while a list takes the place of another.</summary>
	private readonly List<string> _OfferLists = [];
	private ImmutableArray<string> _SubscribedOffers = [];

	/// <summary>What the values are about that come now. Null until the app has said it for what is on screen.</summary>
	private LiveLayout? _Layout;

	private long _LookedAt;
	private bool _WasRunning;
	private (ImmutableSortedDictionary<string, DeviceDto> Devices, DevicesReport Report)? _Looked;

	// A message can still be on its way when the page learns that the profile has stopped. Not the
	// same as "not running": simulated values come without a running profile.
	private bool _IsStopped;
	private bool _IsDue;
	private bool _IsBusy;
	private bool _IsOver;

	/// <summary>Something isn't said before it has lasted for a while.</summary>
	private sealed class Trouble
	{
		public bool IsShown { get; set; }
	}

	private readonly TimeProvider _Clock;
	private WatchObstacle? _Obstacle;
	private bool _IsUnavailable;

	/// <summary>Null while nothing is in the way, as far as the page knows.</summary>
	private Trouble? _Trouble;

	/// <summary>By the id of the device: those that are connected and can't be read.</summary>
	private readonly Dictionary<string, Trouble> _Unreadable = new(ProfileIds.Comparer);

	public LiveValues(HostConnection host, TimeProvider clock)
	{
		_Host = host;
		_Clock = clock;
		Controls = new(clock);
		_Collect = Collect;
		_Listeners =
		[
			host.On("events.dropped", OnDropped), host.On("telemetry.state", OnState),
		];
		host.LiveReceived += OnLive;
		host.LostChanged += OnLostChanged;
	}

	/// <summary>Values that nobody keeps up to date aren't shown. A new connection has no subscription yet.</summary>
	private void OnLostChanged()
	{
		// An app that was started again counts its questions from the beginning.
		(_SubscribedTo, _Subscribed, _HasControls, _Layout) = (null, [], false, null);
		if (_Host.IsLost)
		{
			SetObstacle(null);
			Forget();
		}
		else
		{
			SubscribeSoon();
		}
	}

	/// <summary>The time of the page, for what waits or measures with the values.</summary>
	internal TimeProvider Clock => _Clock;

	/// <summary>The app that the values come from.</summary>
	public HostConnection Host => _Host;

	/// <summary>Why the app has no values of a profile that doesn't run. Null for the first moment.</summary>
	public WatchObstacle? Obstacle => _Trouble is { IsShown: true } ? _Obstacle : null;

	/// <summary>The app that the page belongs to has no values at all.</summary>
	public bool IsUnavailable => _IsUnavailable && _Trouble is { IsShown: true };

	/// <summary>Whether a device can't be read although it is connected. False for the first moment.</summary>
	/// <param name="device">Its id in the profile.</param>
	public bool IsUnreadable(string device) => _Unreadable.GetValueOrDefault(device) is { IsShown: true };

	/// <summary>The app tries again to read the devices, see <see cref="RetryAsync"/>.</summary>
	public bool IsRetrying { get; private set; }

	/// <summary>For when the process that reads the devices has failed. If it does again, <see cref="Obstacle"/> says why.</summary>
	public async Task RetryAsync()
	{
		if (IsRetrying || Work is not { } work)
		{
			return;
		}

		IsRetrying = true;
		Collect(TroubleKey);
		Draw();
		try
		{
			await _Host.AskAsync("telemetry.retry", json => WriteWatched(json, work));
		}
		catch (HostException)
		{
			IsRetrying = false;
			Collect(TroubleKey);
			Draw();
		}
	}

	/// <summary>The user is at this window. If others have more profiles open than can be watched, this one is watched now.</summary>
	public void ComeBack()
	{
		if (_Obstacle is { Kind: WatchObstacleKind.Limit })
		{
			_SubscribedTo = null;
			SubscribeSoon();
		}
	}

	private string? Branch => _Shown.IsOtherBranch ? Work?.Branch : null;

	private void WriteWatched(Utf8JsonWriter json, Workspace work)
	{
		json.WriteString("profile", work.ProfileId);
		if (Branch is { } branch)
		{
			json.WriteString("branch", branch);
		}
	}

	private void OnState(JsonElement message)
	{
		var branch = message.TryGetProperty("branch"u8, out var named) ? named.GetString() : null;
		if (Work is not { } work || !ProfileIds.Comparer.Equals(message.GetProperty("profile"u8).GetString(), work.ProfileId) || branch != Branch)
		{
			return;
		}

		var obstacle = WatchObstacle.Read(message);
		if (obstacle is not null)
		{
			// Nobody keeps the last values up to date.
			_Old = null;
			Forget();
		}

		SetObstacle(obstacle, obstacle is null || message.TryGetProperty("retried"u8, out _));
	}

	/// <param name="obstacle">Null if there is none anymore.</param>
	/// <param name="isOutcome">Whether it can be what came of <see cref="RetryAsync"/>. A new subscription is told the known reason once more, also in the middle of that.</param>
	private void SetObstacle(WatchObstacle? obstacle, bool isOutcome = true)
	{
		if (_Obstacle == obstacle && !(IsRetrying && isOutcome))
		{
			return;
		}

		(_Obstacle, IsRetrying) = (obstacle, false);
		// Another reason than before is said at once.
		if (obstacle is null && !_IsUnavailable)
		{
			_Trouble = null;
		}
		else if (_Trouble is null)
		{
			_ = ShowLaterAsync(_Trouble = new(), TroubleKey);
		}

		Collect(TroubleKey);
		Draw();
	}

	private async Task ShowLaterAsync(Trouble trouble, string key)
	{
		await Task.Delay(TroublePatience, _Clock);
		trouble.IsShown = true;
		Collect(key);
		TellUnreadable();
		Draw();
	}

	/// <summary>The status of a device says it too, wherever that is shown.</summary>
	private void TellUnreadable()
	{
		if (Work is { } work)
		{
			DevicesView.Of(work).SetUnreadable(_Unreadable.Where(static device => device.Value.IsShown).Select(static device => device.Key));
		}
	}

	/// <summary>Finds the devices that are connected and that the process can't read all the same.</summary>
	private void LookForUnreadable()
	{
		if (Work is not { } work)
		{
			return;
		}

		var isOther = false;
		foreach (var device in Controls.DeviceIds)
		{
			var isUnreadable = Controls.IsAvailable(device) == false && DevicesView.Of(work).StateOf(device) == DeviceState.Connected;
			if (isUnreadable == _Unreadable.ContainsKey(device))
			{
				continue;
			}

			isOther = true;
			var key = ControlsModel.DeviceGroup(device);
			if (isUnreadable)
			{
				var trouble = _Unreadable[device] = new();
				_ = ShowLaterAsync(trouble, key);
			}
			else
			{
				_Unreadable.Remove(device);
			}

			Collect(key);
		}

		if (isOther)
		{
			TellUnreadable();
		}
	}

	/// <summary>"Tune while running", for this connection.</summary>
	public LiveTuning Tuning => field ??= new(_Host);

	/// <summary>The profile on screen runs, and the page shows the branch that does.</summary>
	public bool IsRunning => _WasRunning;

	/// <summary>
	/// The branch on screen is paused: its inputs are only read then, as while nothing runs. <see cref="IsWatch"/> alone doesn't
	/// say that, because a profile that has just started is still watched for a moment.
	/// </summary>
	public bool IsPaused { get; private set; }

	public void SetPaused(bool isPaused)
	{
		if (isPaused != IsPaused)
		{
			// It is said beside the values.
			IsPaused = isPaused;
			Collect(ModeKey);
			Draw();
		}
	}

	/// <summary>The name of the branch that runs while the page shows another one of the profile. Null if the profile doesn't run, or the branch on screen does.</summary>
	public string? RunningBranch { get; private set; }

	/// <summary>What the game gets instead of the values of a route on screen. Null if it gets those, or nothing.</summary>
	/// <param name="preview">Set if the route has changes that are not applied.</param>
	/// <param name="sample">The values of the route.</param>
	internal string? NoteOf(LivePreview? preview, LiveSample sample) =>
		RunningBranch is { } branch ? $"The game gets “{branch}” until “Run this branch”."
		// A profile that has just started is still watched for a moment.
		: IsRunning && (IsPaused || !IsWatch) ? preview?.Note(sample)
		: null;

	/// <summary>What the devices report, for as long as somebody has asked with <see cref="ShowControls"/>.</summary>
	public LiveControls Controls { get; }

	/// <summary>What keeps parts of the profile from working, for as long as anything is asked for.</summary>
	public LiveProblems Problems { get; } = new();

	/// <summary>There are controls that weren't reported before, or another one moved last (then it is true).</summary>
	public event Action<bool>? ControlsChanged;

	/// <summary>After every message about the controls. For something that looks for a press or a movement itself.</summary>
	public event Action? ControlsRead;

	/// <summary>Forgets how far the axes of a device have moved.</summary>
	/// <param name="group">The device, as the Inputs list names it.</param>
	public void ForgetTravel(string group)
	{
		Controls.ForgetTravel(group, Collect);
		Draw();
	}

	/// <summary>Asks for every control of the devices, not only for routes. Dispose the result to stop that.</summary>
	public IDisposable ShowControls()
	{
		_ControlLists++;
		SubscribeSoon();
		return new ControlsRequest(this);
	}

	/// <summary>What the entries of extensions say, for as long as somebody has asked with <see cref="ShowOffers"/>.</summary>
	internal LiveOfferValues Offers { get; } = new();

	/// <summary>Asks for everything that an extension offers by name, whether the profile has it or not. Dispose the result to stop that.</summary>
	/// <param name="package">The id of the extension.</param>
	public IDisposable ShowOffers(string package)
	{
		_OfferLists.Add(package);
		SubscribeSoon();
		return new OffersRequest(this, package);
	}

	private sealed class OffersRequest(LiveValues values, string package) : IDisposable
	{
		public void Dispose()
		{
			values._OfferLists.Remove(package);
			values.SubscribeSoon();
		}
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

	/// <summary>
	/// The state of the profile that the values belong to: the one that was applied or saved last, or for a moment
	/// still the one before.
	/// </summary>
	public ProfileDocument? Source => _Old?.Document ?? Work?.Applied;

	/// <summary>It is known of another axis where it was when it was read first, see <see cref="LiveControls.SeenAtRest(string)"/>.</summary>
	public event Action? RestSeen;

	/// <summary><see cref="Source"/> is another one without a change of the profile.</summary>
	public event Action? SourceChanged;

	/// <summary>The id of the mode the running profile is in. Null if nothing runs, as far as the page knows.</summary>
	public string? Mode { get; private set; }

	/// <summary>
	/// The values come from a profile that doesn't run: its inputs are read, and nothing goes out. Parts
	/// that show the mode are drawn again when this changes.
	/// </summary>
	public bool IsWatch { get; private set; }

	public LiveSample? Of(string? routeId) => routeId is null ? null : _Samples.GetValueOrDefault(routeId);

	/// <summary>Called each time the page is drawn.</summary>
	/// <param name="work">What it shows.</param>
	/// <param name="isRunning">Whether that runs.</param>
	/// <param name="isOtherBranch">Whether it is a branch that doesn't run even if the profile does.</param>
	/// <param name="runningBranch">See <see cref="RunningBranch"/>.</param>
	public void Show(Workspace work, bool isRunning, bool isOtherBranch = false, string? runningBranch = null)
	{
		SetMissing(work);
		Controls.SetEnds(work.Document.Devices, Collect);
		var shown = (work.RouteId, Revision: isOtherBranch ? 0 : work.Revision, isOtherBranch);
		var isOther = !ReferenceEquals(work, Work) || shown.Revision != _Shown.Revision;
		var isRunOther = isRunning != _WasRunning || runningBranch != RunningBranch;
		if (!isOther && shown == _Shown && !isRunOther)
		{
			return;
		}

		// Values of another profile or revision, or of one that has stopped, are not true any more.
		var hasStopped = _WasRunning && !isRunning;
		// A paused profile counts as running, and what keeps it from being watched is still true with a new revision.
		if (!ReferenceEquals(work, Work) || (isRunning && !_WasRunning) || isOtherBranch != _Shown.IsOtherBranch)
		{
			SetObstacle(null);
		}

		var isOtherProfile = !ReferenceEquals(work, Work);
		// Edits of a profile that doesn't run are saved all the time, and the watcher goes on in between. A branch that
		// isn't the profile has no revision, and another watcher.
		var goesOn = isOther && !isOtherProfile && !isRunning && !hasStopped && IsWatch && shown.Revision > 0 && !_Shown.IsOtherBranch;
		var isStale = (isOther || hasStopped) && !goesOn;
		if (goesOn && _Old is null)
		{
			_Old = (_Shown.Revision, _ShownApplied!);
			ForgetOldLater(_Shown.Revision);
		}
		else if (isStale)
		{
			_Old = null;
		}

		if (isOtherProfile || isOtherBranch != _Shown.IsOtherBranch)
		{
			_Layout = null;
		}

		_ShownApplied = work.Applied;
		if (isOtherProfile)
		{
			// What is known belongs to the old one, which can be shown again later.
			_Unreadable.Clear();
			TellUnreadable();
		}

		(Work, _Shown, _WasRunning, RunningBranch) = (work, shown, isRunning, runningBranch);
		if (isRunOther)
		{
			// Who gets the values is said beside them.
			Collect(ModeKey);
			Draw();
		}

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
			if (isOtherProfile)
			{
				// Both profiles can have the same revision. Until the new subscription, what comes is of the old one.
				(_SubscribedTo, _Subscribed, _HasControls) = (null, [], false);
				Controls.Clear(Collect);
			}

			Forget();
		}

		SubscribeSoon();
	}

	/// <summary>Keeps to the devices that are connected, as the list of devices says.</summary>
	private void SetMissing(Workspace work)
	{
		var view = DevicesView.Of(work);
		var (devices, report) = (view.Devices, view.Report);
		if (_Looked is var (known, looked) && ReferenceEquals(known, devices) && ReferenceEquals(looked, report))
		{
			return;
		}

		_Looked = (devices, report);
		if (Controls.SetMissing(new(devices.Keys.Where(alias => view.StateOf(alias) == DeviceState.Missing), ProfileIds.Comparer), Collect))
		{
			_SubscribedTo = null;
			SubscribeSoon();
		}

		LookForUnreadable();
		Draw();
	}

	private void Forget()
	{
		_Samples.Clear();
		Controls.Reset(Collect);
		Problems.Clear(Collect);
		Offers.Clear(Collect);
		LookForUnreadable();
		IsWatch = false;
		SetMode(null);
		foreach (var id in _Parts.Keys)
		{
			Collect(id);
		}

		Draw();
	}

	/// <summary>The watcher may not get to the new state at all, for example if that needs a device that isn't connected.</summary>
	private async void ForgetOldLater(int revision)
	{
		await Task.Delay(OldPatience, _Clock);
		if (_IsOver || _Old?.Revision != revision)
		{
			return;
		}

		_Old = null;
		Forget();
		SourceChanged?.Invoke();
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

	internal void Add(LiveUser user)
	{
		_Users.Add(user);
		SubscribeSoon();
	}

	internal void Remove(LiveUser user)
	{
		_Users.Remove(user);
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
				await Task.Delay(Pause, _Clock);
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
		_LookedAt = _Clock.GetTimestamp();
		if (Work is not { } work)
		{
			return;
		}

		var wanted = new HashSet<string>();
		foreach (var screen in _Screens)
		{
			wanted.UnionWith(screen.Visible());
		}

		foreach (var user in _Users)
		{
			wanted.UnionWith(user.Routes);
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

		var target = (work.ProfileId, Branch, _Shown.Revision);
		// Without any route, the controls keep the subscription alive: a connection says how it is even then.
		var controls = _ControlLists > 0 || wanted.Count == 0;
		ImmutableArray<string> offers = [.._OfferLists.Concat(_Screens.SelectMany(static screen => screen.VisiblePackages())).Distinct(ProfileIds.Comparer).Order(StringComparer.OrdinalIgnoreCase)];
		if (_SubscribedTo == target && _HasControls == controls && _SubscribedOffers.SequenceEqual(offers) && _Subscribed.SetEquals(wanted))
		{
			return;
		}

		if (!controls)
		{
			Controls.Reset(Collect);
			_IsControlsRead = false;
		}

		if (offers.IsEmpty)
		{
			Offers.Clear(Collect);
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
		(_SubscribedTo, _Subscribed, _HasControls, _SubscribedOffers) = (target, wanted, controls, offers);
		try
		{
			await _Host.AskAsync("telemetry.subscribe", json =>
			{
				WriteWatched(json, work);
				json.WriteStartArray("routes");
				foreach (var id in wanted)
				{
					json.WriteStringValue(id);
				}

				json.WriteEndArray();
				json.WriteNumber("maxHz", MaxHz);
				json.WriteBoolean("controls", controls);
				if (!offers.IsEmpty)
				{
					json.WriteStartArray("extensions");
					foreach (var package in offers)
					{
						json.WriteStringValue(package);
					}

					json.WriteEndArray();
				}
			});
		}
		catch (HostException exception)
		{
			// Without live values the page works with the simulated input. That is no problem to report.
			if (exception.Code == "telemetry.unavailable")
			{
				_IsOver = _IsUnavailable = true;
				_ = ShowLaterAsync(_Trouble = new(), TroubleKey);
			}
		}
	}

	private void OnLive(ReadOnlySpan<byte> message)
	{
		var isKnown = LiveMessage.TryReadHeader(message, out var kind, out var number);
		if (isKnown && kind == LiveMessageKind.Layout)
		{
			if (LiveLayout.Parse(number, message[LiveMessage.HeaderSize..].ToArray()) is { } next)
			{
				Take(next);
				return;
			}
		}
		else if (isKnown)
		{
			// Of a question that this page or another one has asked before. The answer to the last one has everything.
			if (_Layout is not { } layout || layout.Number != number)
			{
				return;
			}

			switch (kind)
			{
				case LiveMessageKind.Routes when LiveRoutesReader.TryRead(layout, message, out var routes):
					OnRoutes(layout, routes);
					if (!routes.Rest.IsEmpty)
					{
						OnLive(routes.Rest);
					}

					return;
				case LiveMessageKind.Controls when LiveControlsReader.TryRead(layout, message, out var controls):
					OnControls(layout, controls);
					return;
				case LiveMessageKind.Problems when LiveProblemsReader.TryRead(message, out var problems):
					// Not IsCurrent, which forgets what is old: that waits for the values, so that nothing is drawn without any.
					if ((!_IsStopped || layout.IsWatch) && (layout.Revision == _Shown.Revision || layout.Revision == _Old?.Revision))
					{
						Problems.Read(problems, _Collect);
						Draw();
					}

					return;
				case LiveMessageKind.Offers when LiveOffersReader.TryRead(layout, message, out var offers):
					// They are the same whatever the profile does with them. Only those of one that has stopped are old.
					if ((!_IsStopped || layout.IsWatch) && !_SubscribedOffers.IsEmpty)
					{
						Offers.Read(offers, _Collect);
						Draw();
					}

					return;
				case LiveMessageKind.Mode when LiveMessage.TryReadMode(layout, message, out var change):
					if (!_IsStopped || layout.IsWatch)
					{
						SetMode(layout.Modes[change.Layer]);
						Draw();
					}

					return;
			}
		}

		// Only a mistake in the program can do that, and asking again would bring the same.
		Console.Error.WriteLine($"Live values can't be read: {kind}, {message.Length} bytes.");
	}

	/// <summary>Of several pages that show the same profile, each one gets the answers to all their questions.</summary>
	private void Take(LiveLayout layout)
	{
		if (Work is { } work && ProfileIds.Comparer.Equals(layout.Profile, work.ProfileId) && layout.Branch == Branch && !(layout.Number < _Layout?.Number))
		{
			_Layout = layout;
			Offers.Take(layout.Offers, _SubscribedOffers, _Collect);
			if (!layout.HasProblems)
			{
				Problems.Clear(_Collect);
			}

			Draw();
		}
	}

	/// <summary>Whether values are about what the page shows. Also learns from it who sends them.</summary>
	private bool IsCurrent(int number, bool isWatch)
	{
		// Another revision runs until the page has the reply to its Apply. It subscribes again then and gets all values.
		// After a stop, only a watcher still sends something true.
		if (_IsStopped && !isWatch || Work is null || number != _Shown.Revision && number != _Old?.Revision)
		{
			return false;
		}

		SetObstacle(null);
		if (_Old is not null && number == _Shown.Revision)
		{
			// Its first message has all routes. What isn't in there has no values anymore.
			foreach (var id in _Samples.Keys)
			{
				Collect(id);
			}

			_Samples.Clear();
			_Old = null;
			_HasNewSource = _HasOldControls = true;
		}

		if (IsWatch != isWatch)
		{
			IsWatch = isWatch;
			Collect(ModeKey);
		}

		return true;
	}

	private void OnControls(LiveLayout layout, LiveControlsReader message)
	{
		// Without the check for the subscription, a late message would show values that are not kept up to date.
		if (!_HasControls || !IsCurrent(layout.Revision, layout.IsWatch))
		{
			return;
		}

		if (_HasOldControls && message.IsFull)
		{
			// Those that aren't in there can't be read anymore.
			Controls.Reset(Collect);
			_HasOldControls = false;
		}

		if (!HasControls)
		{
			_IsControlsRead = true;
			Collect(ControlsKey);
		}

		var version = Controls.Version;
		var isOther = Controls.Read(layout, message, _Collect);
		LookForUnreadable();
		Draw();
		TellSource();
		if (isOther || version != Controls.Version)
		{
			ControlsChanged?.Invoke(isOther);
		}

		ControlsRead?.Invoke();
	}

	private void OnRoutes(LiveLayout layout, LiveRoutesReader message)
	{
		if (!IsCurrent(layout.Revision, layout.IsWatch))
		{
			return;
		}

		SetMode(layout.Modes[message.Mode]);
		while (message.MoveNext())
		{
			var id = layout.Routes[message.Index].Id;
			if (!_Subscribed.Contains(id))
			{
				continue;
			}

			if (!_Samples.TryGetValue(id, out var sample))
			{
				_Samples[id] = sample = new();
			}

			sample.Read(layout, message);
			AfterReading(id, sample);
		}

		Draw();
		TellSource();
		LookAgain();
	}

	private void AfterReading(string id, LiveSample sample)
	{
		sample.SetEnds(Source!, id);
		sample.IsLost = sample is { Available: true, Raw: null, Normalized: not null } && IsLost(id);
		if (!sample.IsSeen && sample.Raw is { } raw)
		{
			sample.IsSeen = true;
			See(id, raw);
		}

		if (ComputedInputs.AxisOf(Source!, id, Work!.Kinds) is { } computed)
		{
			sample.ReadPosition(computed);
		}

		Collect(id);
	}

	/// <summary>By itself, because it makes an object for what it looks for, and <see cref="AfterReading"/> comes with each value.</summary>
	private void See(string id, double raw)
	{
		// The values belong to this state of the profile. In the one on screen, the route may read another axis already.
		if (Source!.Routes.OrEmpty().FirstOrDefault(known => known.Id == id) is { } read && RouteReading.InputAxis(read) is DeviceAxisSourceDto axis)
		{
			Controls.See(LiveControls.KeyOf(axis), raw);
		}
	}

	// This is asked for every message, so it makes no garbage.
	private bool IsLost(string id)
	{
		foreach (var route in Source!.Routes.OrEmpty())
		{
			if (route.Id == id)
			{
				return IsLost(route);
			}
		}

		return false;
	}

	/// <param name="route">One whose input has no position. Of a merged axis that is only said of the first one, and it goes on with the second.</param>
	private bool IsLost(RouteDto route) => RouteReading.InputAxis(route) is DeviceAxisSourceDto axis
		// Steps never say where their axis is, only when they press.
		&& (route is not StepsRouteDto || DeviceWaits.IsGone(Work!, axis))
		&& (route is not MergedAxisRouteDto { Second.Source: var second }
			|| second is DeviceAxisSourceDto other && (ProfileIds.Comparer.Equals(other.Device, axis.Device) || DeviceWaits.IsGone(Work!, other)));

	/// <summary>The browser tells no component when the window gets taller.</summary>
	private void LookAgain()
	{
		if (_Clock.GetElapsedTime(_LookedAt) > LookAgainAfter)
		{
			SubscribeSoon();
		}
	}

	/// <summary>After the values of the message, so that nothing is drawn without any.</summary>
	private void TellSource()
	{
		if (_HasNewSource)
		{
			_HasNewSource = false;
			SourceChanged?.Invoke();
		}

		if (_SeenCount != Controls.SeenCount)
		{
			_SeenCount = Controls.SeenCount;
			RestSeen?.Invoke();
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

		var parts = _ToDraw;
		(_ToDraw, _Drawn) = (_Drawn ?? [], null);
		foreach (var part in parts)
		{
			part.Refresh();
		}

		parts.Clear();
		_Drawn = parts;
	}

	public void Dispose()
	{
		_IsOver = true;
		_Host.LiveReceived -= OnLive;
		_Host.LostChanged -= OnLostChanged;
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
	private (LiveValues Values, string Key)? _AlsoFollowed;
	private (LiveValues Values, ImmutableArray<string> Keys)? _AllFollowed;
	private long? _PressedAt;
	private bool _IsWaiting;

	/// <summary>Null where nothing is live, for example without a connection.</summary>
	[CascadingParameter] public LiveValues? Values { get; set; }

	[Parameter] public string? RouteId { get; set; }

	protected virtual string? Key => RouteId;

	/// <summary>Something else whose changes draw the part again, such as a control of a device.</summary>
	protected virtual string? AlsoKey => null;

	/// <summary>The same for a part that shows something of any number of controls.</summary>
	protected virtual ImmutableArray<string> MoreKeys => [];

	protected LiveSample? Sample => Values?.Of(Key);

	/// <summary><see cref="Key"/> as it was when the parameters were set. Not made again with each message, as that one can be.</summary>
	protected string? FollowedKey => _Followed?.Key;

	/// <summary>The same of <see cref="AlsoKey"/>. Null if that is the same as <see cref="Key"/>.</summary>
	protected string? AlsoFollowedKey => _AlsoFollowed?.Key;

	protected TimeProvider Clock => Values?.Clock ?? TimeProvider.System;

	protected override void OnParametersSet()
	{
		(LiveValues, string)? next = Values is { } values && Key is { } key ? (values, key) : null;
		if (_Followed != next)
		{
			Dispose();
			_Followed = next;
			_Followed?.Values.Add(_Followed.Value.Key, this);
		}

		(LiveValues, string)? also = Values is { } all && AlsoKey is { } other && other != Key ? (all, other) : null;
		if (_AlsoFollowed != also)
		{
			_AlsoFollowed?.Values.Remove(_AlsoFollowed.Value.Key, this);
			_AlsoFollowed = also;
			_AlsoFollowed?.Values.Add(_AlsoFollowed.Value.Key, this);
		}

		FollowMore(Values is null ? [] : MoreKeys);
		Update();
	}

	private void FollowMore(ImmutableArray<string> keys)
	{
		if (_AllFollowed is { } before)
		{
			if (before.Values == Values && before.Keys.AsSpan().SequenceEqual(keys.AsSpan()))
			{
				return;
			}

			foreach (var key in before.Keys)
			{
				before.Values.Remove(key, this);
			}

			_AllFollowed = null;
		}

		if (!keys.IsEmpty)
		{
			_AllFollowed = (Values!, keys);
			foreach (var key in keys)
			{
				Values!.Add(key, this);
			}
		}
	}

	/// <summary>Works out what to show.</summary>
	/// <returns>False if that looks as before.</returns>
	protected virtual bool Update() => true;

	/// <summary>How far an axis is from where it rests, see <see cref="PictureZoneView.Level"/>. 0 without a value.</summary>
	protected double AwayFromRest(DeviceAxisSourceDto axis) => Values is { Work: { } work, Controls: var controls } && controls.Of(axis) is { } value
		? PictureZoneView.Level(value, DetailsInput.Rest(work.Document, axis, work.Kinds, controls.SeenAtRest(LiveControls.KeyOf(axis))))
		: 0.0;

	/// <summary>Whether to show a button as pressed: for a moment longer than it is, if the press was very short.</summary>
	protected bool ShowsPress(bool isPressed) => ShowsPress(isPressed, ref _PressedAt);

	/// <inheritdoc cref="ShowsPress(bool)"/>
	/// <param name="pressedAt">When it began, for a part that shows several buttons.</param>
	private bool ShowsPress(bool isPressed, ref long? pressedAt)
	{
		if (isPressed)
		{
			pressedAt ??= Clock.GetTimestamp();
			return true;
		}

		if (Values is not null && pressedAt is { } start && ShowPressFor - Clock.GetElapsedTime(start) is var left && left > TimeSpan.Zero)
		{
			RefreshAfter(left);
			return true;
		}

		pressedAt = null;
		return false;
	}

	/// <summary>Whether to show a part of a group as used: its button is pressed, or its axis is away from where it rests.</summary>
	/// <param name="group">The device, as the lists name it.</param>
	/// <param name="line">The input. Null if the part has none.</param>
	/// <param name="axis">The same input, if it is an axis.</param>
	/// <param name="pressedAt">Where to keep when the press began.</param>
	protected bool IsUsed(string group, ControlLine? line, DeviceAxisSourceDto? axis, ref long? pressedAt)
	{
		return axis is not null ? AwayFromRest(axis) > 0.0 : line is not null && ShowsPress(IsPressed(line.Origin) || line.TwinOrigin is { } twin && IsPressed(twin), ref pressedAt);

		bool IsPressed(string origin) => Values?.Controls.Of(group, origin)?.Value is { } value && value != 0.0;
	}

	/// <summary>Works out once more what to show, for something that ends without a message.</summary>
	protected async void RefreshAfter(TimeSpan time)
	{
		if (_IsWaiting)
		{
			return;
		}

		_IsWaiting = true;

		// The browser can be a little early, and what is left is less than a millisecond then. A delay of that is over at once, so this
		// would run inside of the update that asked for it, which then takes back what was drawn: the next press or notch looks as if it was shown already.
		await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(Math.Ceiling(time.TotalMilliseconds), 1.0)), Clock);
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
		_AlsoFollowed?.Values.Remove(_AlsoFollowed.Value.Key, this);
		_AlsoFollowed = null;
		FollowMore([]);
		_PressedAt = null;
	}
}
