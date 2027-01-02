using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// The process of a profile, or what only reads its inputs, made up: a test says which mode it is in, and where its routes and its
/// controls are. A page gets what it asks for, first all of it and then each change.
/// </summary>
internal sealed class LiveRun : IProfileTelemetry
{
	/// <summary>What a page has asked for.</summary>
	public sealed record Question(string ProfileId, ImmutableArray<string> Routes, bool Controls)
	{
		/// <summary>The extensions whose lists are on screen.</summary>
		public ImmutableArray<string> Extensions { get; init; } = [];
	}

	private const int Middle = 1000;

	private readonly EditorHost _Host;
	private readonly LiveMessageWriter _Writer = new();
	private readonly Dictionary<string, RouteSample> _Routes = [];
	private readonly Dictionary<string, double?[]> _Parts = [];
	private readonly Dictionary<string, StepSample[]> _Steps = [];
	private readonly Dictionary<LiveEntry, ControlSample> _Controls = [];
	private readonly HashSet<string> _Unplugged = [];
	private Action<string>? _Tell;
	private TelemetrySink? _Send;
	private LiveLayout? _Layout;

	/// <summary>The last one with controls that another one has replaced.</summary>
	private LiveLayout? _Before;

	private uint _Number;

	/// <summary>The app sends the values of this from now on.</summary>
	public LiveRun(EditorHost host)
	{
		_Host = host;
		host.Services = host.Services with { Telemetry = this };
	}

	/// <summary>Only the inputs are read, because the profile doesn't run.</summary>
	public bool IsWatch { get; set; }

	/// <summary>It can't be read, for example because a device isn't connected. Who asks then gets nothing.</summary>
	public bool IsStuck { get; set; }

	/// <summary>Its library knows nothing of the steps of a modifier.</summary>
	public bool IsOldLibrary { get; init; }

	/// <summary>What keeps parts of the profile from working. Null: no part of it can say that.</summary>
	public ImmutableArray<(SetupPartKind Kind, string Key, string Text)>? Problems { get; private set; }

	/// <summary>Texts that nobody has to do anything about.</summary>
	public HashSet<string> NoFaults { get; } = [];

	/// <summary>They are others now.</summary>
	public void Say(params (SetupPartKind Kind, string Key, string Text)[] problems)
	{
		Problems = [..problems];
		SendProblems();
	}

	/// <summary>The profile that runs now has nothing that could say something.</summary>
	public void Forget()
	{
		Problems = null;
		SendAll();
	}

	private void SendProblems()
	{
		if (_Layout is { HasProblems: true } layout && Problems is { } problems)
		{
			_Writer.BeginProblems(layout);
			foreach (var (kind, key, text) in problems)
			{
				_Writer.AddProblem(kind, key, text, !NoFaults.Contains(text));
			}

			_Send!(_Writer.Written);
		}
	}

	/// <summary>All questions, the last one at the end.</summary>
	public List<Question> Asked { get; } = [];

	public string Mode { get; private set; } = "main";

	/// <summary>An axis between 0 and 2000.</summary>
	/// <param name="value">Where it is, from -1 to 1.</param>
	/// <param name="output">What the route makes of it. Null for the same.</param>
	/// <param name="isActive">Whether the mode uses the route.</param>
	public static RouteSample Axis(double value, double? output = null, bool isActive = true) => new()
	{
		Active = isActive, Available = true, Raw = (int)((value + 1.0) * Middle), RawMin = 0, RawMax = 2 * Middle, Normalized = value, Scaled = value, Modified = output ?? value,
		Output = isActive ? output ?? value : null,
	};

	/// <summary>An axis whose output is smoothed.</summary>
	/// <param name="value">Where the input is.</param>
	/// <param name="position">Where the output is by now.</param>
	public static RouteSample Smoothed(double value, double position) => Axis(value) with { Position = position };

	public static RouteSample Button(bool isPressed, bool isActive = true) =>
		new() { Active = isActive, Available = true, Normalized = isPressed ? 1.0 : 0.0, Output = isActive ? isPressed ? 1.0 : 0.0 : null };

	/// <param name="route">Its id.</param>
	/// <param name="sample">Its values.</param>
	/// <param name="parts">What each output gets of a route that has two. Null for nothing.</param>
	public void Set(string route, RouteSample sample, params double?[] parts)
	{
		_Routes[route] = sample;
		_Parts[route] = parts;
		SendRoutes(false, route);
	}

	/// <summary>The same with what each step of its modifier does.</summary>
	public void SetSteps(string route, RouteSample sample, params StepSample[] steps)
	{
		_Steps[route] = steps;
		Set(route, sample);
	}

	/// <summary>Another mode is on.</summary>
	public void Enter(string mode)
	{
		var before = Mode;
		Mode = mode;
		if (_Layout is { } layout)
		{
			_Writer.WriteMode(layout, new(layout.Modes.IndexOf(mode), layout.Modes.IndexOf(before), LayerChangeCause.Hold));
			_Send!(_Writer.Written);
			SendRoutes(false);
		}
	}

	public void Move(string device, Axis axis, double value) => Set(device, RuntimeControlKind.Axis, (int)axis, new(true, (long)((value + 1.0) * Middle), 0, 2 * Middle));

	/// <summary>A computed input or a state that is a button.</summary>
	/// <param name="value">Null while something that it reads isn't there.</param>
	public void SetComputed(string id, bool? value) => SetComputed(id, new ControlSample(value is not null, value == true ? 1 : 0));

	/// <summary>The computed inputs that are axes. All others are buttons.</summary>
	public ImmutableArray<string> ComputedAxes { get; init; } = [];

	/// <summary>Those that are values.</summary>
	public ImmutableArray<string> ComputedValues { get; init; } = [];

	public void MoveComputed(string id, double? value) => SetComputed(id, new ControlSample(value is not null, 0, Position: value ?? 0.0));

	private void SetComputed(string id, ControlSample sample)
	{
		var layout = _Layout!;
		var place = layout.Entries.Index().Single(entry => entry.Item.Kind is RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedValue or RuntimeControlKind.ComputedButton && layout.Computed[entry.Item.Number].Source == id).Index;
		_Controls[layout.Entries[place]] = sample;
		SendControls(false, [place]);
	}

	public void Press(string device, int button, bool isPressed = true) => Set(device, RuntimeControlKind.Button, button, new(true, isPressed ? 1 : 0));

	/// <summary>A message for the question before that is only sent now.</summary>
	public void PressLate(string device, int button, bool isPressed = true)
	{
		var layout = _Before!;
		var place = layout.Entries.Index().Single(entry => entry.Item.Kind == RuntimeControlKind.Button && entry.Item.Number == button && layout.Devices[entry.Item.Group].Id == device).Index;
		_Writer.BeginControls(layout, false, 1.0);
		foreach (var group in Enumerable.Range(0, layout.GroupCount))
		{
			_Writer.AddGroup(group);
		}

		_Writer.AddControl(layout, place, new(true, isPressed ? 1 : 0));
		_Send!(_Writer.Written);
	}

	/// <param name="hat">From 1.</param>
	/// <param name="direction">Null when it is let go.</param>
	public void Push(string device, int hat, HatDirection? direction) => Set(device, RuntimeControlKind.Hat, hat, new(true, direction is { } pushed ? (int)pushed + 1 : 0));

	/// <summary>The axes of the mouse that are read. None in most profiles.</summary>
	public ImmutableArray<MouseAxis> MouseAxes { get; init; } = [];

	/// <param name="counts">All that it has moved so far, because a mouse has no position.</param>
	public void MoveMouse(MouseAxis axis, int counts)
	{
		var entry = _Layout!.Entries.Single(entry => entry.Kind == RuntimeControlKind.MouseAxis && entry.Number == (int)axis);
		_Controls[entry] = new(true, counts);
		SendControls(false, [_Layout.Entries.IndexOf(entry)]);
	}

	/// <summary>The device can't be read anymore.</summary>
	public void Unplug(string device)
	{
		_Unplugged.Add(device);
		SendControls(false, []);
	}

	/// <summary>The profile was changed, and from now on the values are those of what is stored.</summary>
	public void Restart() => SendAll();

	/// <summary>The app sends a message to the page that has asked.</summary>
	public void Tell(string message) => _Tell!(message);

	private void Set(string device, RuntimeControlKind kind, int number, ControlSample sample)
	{
		if (_Layout is not { Devices.IsEmpty: false })
		{
			_Unasked.Add(() => Set(device, kind, number, sample));
			return;
		}

		var entry = _Layout.Entries.Single(entry => entry.Kind == kind && entry.Number == number && _Layout.Devices[entry.Group].Id == device);
		_Controls[entry] = sample;
		if (!_IsStarting)
		{
			SendControls(false, [_Layout.Entries.IndexOf(entry)]);
		}
	}

	// What was done with the devices while no page asked for them. The next one that does learns it with all the rest.
	private readonly List<Action> _Unasked = [];
	private bool _IsStarting;

	public void Subscribe(object receiver, string profileId, ImmutableArray<string> routes, int maxHz, Action<string> send, TelemetrySink sendLive, bool controls = false, ImmutableArray<string> extensions = default)
	{
		Asked.Add(new(profileId, routes, controls) { Extensions = extensions.IsDefault ? [] : extensions });
		(_Tell, _Send) = (send, sendLive);
		SendAll();
	}

	/// <summary>What is sent from now on, and then all values.</summary>
	private void SendAll()
	{
		if (IsStuck)
		{
			_Layout = null;
			return;
		}

		var (id, routes, controls) = Asked[^1];
		var extensions = Asked[^1].Extensions;
		var profile = _Host.Stored(id);
		_Before = _Layout is { Devices.IsEmpty: false } ? _Layout : _Before;
		var layout = _Layout = new()
		{
			Number = ++_Number, Profile = id, Revision = _Host.Store.Revision(id), IsWatch = IsWatch, HasProblems = Problems is not null, Modes = [..profile.Layers!.Value.Select(static mode => mode.Id)],
			Routes = [..routes.Select(id => profile.Routes!.Value.Single(route => route.Id == id)).Select(route => new LiveRoute(route.Id, false, [..PartsOf(route), ..StepsOf(profile, route)]))],
			MouseAxes = controls ? MouseAxes : [],
			Offers = extensions.IsEmpty ? [] : [..Offers.Select((offers, index) => new LiveOffers(offers.Type, offers.Package, offers.Values.Length, index < OfferedDevices.Length ? OfferedDevices[index] : null))],
			Computed = !controls ? [] : [..(profile.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).Keys.Select(source => new LiveComputed(source, ComputedAxes.Contains(source), ComputedValues.Contains(source)))],
			Devices = !controls ? [] :
			[
				..profile.Devices!.Select(static device => new LiveDevice(device.Key,
					[..device.Value.Identities!["windows"].Axes!.Value], [..Enumerable.Range(1, device.Value.Identities["windows"].ButtonCount ?? 0)],
					[..Enumerable.Range(1, device.Value.Identities["windows"].HatCount ?? 0)])),
			],
		};
		_Writer.WriteLayout(layout);
		_Send!(_Writer.Written);
		SendProblems();
		SendOffers();
		SendRoutes(true, [..routes]);
		if (controls)
		{
			_IsStarting = true;
			_Unasked.ForEach(static change => change());
			_Unasked.Clear();
			_IsStarting = false;
			SendControls(true, [..Enumerable.Range(0, layout.Entries.Length)]);
		}
	}

	/// <summary>What the types of extensions say that offer something. Empty: what runs hasn't got them.</summary>
	public (string Type, string Package, OfferedState[] Values)[] Offers { get; set; } = [];

	/// <summary>The aliases of the devices that these are about, in the same order. Empty: about none.</summary>
	public string[] OfferedDevices { get; set; } = [];

	/// <summary>The number of everything that is one.</summary>
	public double OfferedNumber { get; set; }

	/// <summary>Why something has no data.</summary>
	public (string Text, bool IsFault) WhyNoOffer { get; set; } = ("The game isn’t running.", false);

	/// <summary>Sends them again after a change.</summary>
	public void SendOffers()
	{
		if (_Layout is not { Offers.IsEmpty: false } layout)
		{
			return;
		}

		_Writer.BeginOffers(layout);
		foreach (var state in Offers.SelectMany(static offers => offers.Values))
		{
			_Writer.AddOffer(state, state is OfferedState.Number or OfferedState.Share ? OfferedNumber : 0.0, state == OfferedState.NoData ? 1 : 0);
		}

		_Writer.EndOffers([WhyNoOffer]);
		_Send!(_Writer.Written);
	}

	private static ImmutableArray<string> PartsOf(RouteDto route) => route switch
	{
		MergedAxisRouteDto => ["target"],
		FineAxisRouteDto => ["coarse", "fine"],
		AbsoluteRelativeRouteDto => ["increase", "decrease"],
		SplitAxisRouteDto split => [..split.Lower.Target is null ? [] : new[] { "lower" }, ..split.Upper.Target is null ? [] : new[] { "upper" }],
		_ => [],
	};

	private IEnumerable<string> StepsOf(ProfileDocument profile, RouteDto route)
	{
		var count = IsOldLibrary ? 0 : ModifierChains.StepsThatRun(profile, ProfileEditor.ModifierStages.Get(route, route is MergedAxisRouteDto ? ProfileEditor.ModifierSlots.Result : string.Empty)).Length;
		// The merge itself is the first step, if something follows it.
		count += route is MergedAxisRouteDto && count > 0 ? 1 : 0;
		return Enumerable.Range(0, count > 1 ? count : 0).Select(LiveSteps.Name);
	}

	public void Unsubscribe(object receiver) => (_Tell, _Send, _Layout) = (null, null, null);

	private void SendRoutes(bool isFull, params string[] changed)
	{
		if (_Layout is not { } layout)
		{
			return;
		}

		_Writer.BeginRoutes(layout, isFull, 1.0, layout.Modes.IndexOf(Mode));
		foreach (var (place, route) in layout.Routes.Index())
		{
			if (changed.Contains(route.Id))
			{
				_Writer.AddRoute(place, _Routes.GetValueOrDefault(route.Id, Axis(0.0)));
				var parts = _Parts.GetValueOrDefault(route.Id, []);
				var steps = _Steps.GetValueOrDefault(route.Id, []);
				for (var part = 0; part < route.Parts.Length; part++)
				{
					if (LiveSteps.NumberOf(route.Parts[part]) is { } step)
					{
						_Writer.AddPart(step < steps.Length ? LiveSteps.ToPart(steps[step], isActive: true) : default);
						continue;
					}

					var output = part < parts.Length ? parts[part] : null;
					_Writer.AddPart(new() { Active = output is not null, Scaled = output, Modified = output, Output = output });
				}
			}
		}

		_Send!(_Writer.Written);
	}

	private void SendControls(bool isFull, int[] changed)
	{
		var layout = _Layout!;
		bool IsThere(int group) => group < 0 || group >= layout.Devices.Length || !_Unplugged.Contains(layout.Devices[group].Id);
		_Writer.BeginControls(layout, isFull, 1.0);
		foreach (var group in Enumerable.Range(0, layout.GroupCount).Where(IsThere))
		{
			_Writer.AddGroup(group);
		}

		foreach (var place in changed.Where(place => IsThere(layout.Entries[place].Group)))
		{
			var entry = layout.Entries[place];
			_Writer.AddControl(layout, place, _Controls.GetValueOrDefault(entry, entry.Kind == RuntimeControlKind.Axis ? new(true, Middle, 0, 2 * Middle) : new(true, 0)));
		}

		_Send!(_Writer.Written);
	}
}
