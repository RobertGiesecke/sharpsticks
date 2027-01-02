using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.App;

/// <summary>
/// Made-up live values, to look at the editor without devices: every input moves slowly, and the mode
/// changes now and then. Only for <c>sharpsticks editor</c> with <see cref="Variable"/> set to 1. With
/// "watch", the values say that they come from a profile that doesn't run, and the controls of the
/// devices move one after the other, to look at how the page finds them. "held" is the same with a device that is
/// connected and can't be read, and with "stopped" there are no values, because the process that reads them has ended.
/// </summary>
internal sealed class SimulatedTelemetry(IProfileStore store) : IProfileTelemetry, IDisposable
{
	private const string Variable = "SHARPSTICKS_SIMULATE";
	private const double SecondsPerMode = 5.0;
	private const int RawMax = 65535;

	private readonly Lock _Gate = new();
	private readonly Dictionary<object, CancellationTokenSource> _Running = new(ReferenceEqualityComparer.Instance);
	private readonly Stopwatch _Clock = Stopwatch.StartNew();
	private uint _LastNumber;

	/// <summary>Whether the values are those of a profile that runs, see <c>SimulatedRun</c>.</summary>
	public static bool SimulatesRun => Environment.GetEnvironmentVariable(Variable) is "1" or "blend";

	/// <summary>Null unless the environment asks for it.</summary>
	public static SimulatedTelemetry? FromEnvironment(IProfileStore store, TextWriter asked) => Environment.GetEnvironmentVariable(Variable) switch
	{
		"1" => new(store) { Asked = asked },
		"blend" => new(store) { Asked = asked, SendsBlend = true },
		"watch" => new(store) { Asked = asked, IsWatch = true },
		"held" => new(store) { Asked = asked, IsWatch = true, HoldsDevice = true },
		"stopped" => new(store) { Asked = asked, IsWatch = true, Obstacle = new(WatchObstacleKind.Stopped, "The process ended with code 134.") },
		_ => null,
	};

	/// <summary>Gets what the page asks for, for checks of it. It is nothing for the log.</summary>
	public TextWriter Asked { get; init; } = Console.Error;

	private bool IsWatch { get; init; }

	/// <summary>Another program has the first device of each profile.</summary>
	private bool HoldsDevice { get; init; }

	/// <summary>Why there are no values. Trying again takes a moment and doesn't help.</summary>
	private WatchObstacle? Obstacle { get; init; }

	private static readonly TimeSpan _Try = TimeSpan.FromSeconds(1.5);

	private readonly Dictionary<object, (string Key, Action<string> Send)> _Waiting = new(ReferenceEqualityComparer.Instance);

	public void Retry(string profileId) => _ = Task.Run(async () =>
	{
		await Task.Delay(_Try).ConfigureAwait(false);
		lock (_Gate)
		{
			foreach (var (key, send) in _Waiting.Values.Where(waiting => waiting.Key == profileId))
			{
				send(WatchObstacle.ToLine(key, Obstacle, isRetried: true));
			}
		}
	});

	/// <summary>Says which devices are pulled out. Null: none ever is.</summary>
	public SimulatedPlugs? Plugs
	{
		get;
		set => (field, MissingOf) = (value, value is null ? null : value.Missing);
	}

	/// <summary>The devices of a profile that are pulled out right now. Comes with <see cref="Plugs"/>; set alone by a test.</summary>
	internal Func<string, ImmutableHashSet<string>>? MissingOf { get; set; }

	/// <summary>The real source doesn't send the position of a blended curve yet, so this one only does when asked with "blend".</summary>
	private bool SendsBlend { get; init; }

	public void Subscribe(object receiver, string profileId, ImmutableArray<string> routes, int maxHz, Action<string> send, TelemetrySink sendLive, bool controls = false, ImmutableArray<string> extensions = default)
	{
		// The browser checks read this to see what the page asks for.
		Asked.WriteLine($"telemetry.subscribe {profileId} {maxHz} Hz, {(controls ? "controls, " : null)}{(extensions.IsDefaultOrEmpty ? null : $"all of {string.Join(' ', extensions)}, ")}{routes.Length} routes: {string.Join(' ', routes)}");
		var stop = new CancellationTokenSource();
		lock (_Gate)
		{
			End(receiver);
			if (routes.IsEmpty && !controls && extensions.IsDefaultOrEmpty)
			{
				return;
			}

			if (Obstacle is not null)
			{
				_Waiting[receiver] = (profileId, send);
				send(WatchObstacle.ToLine(profileId, Obstacle));
				return;
			}

			_Running[receiver] = stop;
		}

		var number = Interlocked.Increment(ref _LastNumber);
		_ = Task.Run(() => SendAsync(number, profileId, routes, maxHz, controls, extensions.OrEmpty(), sendLive, stop.Token));
	}

	public void Unsubscribe(object receiver)
	{
		lock (_Gate)
		{
			End(receiver);
		}
	}

	public void Dispose()
	{
		lock (_Gate)
		{
			foreach (var receiver in _Running.Keys.ToArray())
			{
				End(receiver);
			}
		}
	}

	private void End(object receiver)
	{
		_Waiting.Remove(receiver);
		if (_Running.Remove(receiver, out var stop))
		{
			stop.Cancel();
		}
	}

	private async Task SendAsync(uint number, string profileId, ImmutableArray<string> routes, int maxHz, bool controls, ImmutableArray<string> extensions, TelemetrySink send, CancellationToken stop)
	{
		Simulation? simulation = null;
		LiveLayout? layout = null;
		var revision = 0;
		int? layer = null;
		var writer = new LiveMessageWriter();
		var isFull = true;
		// By their places in the layout.
		Sample[] sent = [];
		int[] sentControls = [];
		var offersDue = TimeSpan.Zero;
		using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / maxHz));
		try
		{
			while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
			{
				if (simulation is null || revision != RevisionOf(profileId))
				{
					revision = RevisionOf(profileId);
					simulation = Read(profileId);
					if (simulation is null)
					{
						return;
					}

					layout = simulation.Describe(number, profileId, revision, routes, controls, extensions);
					(sent, sentControls, isFull, layer) = (new Sample[layout.Routes.Length], new int[layout.Entries.Length], true, null);
					writer.WriteLayout(layout);
					send(writer.Written);
					if (layout.HasProblems)
					{
						writer.BeginProblems(layout);
						foreach (var (id, text) in simulation.NoData)
						{
							writer.AddProblem(SetupPartKind.Source, id, text);
						}

						foreach (var (id, (text, isFault)) in simulation.Connections)
						{
							writer.AddProblem(SetupPartKind.Connection, id, text, isFault);
						}

						foreach (var (key, text) in simulation.Companions)
						{
							writer.AddProblem(SetupPartKind.Companion, key, text);
						}

						send(writer.Written);
					}
				}

				var time = _Clock.Elapsed;
				var (now, cause) = simulation.LayerAt(time.TotalSeconds);
				var isOther = layer != now;
				if (isOther && layer is { } before)
				{
					writer.WriteMode(layout!, new(now, before, cause));
					send(writer.Written);
				}

				layer = now;
				var missing = MissingOf?.Invoke(WatchKey.Split(profileId).ProfileId);
				if (HoldsDevice && simulation.Controls.Select(static control => control.Device).FirstOrDefault(static device => device is not null) is { } held)
				{
					missing = (missing ?? []).Add(held);
				}

				simulation.Lose(missing ?? [], time.TotalSeconds);
				var hasChanged = isOther;
				writer.BeginRoutes(layout!, isFull, time.TotalMilliseconds, now);
				for (var place = 0; place < layout!.Routes.Length; place++)
				{
					if (simulation.At(layout.Routes[place].Id, now, time.TotalSeconds) is not { } sample)
					{
						continue;
					}

					sample = SendsBlend || sample.IsTrim ? sample : sample with { Blend = null };
					if (isFull || sent[place] != sample)
					{
						sent[place] = sample;
						hasChanged = true;
						Write(writer, layout, place, sample);
					}
				}

				var (hasMoved, length) = (false, writer.Written.Length);
				if (controls)
				{
					WriteControls(writer, layout, simulation, missing, time, isFull, sentControls, hasChanged, out hasMoved);
				}

				if (hasMoved || hasChanged)
				{
					send(hasMoved ? writer.Written : writer.Written[..length]);
				}

				isFull = false;
				if (!layout.Offers.IsEmpty && time >= offersDue)
				{
					offersDue = time + TimeSpan.FromSeconds(0.2);
					simulation.WriteOffers(writer, layout, time.TotalSeconds);
					send(writer.Written);
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception exception)
		{
			// Nobody waits for this task, so a mistake in here would go unnoticed.
			Console.Error.WriteLine(exception);
		}
	}

	private static void Write(LiveMessageWriter writer, LiveLayout layout, int place, in Sample sample)
	{
		writer.AddRoute(place, new()
		{
			Active = sample.Active,
			Available = sample.Available,
			Raw = (int?)sample.Raw,
			RawMin = sample.Raw is null ? null : 0,
			RawMax = sample.Raw is null ? null : RawMax,
			Normalized = Rounded(sample.Normalized),
			Scaled = Rounded(sample.Scaled),
			Modified = Rounded(sample.Modified),
			Output = Rounded(sample.Output),
			Blend = Rounded(sample.Blend),
			Position = Rounded(sample.Position),
		});
		foreach (var name in layout.Routes[place].Parts)
		{
			if (LiveSteps.NumberOf(name) is { } number)
			{
				var step = sample.Steps.Items is { IsDefault: false } steps ? LiveSteps.ToPart(steps[number], isActive: true) : default;
				writer.AddPart(step with { Scaled = Rounded(step.Scaled), Modified = Rounded(step.Modified), Output = Rounded(step.Output) });
				continue;
			}

			var part = sample.First is { } first && first.Target == name ? first : sample.Second is { } second && second.Target == name ? second : default;
			writer.AddPart(new() { Active = part.Output is not null, Scaled = Rounded(part.Scaled), Modified = Rounded(part.Modified), Output = Rounded(part.Output) });
		}

		if (!layout.Routes[place].IsMacro)
		{
			return;
		}

		writer.BeginHeld();
		foreach (var target in sample.Held ?? [])
		{
			writer.AddHeld(target switch
			{
				OutputButtonTargetDto button => new(HeldControlKind.OutputButton, layout.Outputs.IndexOf(button.Output), button.Button),
				OutputHatTargetDto hat => LiveHeldControl.OfHat(layout.Outputs.IndexOf(hat.Output), hat.Hat, hat.Direction),
				KeyTargetDto key => new(HeldControlKind.Key, 0, key.Key.Code),
				CustomButtonTargetDto custom => new(HeldControlKind.ExtensionOutput, 0, layout.Targets.IndexOf(custom)),
				_ => new(HeldControlKind.MouseButton, 0, (int)((MouseButtonTargetDto)target).Button),
			});
		}
	}

	private static double? Rounded(double? value) => value is { } number ? Math.Round(number, 5) : null;

	private static void WriteControls(LiveMessageWriter writer, LiveLayout layout, Simulation simulation, ImmutableHashSet<string>? missing, TimeSpan time, bool isFull, int[] sent,
		bool followsRoutes, out bool hasMoved)
	{
		hasMoved = false;
		writer.BeginControls(layout, isFull, time.TotalMilliseconds, followsRoutes);
		for (var group = 0; group < layout.GroupCount; group++)
		{
			if (group >= layout.Devices.Length || missing?.Contains(layout.Devices[group].Id) != true)
			{
				writer.AddGroup(group);
			}
		}

		for (var place = 0; place < layout.Entries.Length; place++)
		{
			var control = simulation.Controls[place];
			var isLost = control.Device is { } device && missing?.Contains(device) == true;
			var value = isLost ? Unavailable : simulation.At(control, time.TotalSeconds);
			if (!isFull && sent[place] == value)
			{
				continue;
			}

			sent[place] = value;
			hasMoved = true;
			// A device that is pulled out has no values, as in what a real profile sends.
			if (!isLost)
			{
				writer.AddControl(layout, place, value == Unavailable ? default : layout.Entries[place].Kind switch
				{
					RuntimeControlKind.Axis => new(true, value, 0, RawMax),
					RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedValue => new(true, 0, Position: value / ComputedSteps),
					RuntimeControlKind.MouseAxis or RuntimeControlKind.Hat => new(true, value),
					_ => new(true, value != 0 ? 1 : 0),
				});
			}
		}
	}

	private int RevisionOf(string key) => WatchKey.Split(key) is (var profileId, null) ? store.Revision(profileId) : 0;

	private Simulation? Read(string key)
	{
		try
		{
			var (profileId, branch) = WatchKey.Split(key);
			if ((branch is null ? store.Read(profileId) : store.ReadBranch(profileId, branch)) is not { } text)
			{
				return null;
			}

			// The routes read the devices as they are in effect, not what the profile has otherwise than the library.
			var profile = LoadedProfile.FromDocument(ProfileJson.Parse(text), store.ReadDeviceFile);
			return new(profile.Document with { DeviceFile = null, Devices = profile.Devices }, IsWatch, SimulatedBuilds.ForDevicesFromEnvironment(SimulatedBuilds.KindsFromEnvironment(), profile.Devices), SimulatedBuilds.NoDataFromEnvironment()) { Connections = SimulatedBuilds.ConnectionsFromEnvironment(), Companions = SimulatedBuilds.FailingFromEnvironment() };
		}
		catch (ProfileException)
		{
			return null;
		}
	}

	/// <summary>
	/// A control whose values are sent. One of the four after the device is set, or <paramref name="Computed"/>,
	/// or <paramref name="Hat"/> with the device. An axis without a device is one of the mouse, with <see cref="InputAbstractions.Axis.Z"/> for the wheel.
	/// </summary>
	private readonly record struct SimulatedControl(string? Device, Axis? Axis = null, int? Button = null, int? MouseButton = null, Key? Key = null,
		string? Computed = null, bool IsButton = false, int? Hat = null);

	/// <summary>In place of the value of a computed input that reads a missing device.</summary>
	private const int Unavailable = int.MinValue;

	// Values are compared as whole numbers, and a computed axis or value has four decimals.
	private const double ComputedSteps = 10_000.0;

	private readonly record struct Sample
	{
		public bool Active { get; init; }
		public bool Available { get; init; }
		public double? Raw { get; init; }
		public double? Normalized { get; init; }
		public double? Scaled { get; init; }
		public double? Modified { get; init; }
		public double? Output { get; init; }
		public double? Blend { get; init; }

		/// <summary><see cref="Blend"/> is the center of a trim.</summary>
		public bool IsTrim { get; init; }

		/// <summary>Where a smoothed output is. Null if it is where the route wants it.</summary>
		public double? Position { get; init; }

		/// <summary>For a macro: what it holds down.</summary>
		public ImmutableArray<ButtonTargetDto>? Held { get; init; }

		/// <summary>The outputs of a route with two, as the real source names them.</summary>
		public Part? First { get; init; }

		/// <inheritdoc cref="First"/>
		public Part? Second { get; init; }

		/// <summary>If its modifier is several ones after the other.</summary>
		public Steps Steps { get; init; }
	}

	/// <param name="Items">Not set if there is only one, or while the route does nothing.</param>
	private readonly record struct Steps(ImmutableArray<StepSample> Items)
	{
		// The array itself only compares as equal if it is the same one.
		public bool Equals(Steps other) => Items.IsDefault || other.Items.IsDefault ? Items.IsDefault == other.Items.IsDefault : Items.AsSpan().SequenceEqual(other.Items.AsSpan());

		public override int GetHashCode() => Items.IsDefaultOrEmpty ? 0 : Items[^1].GetHashCode();
	}

	private readonly record struct Part(string Target, double? Scaled, double? Modified, double? Output);

	private static ImmutableArray<ButtonTargetDto> HeldBy(ImmutableArray<MacroActionDto>? steps)
	{
		var held = new List<ButtonTargetDto>();
		foreach (var step in steps ?? [])
		{
			ButtonTargetDto? pressed = step switch
			{
				PressDto press => new OutputButtonTargetDto { Output = press.Output, Button = press.Button },
				PressHatDto press => new OutputHatTargetDto { Output = press.Output, Hat = press.Hat, Direction = press.Direction },
				PressKeyDto press => new KeyTargetDto { Key = press.Key },
				PressMouseButtonDto press => new MouseButtonTargetDto { Button = press.Button },
				PressCustomDto press => press.Target,
				_ => null,
			};
			ButtonTargetDto? released = step switch
			{
				ReleaseDto release => new OutputButtonTargetDto { Output = release.Output, Button = release.Button },
				ReleaseHatDto release => new OutputHatTargetDto { Output = release.Output, Hat = release.Hat, Direction = release.Direction },
				ReleaseKeyDto release => new KeyTargetDto { Key = release.Key },
				ReleaseMouseButtonDto release => new MouseButtonTargetDto { Button = release.Button },
				ReleaseCustomDto release => release.Target,
				_ => null,
			};
			if (pressed is not null && !held.Contains(pressed))
			{
				held.Add(pressed);
			}
			else if (released is not null)
			{
				held.Remove(released);
			}
		}

		return [..held];
	}

	/// <summary>The profile's routes with the numbers of its file. Good enough to look at, not the runtime.</summary>
	private sealed class Simulation
	{
		private readonly ProfileDocument _Document;
		private readonly ImmutableArray<LayerDto> _Layers;
		private readonly Dictionary<string, RouteDto> _Routes = [];
		private readonly Dictionary<string, HashSet<string>> _Active = [];

		private const int MinButtons = 32;
		private const double SecondsPerControl = 2.0;
		private const int MostNested = 8;

		// Not empty if the controls move one after the other: the control of each step.
		private readonly ImmutableArray<SimulatedControl> _Steps = [];

		// By control, because the text it is worked out from is long and asked for with every message.
		private readonly Dictionary<object, double> _Phases = [];

		/// <summary>
		/// More than the profile knows, as a real device may have: every axis, and one button more. In the order in which
		/// a layout has them, see <see cref="LiveLayout.Entries"/>.
		/// </summary>
		public ImmutableArray<SimulatedControl> Controls { get; }

		private readonly CustomKinds _Kinds;

		/// <param name="number">The number of the question.</param>
		/// <param name="key">Which profile and branch.</param>
		/// <param name="revision">Its state.</param>
		/// <param name="routes">The routes that somebody wants values of.</param>
		/// <param name="controls">Whether somebody wants those of the controls too.</param>
		/// <param name="extensions">Those whose list somebody looks at.</param>
		public LiveLayout Describe(uint number, string key, int revision, ImmutableArray<string> routes, bool controls, ImmutableArray<string> extensions)
		{
			var (profileId, branch) = WatchKey.Split(key);
			var macros = (_Document.Routes ?? []).OfType<MacroRouteDto>();
			ImmutableArray<SimulatedControl> all = controls ? Controls : [];
			return new()
			{
				Number = number,
				Profile = profileId,
				Branch = branch,
				Revision = revision,
				IsWatch = _IsWatch,
				HasProblems = !NoData.IsEmpty || !Connections.IsEmpty || !Companions.IsEmpty,
				Modes = [.._Layers.Select(static layer => layer.Id)],
				Outputs = [..macros.SelectMany(static macro => HeldBy(macro.OnPress)).Select(static target => (target as OutputButtonTargetDto)?.Output ?? (target as OutputHatTargetDto)?.Output).OfType<string>().Distinct()],
				Targets = [..macros.SelectMany(static macro => HeldBy(macro.OnPress)).OfType<CustomButtonTargetDto>().Distinct()],
				Routes = [..routes.Where(HasValues).Select(id => new LiveRoute(id, _Routes[id] is MacroRouteDto, [..PartsOf(_Routes[id]), ..StepsOf(_Routes[id])]))],
				Devices =
				[
					..all.Where(static control => control.Device is not null).GroupBy(static control => control.Device!).Select(static device => new LiveDevice(device.Key,
						[..device.Select(static control => control.Axis).OfType<Axis>()], [..device.Select(static control => control.Button).OfType<int>()],
						[..device.Select(static control => control.Hat).OfType<int>()])),
				],
				MouseAxes = [..all.Where(static control => control.Device is null).Select(static control => control.Axis).OfType<Axis>().Select(static axis => axis switch
				{
					InputAbstractions.Axis.X => MouseAxis.X,
					InputAbstractions.Axis.Y => MouseAxis.Y,
					_ => MouseAxis.Wheel,
				})],
				MouseButtons = [..all.Select(static control => control.MouseButton).OfType<int>()],
				Keys = [..all.Select(static control => control.Key).OfType<Key>()],
				Computed = [..all.Where(static control => control.Computed is not null).Select(control => new LiveComputed(control.Computed!, !control.IsButton && NumberOf(control.Computed!) is null, NumberOf(control.Computed!) is not null))],
				Offers = [..extensions.SelectMany(OfferedBy).Select(static list => new LiveOffers(list.Schema.Type, list.Schema.Package!, list.Entries.Length, list.Device))],
			};
		}

		private IEnumerable<OfferedList> OfferedBy(string package) =>
			_Kinds.Select(static kind => kind.Schema).Where(schema => OfferedEntries.IsOf(schema, package)).SelectMany(schema => OfferedEntries.Lists(schema, _Document.Devices));

		/// <summary>
		/// Each thing goes through its values, numbers go up and down, and the last group has no data. A connection that says something has none at all.
		/// </summary>
		public void WriteOffers(LiveMessageWriter writer, LiveLayout layout, double seconds)
		{
			var said = Connections.Values.FirstOrDefault(static state => state.Text.Length > 0);
			(string, bool)[] texts = [said.Text is { Length: > 0 } ? said : ("Not there at the moment.", false), ("The device doesn’t answer.", false)];
			var silent = layout.Offers.Select(static offers => offers.Device).Distinct().Count() > 2 ? layout.Offers[^1].Device : null;
			writer.BeginOffers(layout);
			foreach (var offers in layout.Offers)
			{
				var schema = _Kinds.Find(offers.Type, offers.Package)!.Schema;
				var entries = OfferedEntries.Of(schema, offers.Device);
				var last = entries[^1].Group;
				var hasGroups = entries.Any(entry => entry.Group != last);
				foreach (var (index, entry) in entries.Index())
				{
					if (offers.Device is { } asked && asked == silent)
					{
						writer.AddOffer(OfferedState.NoData, 0.0, 2);
					}
					else if (texts[0].Item1 == said.Text || hasGroups && entry.Group == last)
					{
						writer.AddOffer(OfferedState.NoData, 0.0, 1);
					}
					else if (schema.Output == CustomOutputs.Value)
					{
						writer.AddOffer(OfferedState.Number, In(entry.Number ?? schema.Number ?? new(), 0.5 + 0.5 * Math.Sin(seconds / 4.0 + index)), 0);
					}
					else if (schema.Output == CustomOutputs.Axis)
					{
						writer.AddOffer(entry.Unit is null ? OfferedState.Share : OfferedState.Number, (0.5 + 0.5 * Math.Sin(seconds / 4.0 + index)) * (entry.Unit is null ? 1.0 : 200.0), 0);
					}
					else
					{
						writer.AddOffer(IsOn(entries, entry, seconds) ? OfferedState.On : OfferedState.Off, 0.0, 0);
					}
				}
			}

			writer.EndOffers(texts);
		}

		/// <summary>A number of a value, from 0 at the low end of what is usual to 1.</summary>
		private static double In(NumberFacts number, double share)
		{
			var (from, to) = number.UsualRange ?? new(0.0, 10.0);
			var at = from + (to - from) * share;
			return number.IsWhole ? Math.Round(at) : at;
		}

		/// <summary>Null for what is no value.</summary>
		private NumberFacts? NumberOf(string computed) =>
			_Document.Computed?.GetValueOrDefault(computed) is { } source && _Kinds.Find(source.Type, source.Package)?.Schema is { Output: CustomOutputs.Value } schema
				? OfferedEntries.NumberOf(schema, source.Settings) ?? new() : null;

		private static bool IsOn(ImmutableArray<CustomEntry> entries, CustomEntry entry, double seconds)
		{
			CustomEntry[] values = [..entries.Where(other => other.Subject == entry.Subject && !other.IsCombination && entry.Subject is not null)];
			var turn = seconds / 3.0 + (entry.Subject ?? entry.Name).Length;
			return values.Length <= 1 ? (int)turn % 2 == 0
				: values[(int)turn % values.Length] is var current && (entry.IsCombination ? entry.ValueName?.Split(" or ").Contains(current.ValueName) == true : ReferenceEquals(current, entry));
		}

		/// <summary>The entry that a state of the profile is, so that it says the same as the list. The device isn't among the values of an entry.</summary>
		private (ImmutableArray<CustomEntry> Entries, CustomEntry Entry)? OfferOf(ComputedSourceDto state)
		{
			if (_Kinds.Find(state.Type, state.Package)?.Schema is not { } schema)
			{
				return null;
			}

			var device = OfferedEntries.DeviceOf(schema)?.Name;
			var entries = OfferedEntries.Of(schema, device is null ? null : state.Settings[device]?.ToString());
			return entries.FirstOrDefault(entry => entry.Values.All(value => value.Key == device || JsonNode.DeepEquals(value.Value, state.Settings[value.Key]))) is { } found ? (entries, found) : null;
		}

		/// <summary>The real source knows nothing of a route without any output.</summary>
		private bool HasValues(string routeId) => _Routes.TryGetValue(routeId, out var route) && route is not (SplitAxisRouteDto { Lower.Target: null, Upper.Target: null } or StepsRouteDto { More: null, Less: null })
			&& !(route is ZonesRouteDto zones && zones.Zones.All(static zone => zone.Target is null));

		/// <summary>The outputs of a route with two, as the real source names them.</summary>
		private static ImmutableArray<string> PartsOf(RouteDto route) => route switch
		{
			MergedAxisRouteDto => ["target"],
			FineAxisRouteDto => ["coarse", "fine"],
			AbsoluteRelativeRouteDto relative => relative.Increase == relative.Decrease ? ["increase"] : ["increase", "decrease"],
			SplitAxisRouteDto split => [..split.Lower.Target is null ? [] : new[] { SplitAxisRouteDto.LowerPath }, ..split.Upper.Target is null ? [] : new[] { SplitAxisRouteDto.UpperPath }],
			_ => [],
		};

		private IEnumerable<string> StepsOf(RouteDto route)
		{
			if (route is MergedAxisRouteDto { Modifier: { } result })
			{
				// The merge itself is the first one.
				var after = ModifierChains.StepsThatRun(_Document, result).Length;
				return Enumerable.Range(0, after > 0 ? after + 1 : 0).Select(LiveSteps.Name);
			}

			var count = ModifierChains.StepsThatRun(_Document, route switch
			{
				AxisRouteDto axis => axis.Modifier,
				AxisToMouseRouteDto mouse => mouse.Modifier,
				AxisToScrollRouteDto scroll => scroll.Modifier,
				FineAxisRouteDto fine => fine.Modifier,
				_ => null,
			}).Length;
			return Enumerable.Range(0, count > 1 ? count : 0).Select(LiveSteps.Name);
		}

		/// <summary>By list, as in a layout.</summary>
		private static int PlaceOf(SimulatedControl control) =>
			control.Device is not null ? control.Axis is not null ? 0 : control.Button is not null ? 1 : 2
			: control.Axis is not null ? 3
			: control.MouseButton is not null ? 4
			: control.Key is not null ? 5
			: 6;

		private readonly bool _IsWatch;

		/// <summary>
		/// The devices that are pulled out right now. As in a real profile, such a device counts as let go: its buttons
		/// are released and its axes are in neutral. Nothing is read from it, so its routes have no raw value.
		/// </summary>
		private ImmutableHashSet<string> _Lost = [];

		// Since when. A toggle stays as it was then.
		private readonly Dictionary<string, double> _LostAt = new(StringComparer.OrdinalIgnoreCase);

		/// <param name="devices">Those that are pulled out now.</param>
		/// <param name="seconds">The time of this look.</param>
		public void Lose(ImmutableHashSet<string> devices, double seconds)
		{
			if (ReferenceEquals(devices, _Lost))
			{
				return;
			}

			_Lost = devices;
			foreach (var back in _LostAt.Keys.Where(device => !devices.Contains(device)).ToArray())
			{
				_LostAt.Remove(back);
			}

			foreach (var device in devices)
			{
				_LostAt.TryAdd(device, seconds);
			}
		}

		private bool IsLost(string? device) => device is not null && _LostAt.ContainsKey(device);

		/// <summary>
		/// What the profile reads and the device is known not to have. It counts as let go, as on a lost device. Whatever
		/// else the device isn't known to have moves all the same, see <see cref="Controls"/>.
		/// </summary>
		private readonly HashSet<SimulatedControl> _Lacking = [];

		private bool IsLacking(SimulatedControl control) =>
			_Lacking.Count > 0 && control.Device is { } device && _Lacking.Contains(control with { Device = device.ToLowerInvariant() });

		private void FindLacking(JsonNode? node)
		{
			if (node is JsonArray array)
			{
				foreach (var item in array)
				{
					FindLacking(item);
				}
			}

			if (node is not JsonObject found)
			{
				return;
			}

			if (found["device"] is JsonValue name && name.TryGetValue(out string? alias) && _Document.Devices?.GetValueOrDefault(alias)?.Identities?.Values.FirstOrDefault() is { } identity)
			{
				var key = alias.ToLowerInvariant();
				if (found["axis"] is JsonValue axisName && axisName.TryGetValue(out string? text) && Enum.TryParse<Axis>(text, ignoreCase: true, out var axis)
				    && identity.Axes is { IsDefaultOrEmpty: false } axes && !axes.Contains(axis))
				{
					_Lacking.Add(new(key, Axis: axis));
				}

				if (found["button"] is JsonValue buttonNumber && buttonNumber.TryGetValue(out int button) && button > identity.ButtonCount)
				{
					_Lacking.Add(new(key, Button: button));
				}

				if (found["hat"] is JsonValue hatNumber && hatNumber.TryGetValue(out int hat) && hat > identity.HatCount)
				{
					_Lacking.Add(new(key, Hat: hat));
				}
			}

			foreach (var (_, value) in found)
			{
				FindLacking(value);
			}
		}

		/// <summary>The lost device that something reads, also through states. Not through a toggle, which keeps its value.</summary>
		private string? LostDeviceOf(object? source, int depth = 0)
		{
			if (_LostAt.Count == 0 && _Lacking.Count == 0 || depth >= MostNested)
			{
				return null;
			}

			SimulatedControl? control = source switch
			{
				DeviceAxisSourceDto axis => new(axis.Device, Axis: axis.Axis),
				DeviceButtonSourceDto button => new(button.Device, Button: button.Button),
				HatSourceDto hat => new(hat.Device, Hat: hat.Hat),
				_ => null,
			};
			return control is { Device: { } device } read ? IsLost(device) || IsLacking(read) ? device : null
				: source is ComputedButtonSourceDto { Source: var id } ? LostDeviceOf(id, depth + 1)
				: source is PressSourceDto { How: not (PressHow.Toggled or PressHow.ToggledOrHeld) } press ? LostDeviceOf(press.Source, depth + 1)
				: null;
		}

		private string? LostDeviceOf(string state, int depth) => _LostAt.Count == 0 && _Lacking.Count == 0 || _Document.Computed?.GetValueOrDefault(state) is not { Package: null } found ? null
			: BuiltInSources.IsZone(found) ? LostDeviceOf(BuiltInSources.AxisIn(found), depth)
			: found.Type == BuiltInSources.ButtonState && !IsToggle(found) ? LostDeviceOf(BuiltInSources.ButtonIn(found), depth)
			: null;

		private static bool IsToggle(ComputedSourceDto state) => BuiltInSources.TextIn(state, BuiltInSources.Settings.How) == BuiltInSources.Settings.Toggle;

		/// <summary>Where the profile says that the axis rests, -1 to 1. If it doesn't say, as <see cref="AxisBinding.Neutral"/>.</summary>
		private double Rest(string device, Axis axis)
		{
			var neutral = _Document.Devices?.GetValueOrDefault(device)?.Axes?
				.FirstOrDefault(entry => Enum.TryParse<Axis>(entry.Key, ignoreCase: true, out var known) && known == axis).Value?.Neutral;
			return neutral switch
			{
				{ Kind: NeutralKind.Min } => -1.0,
				{ Kind: NeutralKind.Max } => 1.0,
				{ Kind: NeutralKind.Value, Value: { } value } => Math.Clamp(value, -1.0, 1.0),
				null when axis is Axis.Slider1 or Axis.Slider2 => -1.0,
				_ => 0.0,
			};
		}

		/// <summary>See <see cref="SimulatedBuilds.NoDataFromEnvironment"/>.</summary>
		public ImmutableDictionary<string, string> NoData { get; }

		/// <summary>See <see cref="SimulatedBuilds.CompanionsFromEnvironment"/>.</summary>
		public ImmutableDictionary<string, string> Companions { get; init; } = [];

		/// <summary>See <see cref="SimulatedBuilds.ConnectionsFromEnvironment"/>.</summary>
		public ImmutableDictionary<string, (string Text, bool IsFault)> Connections { get; init; } = [];

		public Simulation(ProfileDocument document, bool isOneByOne, CustomKinds kinds, ImmutableDictionary<string, string> noData)
		{
			_Document = document;
			_Kinds = kinds;
			NoData = noData;
			_IsWatch = isOneByOne;
			var controls = new List<SimulatedControl>();
			var steps = new List<SimulatedControl>();
			foreach (var (alias, device) in document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
			{
				var identity = device.Identities?.Values.FirstOrDefault();
				var last = Math.Max(MinButtons, identity?.ButtonCount ?? 0) + 1;
				controls.AddRange(Enum.GetValues<Axis>().Select(axis => new SimulatedControl(alias, Axis: axis)));
				controls.AddRange(Enumerable.Range(1, last).Select(button => new SimulatedControl(alias, Button: button)));
				// Only the hats that the device is known to have: a device without one must look as it always did.
				var hats = Math.Min(identity?.HatCount ?? 0, HatStates.MaxHats);
				controls.AddRange(Enumerable.Range(1, hats).Select(hat => new SimulatedControl(alias, Hat: hat)));
				steps.AddRange(
				[
					new(alias, Axis: identity?.Axes is { IsDefaultOrEmpty: false } axes ? axes[0] : Axis.X),
					new(alias, Button: 1),
					new(alias, Axis: Axis.Rz),
					new(alias, Button: last),
				]);
				if (hats > 0)
				{
					steps.Add(new(alias, Hat: 1));
				}
			}

			foreach (var route in document.Routes ?? [])
			{
				// A way to press a button shows the button.
				switch (Unpressed((route as ButtonRouteDto)?.Source ?? (route as MacroRouteDto)?.Source))
				{
					case MouseButtonSourceDto mouse when (NamedMouseButton)mouse.Button.Index is var named && Enum.IsDefined(named):
						controls.Add(new(null, MouseButton: mouse.Button.Index));
						break;
					case KeySourceDto key:
						controls.Add(new(null, Key: key.Key));
						break;
					case ComputedButtonSourceDto button:
						controls.Add(ControlOf(button));
						break;
				}

				// Those that only a modifier or a mode uses are left out.
				if (AxisOf(route) is ComputedAxisSourceDto axis)
				{
					controls.Add(new(null, Computed: axis.Source));
				}
				else if (AxisOf(route) is MouseAxisSourceDto { Axis: var moves })
				{
					controls.Add(new(null, Axis: moves switch { MouseAxis.X => Axis.X, MouseAxis.Y => Axis.Y, _ => Axis.Z }));
				}
			}

			// The states all have a value, used or not, also those of extensions. So have numbers, which the real one reads too while it only watches.
			controls.AddRange((document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty)
				.Select(source => (source.Key, IsState: BuiltInSources.IsState(source.Value), IsAxis: BuiltInSources.IsAxis(source.Value) || BuiltInSources.IsMoved(source.Value), kinds.Find(source.Value.Type, source.Value.Package)?.Schema.Output))
				.Where(static source => source.IsState || source.IsAxis || source.Output is CustomOutputs.Button or CustomOutputs.Value)
				.Select(static source => new SimulatedControl(null, Computed: source.Key, IsButton: source.IsState || source.Output == CustomOutputs.Button)));
			FindLacking(JsonNode.Parse(ProfileJson.Write(document)));
			var devices = controls.Select(static control => control.Device).OfType<string>().Distinct().ToList();
			Controls =
			[
				..controls.Distinct().Where(control => !IsLacking(control))
					.OrderBy(control => control.Device is { } device ? devices.IndexOf(device) : devices.Count).ThenBy(PlaceOf),
			];
			_Steps = isOneByOne ? [..steps] : [];
			_Layers = document.Layers is { IsDefaultOrEmpty: false } layers ? layers : [new() { Id = LayerDto.MainId }];
			foreach (var route in document.Routes ?? [])
			{
				_Routes[route.Id] = route;
			}

			foreach (var layer in _Layers)
			{
				_Active[layer.Id] = ActiveIn(layer);
			}
		}

		/// <returns>The place of the mode in the layout, and how it was switched on.</returns>
		public (int Layer, LayerChangeCause Cause) LayerAt(double seconds)
		{
			var layer = (int)(seconds / SecondsPerMode) % _Layers.Length;
			var isCycle = (_Document.LayerControls ?? []).Any(control => control is CycleLayersDto cycle && cycle.Layers.Any(id => Same(id, _Layers[layer].Id)));
			return (layer, isCycle ? LayerChangeCause.Cycle : LayerChangeCause.Hold);
		}

		// Only for the library's usual values.
		private static readonly FineAxisOptions _FineAxis = new() { CoarseAxis = default!, FineAxis = default!, FineAxisScale = 1.0 };

		/// <summary>Where a smoothed output is, from where it should have been during the last second and a half.</summary>
		private static double Smoothed(SmoothingDto smoothing, Func<double, double> wanted)
		{
			const int Count = 76;
			const double Step = 0.02;
			Span<double> comes = stackalloc double[Count];
			Span<double> goes = stackalloc double[Count];
			for (var index = 0; index < Count; index++)
			{
				comes[index] = (wanted((Count - 1 - index) * Step) + 1.0) / 2.0;
			}

			SmoothingPreview.Run(smoothing, comes, Step * 1000.0, goes);
			return goes[^1] * 2.0 - 1.0;
		}

		/// <param name="isWantedOnly">Without where a smoothed output is.</param>
		public Sample? At(string routeId, int layer, double seconds, bool isWantedOnly = false)
		{
			if (!_Routes.TryGetValue(routeId, out var route))
			{
				return null;
			}

			var isActive = _Active[_Layers[layer].Id].Contains(routeId);
			if (Unpressed((route as ButtonRouteDto)?.Source ?? (route as MacroRouteDto)?.Source) is ComputedButtonSourceDto { Source: var pressed } && IsMissing(pressed)
			    || AxisOf(route) is ComputedAxisSourceDto { Source: var computed } && IsMissing(computed))
			{
				return new() { Active = isActive };
			}

			switch (route)
			{
				case ButtonRouteDto button:
					return Button(button.Source);
				case MacroRouteDto macro:
					// While its input is held, it holds what its steps press and don't let go again. Good enough to look at.
					var input = Button(macro.Source);
					ImmutableArray<ButtonTargetDto> held = input.Normalized is > 0 ? HeldBy(macro.OnPress) : [];
					return input with { Output = null, Held = held };
				case AxisRouteDto axis:
					var wanted = Axis(axis.Source, axis.Scale ?? 1.0, axis.Offset ?? 0.0, axis.Modifier);
					return isActive && !isWantedOnly && Smoothings.Of(_Document, axis.Target) is { } smoothing && wanted.Output is not null
						? wanted with { Position = Smoothed(smoothing, before => At(routeId, layer, seconds - before, isWantedOnly: true)?.Output ?? 0.0) }
						: wanted;
				case AxisToMouseRouteDto mouse:
					return Axis(mouse.Source, 1.0, 0.0, mouse.Modifier);
				case AxisToScrollRouteDto scroll:
					return Axis(scroll.Source, 1.0, 0.0, scroll.Modifier);
				case ZonesRouteDto zones:
					var value = Normalized(Read(zones.Source), seconds);
					return new()
					{
						Active = isActive,
						Available = true,
						Raw = Raw(zones.Source, seconds),
						Normalized = value,
						Output = isActive ? zones.Zones.Any(zone => zone.Target is not null && IsIn(zone.Min, zone.Max, zone.From, at => Normalized(Read(zones.Source), at), seconds) != (zone.Inverted ?? false)) ? 1.0 : 0.0 : null,
					};
				case StepsRouteDto steps:
				{
					// The real one only says that it presses, and not where the axis is.
					const double Pulse = 0.1;
					var (now, then) = (StepAt(seconds), StepAt(seconds - Pulse));
					var isPressed = now > then && steps.More is not null || now < then && steps.Less is not null ? 1.0 : 0.0;
					return new() { Active = isActive, Available = true, Normalized = isPressed, Output = isActive ? isPressed : null };

					double StepAt(double at)
					{
						var lowest = IsFromZero(steps.Source) ? 0.0 : -1.0;
						return Math.Round((Normalized(Read(steps.Source), at) - lowest) / (1.0 - lowest) / Math.Max(steps.Every ?? new AxisStepsOptions().Every, 0.001));
					}
				}
				case MergedAxisRouteDto merged:
				{
					// The message has the way of the first input. The second one only shows in the output.
					var first = Axis(merged.First.Source, merged.First.Scale ?? 1.0, merged.First.Offset ?? 0.0, merged.First.Modifier);
					if (!isActive)
					{
						return first with { First = new("target", null, null, null) };
					}

					var after = ModifierChains.StepsThatRun(_Document, merged.Modifier);
					var together = Together(seconds);
					var sent = Through(after, after.Length, Together, seconds, isExact: !isWantedOnly);
					var output = Math.Clamp(sent, -1.0, 1.0);
					return first with
					{
						Modified = sent, Output = output, First = new("target", first.Scaled, sent, output),
						Steps = after.IsEmpty ? default : new([new(first.Scaled ?? 0.0, together, null), ..Samples(after, Together)]),
					};

					double Together(double at) => MergeMath.Combine(merged.Mode ?? MergeMode.Sum, Given(merged.First, at), Given(merged.Second, at));

					double Given(MergedInputDto input, double at)
					{
						double? none = null;
						return Apply(input.Modifier, Normalized(input.Source, at) * (input.Scale ?? 1.0) + (input.Offset ?? 0.0), at, ref none, 0);
					}
				}
				case FineAxisRouteDto fine:
				{
					// Without the hysteresis of the real one.
					var both = Axis(fine.Source, fine.Scale ?? 1.0, fine.Offset ?? 0.0, fine.Modifier);
					if (both.Modified is not { } moved)
					{
						return both;
					}

					var levers = fine.SwitchAxes.OrEmpty();
					var isPulled = levers.IsEmpty || levers.Any(lever =>
					{
						double? unused = null;
						return Apply(lever, 0.0, seconds, ref unused, 0) >= (fine.SwitchThreshold ?? _FineAxis.SwitchThreshold);
					});
					var stopsAtEnd = (fine.Overflow ?? _FineAxis.Overflow) == FineAxisOverflow.StopAtEnd && !levers.IsEmpty;
					var isFine = fine.FineScale > 0.0 && isPulled && (stopsAtEnd || Math.Abs(moved) <= fine.FineScale);
					var coarse = isFine ? 0.0 : Math.Clamp(moved, -1.0, 1.0);
					return both with
					{
						Output = coarse,
						First = new("coarse", both.Scaled, moved, coarse),
						Second = new("fine", both.Scaled, moved, isFine ? Math.Clamp(moved / fine.FineScale, -1.0, 1.0) : 0.0),
					};
				}
				case AbsoluteRelativeRouteDto relative:
				{
					// The real one pushes until the game's value is where the input says. This pushes while the input moves.
					var target = Axis(relative.Source, 1.0, 0.0, null);
					if (target.Normalized is not { } now || !isActive)
					{
						return target with { Scaled = null, Modified = null, Output = null };
					}

					const double Step = 0.05;
					var push = Math.Clamp((now - Normalized(Read(relative.Source), seconds - Step)) / Step, -1.0, 1.0);
					return relative.Increase == relative.Decrease
						? target with { Scaled = now, Modified = now, Output = push, First = new("increase", now, now, push) }
						: target with
						{
							Scaled = now, Modified = now, Output = Math.Max(push, 0.0),
							First = new("increase", now, now, Math.Max(push, 0.0)),
							Second = new("decrease", now, now, Math.Max(-push, 0.0)),
						};
				}
				case SplitAxisRouteDto split:
				{
					var whole = Axis(split.Source, 1.0, 0.0, null);
					if (whole.Normalized is not { } at || !isActive)
					{
						return whole;
					}

					var lowest = IsFromZero(split.Source) ? 0.0 : -1.0;
					var halves = ImmutableArray.CreateBuilder<Part>(2);
					foreach (var (half, isUpper) in new[] { (split.Lower, false), (split.Upper, true) })
					{
						if (half.Target is null)
						{
							continue;
						}

						var pushed = SplitMath.LineOf(isUpper, lowest, split.SplitAt, split.Gap ?? 0.0) is var (scale, offset) ? Math.Clamp(at * scale + offset, 0.0, 1.0) : 0.0;
						double? unused = null;
						var (size, rest) = SplitMath.OutputOf(split.Travel ?? SplitTravel.Whole, half.Invert ?? false);
						var sent = Apply(half.Modifier, pushed, seconds, ref unused, 0) * size + rest;
						halves.Add(new(isUpper ? SplitAxisRouteDto.UpperPath : SplitAxisRouteDto.LowerPath, at, sent, Math.Clamp(sent, -1.0, 1.0)));
					}

					return halves.Count == 0 ? whole : whole with { Modified = halves[0].Modified, Output = halves[0].Output, First = halves[0], Second = halves.Count > 1 ? halves[1] : null };
				}
				default:
					return new() { Active = isActive };
			}

			bool IsFromZero(AxisSourceDto source) => Read(source) is DeviceAxisSourceDto { Mode: AxisMode.Unsigned } || source is ComputedAxisSourceDto { Source: var id } && IsUncentered(id);

			Sample Button(ButtonSourceDto source)
			{
				var pressed = IsPressed(source, seconds) ? 1.0 : 0.0;
				return new() { Active = isActive, Available = true, Normalized = pressed, Output = isActive ? pressed : null };
			}

			// With the range and direction that the compiler gives it.
			AxisSourceDto Read(AxisSourceDto source) => AxisReading.SourcesOf(route) is [var input]
				? As(input.Source, AxisReading.Of(_Document.Devices, input.Source, input.HasRouteSettings))
				: source;

			Sample Axis(AxisSourceDto source, double scale, double offset, ModifierDto? modifier)
			{
				var normalized = Normalized(Read(source), seconds);
				var scaled = normalized * scale + offset;
				double? blend = null;
				var modified = Apply(modifier, scaled, seconds, ref blend, 0);
				var all = ModifierChains.StepsThatRun(_Document, modifier);
				if (isActive && !isWantedOnly && all.Any(static step => step is SmoothingDto))
				{
					modified = Through(all, all.Length, ScaledAt, seconds, isExact: true);
				}

				double ScaledAt(double at) => Normalized(Read(source), at) * scale + offset;
				return new()
				{
					Active = isActive,
					Available = true,
					Raw = Raw(source, seconds),
					Normalized = normalized,
					Scaled = isActive ? scaled : null,
					Modified = isActive ? modified : null,
					Output = isActive ? Math.Clamp(modified, -1.0, 1.0) : null,
					Blend = isActive ? blend : null,
					IsTrim = all is [TrimDto],
					Steps = isActive ? Steps(all, ScaledAt) : default,
				};
			}

			Steps Steps(ImmutableArray<ModifierDto> steps, Func<double, double> input) => steps.Length < 2 ? default : new(Samples(steps, input));

			ImmutableArray<StepSample> Samples(ImmutableArray<ModifierDto> steps, Func<double, double> input)
			{
				var value = input(seconds);
				var samples = ImmutableArray.CreateBuilder<StepSample>(steps.Length);
				foreach (var (index, step) in steps.Index())
				{
					double? blend = null;
					var result = Apply(step, value, seconds, ref blend, 0);
					if (step is SmoothingDto)
					{
						result = Through(steps, index + 1, input, seconds, isExact: !isWantedOnly);
					}

					samples.Add(new(value, result, blend));
					value = result;
				}

				return samples.MoveToImmutable();
			}
		}

		/// <summary>What comes out of the first steps of a list.</summary>
		/// <param name="input">What goes in at a time.</param>
		/// <param name="isExact">Otherwise a smoothing lets the value through: what came before it only has to be about right.</param>
		private double Through(ImmutableArray<ModifierDto> steps, int count, Func<double, double> input, double seconds, bool isExact)
		{
			var value = input(seconds);
			for (var index = 0; index < count; index++)
			{
				double? blend = null;
				var before = index;
				value = isExact && steps[index] is SmoothingDto smoothing ? Smoothed(smoothing, ago => Through(steps, before, input, seconds - ago, isExact: false))
					: Apply(steps[index], value, seconds, ref blend, 0);
			}

			return value;
		}

		/// <summary>Whether an axis is in a zone, and came in from the right side.</summary>
		/// <param name="at">Where it is at a time.</param>
		private static bool IsIn(double min, double max, ComesFrom? from, Func<double, double> at, double seconds)
		{
			var value = at(seconds);
			if (value < min || value > max || from is null)
			{
				return value >= min && value <= max;
			}

			for (var ago = 0.05; ago < 12.0; ago += 0.05)
			{
				var before = at(seconds - ago);
				if (before < min || before > max)
				{
					return before < min == (from == ComesFrom.Below);
				}
			}

			return false;
		}

		// Each kind of modifier the page can draw. The others let the value through.
		private double Apply(ModifierDto? modifier, double value, double seconds, ref double? blend, int depth)
		{
			if (depth > 8)
			{
				return value;
			}

			switch (modifier)
			{
				case CurveReferenceDto reference:
					return Apply(_Document.Curves?.GetValueOrDefault(reference.Curve), value, seconds, ref blend, depth + 1);
				case CurveDto curve:
					return Curve(curve, value);
				case PointCurveDto { Points.Length: > 1 } points when points.ToCurve() is var curve && curve.FindFault() is null:
					return curve.CreateModifierRuntimeContext<JoystickDevice>(null!).Apply(value, null!, ApplyMode.Peek);
				case RoundDeadzoneDto deadzone:
					var across = Normalized(deadzone.Other is DeviceAxisSourceDto beside ? As(beside, AxisReading.InModifier(_Document.Devices, beside)) : deadzone.Other, seconds);
					var radius = Math.Sqrt(value * value + across * across);
					var (inside, outside) = (deadzone.Inner ?? RoundDeadzoneDto.UsualInner, deadzone.Outer ?? 1.0);
					return radius <= inside ? 0.0 : Math.Clamp(value * ((radius - inside) / (outside - inside) / radius), -1.0, 1.0);
				case TrimDto trim:
					// As if somebody pressed its buttons now and then.
					var center = trim is { Hold: null, More: null, Less: null } ? 0.0 : Math.Round(0.24 * Math.Sin(seconds / 3.0), 2);
					blend = center;
					return value + center;
				case AxisValueDto axis:
					var lever = axis.Source is DeviceAxisSourceDto known ? As(known, AxisReading.InModifier(_Document.Devices, known)) : axis.Source;
					return Apply(axis.Modifier, Normalized(lever, seconds), seconds, ref blend, depth + 1);
				case ModifierChainDto chain:
					var blends = 0;
					double? only = null;
					foreach (var step in chain.Steps)
					{
						double? own = null;
						value = Apply(step, value, seconds, ref own, depth + 1);
						if (own is not null && step is not TrimDto)
						{
							blends++;
							only = own;
						}
					}

					// As in the library: with several blends nobody could tell whose share it is.
					blend = blends == 1 ? only : null;
					return value;
				case BlendedCurveDto blended:
					double? inner = null;
					var factor = 0.0;
					foreach (var source in blended.Factors)
					{
						factor = Math.Max(factor, Math.Clamp(Apply(source, 0.0, seconds, ref inner, depth + 1), 0.0, 1.0));
					}

					factor = Math.Clamp(Apply(blended.FactorCurve, factor, seconds, ref inner, depth + 1), 0.0, 1.0);
					var low = blended.FactorLow ?? 0.0;
					var share = low + ((blended.FactorHigh ?? 1.0) - low) * factor;
					blend = share;
					return Apply(blended.Normal, value, seconds, ref inner, depth + 1) * (1.0 - share)
					       + Apply(blended.Precision, value, seconds, ref inner, depth + 1) * share;
				default:
					return value;
			}
		}

		private static double Curve(CurveDto dto, double value) => new AxisCurve
		{
			Max = dto.Max ?? 1.0,
			Exponent = dto.Exponent ?? 1.0,
			LinearShare = dto.LinearShare ?? 0.0,
			Saturation = dto.Saturation ?? 1.0,
		}.CreateModifierRuntimeContext<JoystickDevice>(null!).Apply(value, null!, ApplyMode.Peek);

		// -1 to 1. Routes of the same input get the same position.
		private double Position(AxisSourceDto source, double seconds)
		{
			if (source is DeviceAxisSourceDto { Device: var alias, Axis: var held } && (IsLost(alias) || IsLacking(new(alias, Axis: held))))
			{
				return Rest(alias, held);
			}

			if (!_Steps.IsEmpty && source is DeviceAxisSourceDto { Axis: var axis } device)
			{
				var (step, progress) = StepAt(seconds);
				var turn = step.Axis == axis && Same(step.Device!, device.Device) ? progress * 2.0 * Math.PI : 0.0;
				return axis is Axis.Slider1 or Axis.Slider2 ? -Math.Cos(turn) : Math.Sin(turn);
			}

			var phase = Phase(source, source, InputKey);
			return Math.Sin(seconds * (0.6 + phase * 0.1) + phase);
		}

		/// <summary>What a <c>controls</c> message says: the raw position, or 1 and 0.</summary>
		public int At(SimulatedControl control, double seconds) => control.Computed is { } computed && IsMissing(computed) ? Unavailable
			: control is { Computed: { } id, IsButton: false } ? (int)Math.Clamp(Math.Round(Normalized(new ComputedAxisSourceDto { Source = id }, seconds) * ComputedSteps), -int.MaxValue, int.MaxValue)
			: control is { Device: { } device, Axis: { } axis }
			? Raw(new DeviceAxisSourceDto { Device = device, Axis = axis }, seconds) is { } raw ? (int)raw : Unavailable
			: control is { Device: null, Axis: { } mouse } ? MouseCounts(mouse, seconds)
			: control.Hat is not null ? (int)JoystickControls.HatValue(HatAt(control, seconds))
			: IsPressed(control, seconds) ? 1 : 0;

		// The mouse goes there and back in two seconds and then rests for two. The wheel turns by a notch each second.
		private static int MouseCounts(Axis axis, double seconds) =>
			axis == Axis.Z ? (int)seconds * 120
			: seconds % 4.0 is var at && at < 2.0 ? (int)(600.0 * Math.Sin(at * Math.PI))
			: 0;

		private static AxisSourceDto? AxisOf(RouteDto route) => route switch
		{
			AxisRouteDto axis => axis.Source,
			ZonesRouteDto zones => zones.Source,
			AxisToMouseRouteDto mouse => mouse.Source,
			AxisToScrollRouteDto scroll => scroll.Source,
			MergedAxisRouteDto merged => merged.First.Source,
			FineAxisRouteDto fine => fine.Source,
			AbsoluteRelativeRouteDto relative => relative.Source,
			SplitAxisRouteDto split => split.Source,
			StepsRouteDto steps => steps.Source,
			_ => null,
		};

		// A device without anything to recognize it by stands for one that isn't connected. A state that reads a lost one is off and has no value.
		private bool IsMissing(string computed) => NoData.ContainsKey(computed) || LostDeviceOf(computed, 0) is not null || ValueBehind(computed) is { } value && IsMissing(value.Source)
			|| _Document.Computed?.GetValueOrDefault(computed) is { } source && source.Settings.ToJsonString() is var text
			&& (_Document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
			.Any(device => device.Value.Identities is null or { IsEmpty: true } && text.Contains($"\"{device.Key}\"", StringComparison.OrdinalIgnoreCase));

		/// <summary>The value that an axis is made from. Null for anything else.</summary>
		private ComputedAxisSourceDto? ValueBehind(string computed) => _Document.Computed?.GetValueOrDefault(computed) is { } axis && BuiltInSources.IsAxis(axis)
			&& BuiltInSources.AxisIn(axis) is ComputedAxisSourceDto value && NumberOf(value.Source) is not null ? value : null;

		private bool IsUncentered(string computed) =>
			_Document.Computed?.GetValueOrDefault(computed) is { } source && _Kinds.Find(source.Type, source.Package)?.Schema.Centered == false;

		private bool IsPressed(ButtonSourceDto source, double seconds, int depth = 0) => source switch
		{
			HatSourceDto hat => IsPressed(hat, seconds),
			ProcessSourceDto program when _Steps.IsEmpty => IsProgram(program.Program, program.Condition == ProcessConditionKind.Running, seconds),
			ExpressionSourceDto => Find(source, seconds, depth) == true,
			PressSourceDto { How: PressHow.Toggled or PressHow.ToggledOrHeld } press => IsSwitchedOn(press.Source, seconds, depth),
			PressSourceDto { How: PressHow.PressedWhile, While: { } condition } press => IsPressed(press.Source, seconds, depth) && IsPressed(condition, seconds, depth),
			// Without the times: what comes of a press is seen together with it.
			PressSourceDto press => IsPressed(press.Source, seconds, depth),
			_ => IsPressed(ControlOf(source), seconds, depth),
		};

		/// <summary>Every second press of a toggle switches it off. Presses come every four seconds, as long as there is a button.</summary>
		private bool IsSwitchedOn(ButtonSourceDto button, double seconds, int depth) => (LostDeviceOf(button, depth) is { } lost ? _LostAt.GetValueOrDefault(lost) : seconds) % 8.0 < 4.0;

		private static ButtonSourceDto? Unpressed(ButtonSourceDto? source)
		{
			while (source is PressSourceDto press)
			{
				source = press.Source;
			}

			return source;
		}

		/// <summary>A program runs for four of six seconds, and in the middle of that it is in front for two. So one in front always runs.</summary>
		private bool IsProgram(string name, bool isRunning, double seconds)
		{
			var program = ProgramNames.Key(name).ToLowerInvariant();
			var time = (seconds + Phase(program, program, static program => program)) % 6.0;
			return isRunning ? time < 4.0 : time is >= 1.0 and < 3.0;
		}

		private bool IsPressed(SimulatedControl control, double seconds, int depth = 0)
		{
			if (IsLost(control.Device) || IsLacking(control) || control.Computed is { } silent && NoData.ContainsKey(silent))
			{
				return false;
			}

			if (control.Computed is { } id && depth < MostNested && _Document.Computed?.GetValueOrDefault(id) is { } state
			    && BuiltInSources.IsState(state))
			{
				// As in a real profile: pulling a cable presses nothing, so what reads a lost device is off, inverted or not.
				return LostDeviceOf(id, depth) is null && IsOn(state, control, seconds, depth) != (state.Inverted ?? false);
			}

			if (control.Computed is { } offered && _Document.Computed?.GetValueOrDefault(offered) is { } reported && OfferOf(reported) is var (entries, entry))
			{
				return IsOn(entries, entry, seconds) != (reported.Inverted ?? false);
			}

			if (_Steps.IsEmpty)
			{
				return (seconds + Phase(control, control, static control => control.ToString())) % 4.0 < 1.0;
			}

			var (step, progress) = StepAt(seconds);
			return step.Button is { } button && button == control.Button && Same(step.Device!, control.Device ?? string.Empty) && progress is > 0.2 and < 0.7;
		}

		/// <returns>Null without data, as in a real profile: then it counts neither as true nor as false.</returns>
		private bool? Find(ButtonSourceDto part, double seconds, int depth)
		{
			switch (part)
			{
				case GroupSourceDto group:
					var (decides, isTurned) = (group.Of is CombinationKind.Any or CombinationKind.None, group.Of is CombinationKind.None or CombinationKind.NotAll);
					var parts = group.Parts.IsDefaultOrEmpty ? [null] : group.Parts.Select(inner => Find(inner, seconds, depth)).ToArray();
					bool? all = parts.Contains(decides) ? decides : parts.Contains(null) ? null : !decides;
					return isTurned ? !all : all;
				case NotSourceDto not:
					return !Find(not.Source, seconds, depth);
				case LayerSourceDto mode:
					for (var layer = _Layers[LayerAt(seconds).Layer]; layer is not null; layer = layer.Base is { } parent ? _Layers.FirstOrDefault(known => Same(known.Id, parent)) : null)
					{
						if (Same(layer.Id, mode.Layer))
						{
							return true;
						}
					}

					return _Layers.Any(known => Same(known.Id, mode.Layer)) ? false : null;
				case RangeSourceDto range:
					return At(range.Value) is not { } place || End(range.Lower) is not { } lower || End(range.Upper) is not { } upper ? null
						: (range.Lower.IsIncluded ? place >= lower : place > lower) && (range.Upper.IsIncluded ? place <= upper : place < upper);
				case CompareSourceDto compare:
					return At(compare.Value) is not { } value || (compare.Other is { } other ? At(other) : compare.Number) is not { } with ? null : compare.Sign switch
					{
						CompareSign.Less => value < with, CompareSign.LessOrEqual => value <= with, CompareSign.Greater => value > with, CompareSign.GreaterOrEqual => value >= with,
						CompareSign.Equal => value == with, _ => value != with,
					};
				default:
					return LostDeviceOf(part, depth) is not null || part is ComputedButtonSourceDto { Source: var computed } && IsMissing(computed) ? null : IsPressed(part, seconds, depth);
			}

			double? End(RangeLimitDto limit) => limit.Other is { } other ? At(other) : limit.Number;

			double? At(AxisSourceDto axis) => LostDeviceOf(axis, depth) is not null || axis is ComputedAxisSourceDto { Source: var source } && IsMissing(source) ? null
				: Normalized(axis is DeviceAxisSourceDto known ? As(known, AxisReading.InModifier(_Document.Devices, known)) : axis, seconds);
		}

		/// <summary>From the same simulated inputs as everything else, so that a zone is on while its axis is seen in it.</summary>
		private bool IsOn(ComputedSourceDto state, SimulatedControl control, double seconds, int depth)
		{
			switch (state.Type)
			{
				case BuiltInSources.AxisZone or BuiltInSources.ValueZone when BuiltInSources.AxisIn(state) is { } axis:
					if (axis is ComputedAxisSourceDto { Source: var read } && IsMissing(read))
					{
						return state.Inverted ?? false;
					}

					var inRange = axis is DeviceAxisSourceDto known ? As(known, AxisReading.InModifier(_Document.Devices, known)) : axis;
					return IsIn(Number(BuiltInSources.Settings.Min), Number(BuiltInSources.Settings.Max), BuiltInSources.EntryOf(state), at => Normalized(inRange, at), seconds);
				case BuiltInSources.ButtonState when BuiltInSources.ButtonIn(state) is { } button:
					return IsToggle(state)
						? IsSwitchedOn(button, seconds, depth)
						: IsPressed(button, seconds, depth + 1);
				case BuiltInSources.Program when BuiltInSources.TextIn(state, BuiltInSources.Settings.Program) is { } program:
					return IsProgram(program, BuiltInSources.TextIn(state, BuiltInSources.Settings.When) == BuiltInSources.Settings.Running, seconds);
				case BuiltInSources.Expression when BuiltInSources.ConditionIn(state) is { } tree:
					return Find(tree, seconds, depth + 1) == true;
				default:
					return (seconds + Phase(control, control, static program => program.ToString())) % 6.0 < 3.0;
			}

			double Number(string setting) => state.Settings[setting] is { } number && double.TryParse(number.ToJsonString(), CultureInfo.InvariantCulture, out var parsed) ? parsed : 0.0;
		}

		/// <summary>
		/// Where a hat is pushed. By itself it goes once around with a rest after every direction. One after the other, it is
		/// pushed up and then up and to the right, so that a look shows that "up" stays pressed on the diagonal.
		/// </summary>
		private HatDirection? HatAt(SimulatedControl hat, double seconds)
		{
			if (IsLost(hat.Device) || IsLacking(hat))
			{
				return null;
			}

			if (_Steps.IsEmpty)
			{
				var turn = (seconds + Phase(hat, hat, static control => control.ToString())) / 1.5;
				return turn % 1.0 < 0.6 ? (HatDirection)((int)turn % 8) : null;
			}

			var (step, progress) = StepAt(seconds);
			return step.Hat != hat.Hat || !Same(step.Device!, hat.Device ?? string.Empty) ? null
				: progress is > 0.15 and < 0.45 ? HatDirection.Up
				: progress is >= 0.45 and < 0.75 ? HatDirection.UpRight
				: null;
		}

		private bool IsPressed(HatSourceDto hat, double seconds) =>
			// The control as the list has it, so that the route and the row of the hat agree.
			default(HatStates).With(1, HatAt(Controls.FirstOrDefault(control => control.Hat == hat.Hat && Same(control.Device!, hat.Device),
				new(hat.Device, Hat: hat.Hat)), seconds)).IsPressed(1, hat.Direction);

		private (SimulatedControl Control, double Progress) StepAt(double seconds)
		{
			var steps = seconds / SecondsPerControl;
			return (_Steps[(int)steps % _Steps.Length], steps % 1.0);
		}

		private static SimulatedControl ControlOf(ButtonSourceDto source) => source switch
		{
			DeviceButtonSourceDto button => new(button.Device, Button: button.Button),
			MouseButtonSourceDto mouse => new(null, MouseButton: mouse.Button.Index),
			KeySourceDto key => new(null, Key: key.Key),
			ComputedButtonSourceDto computed => new(null, Computed: computed.Source, IsButton: true),
			_ => new(source.ToString()),
		};

		private double? Raw(AxisSourceDto source, double seconds) =>
			source is DeviceAxisSourceDto { Device: var device, Axis: var axis } && !IsLost(device) && !IsLacking(new(device, Axis: axis)) ? Math.Round((Position(source, seconds) + 1.0) / 2.0 * RawMax) : null;

		private static DeviceAxisSourceDto As(DeviceAxisSourceDto source, AxisReading reading) =>
			source with { Mode = reading.Mode, Invert = reading.Invert };

		private double Normalized(AxisSourceDto source, double seconds)
		{
			var value = Position(source, seconds);
			if (source is ComputedAxisSourceDto { Source: var measured } && NumberOf(measured) is { } number)
			{
				return In(number, (value + 1.0) / 2.0);
			}

			if (source is ComputedAxisSourceDto { Source: var made } && ValueBehind(made) is { } behind && _Document.Computed![made] is var axisOf
			    && BuiltInSources.PointsIn(axisOf) is { } points && BuiltInSources.FaultOf(points, isCentered: !IsUncentered(made)) is null)
			{
				var place = BuiltInSources.PlaceOf(points, Normalized(behind, seconds));
				if (BuiltInSources.SmoothingIn(axisOf) is { } smoothing)
				{
					place = Smoothed(smoothing, ago => BuiltInSources.PlaceOf(points, Normalized(behind, seconds - ago)));
				}

				value = IsUncentered(made) ? place * 2.0 - 1.0 : place;
			}

			if (source is ComputedAxisSourceDto { Source: var staying } && _Document.Computed?.GetValueOrDefault(staying) is { } moved && BuiltInSources.IsMoved(moved))
			{
				var ends = CurveTunes.MovedNumbersDto.Of(moved);
				value = ends.Min + (value + 1.0) / 2.0 * (ends.Max - ends.Min);
			}

			if (source is ComputedAxisSourceDto computed)
			{
				// From here on the same as an axis of a device in that range.
				source = new DeviceAxisSourceDto
				{
					Device = string.Empty, Axis = Axis.X, Invert = computed.Invert, Deadzone = computed.Deadzone,
					Mode = IsUncentered(computed.Source) ? AxisMode.Unsigned : null,
				};
			}

			if (source is not DeviceAxisSourceDto axis)
			{
				return source is MouseAxisSourceDto { Invert: true } ? -value : value;
			}

			if (_Document.Devices?.GetValueOrDefault(axis.Device) is { } worn && AxisReading.Entry(worn, axis.Axis)?.Ends is { } reach)
			{
				value = reach.ToEnds().Stretch(value);
			}

			var isUnsigned = axis.Mode == AxisMode.Unsigned;
			value = isUnsigned ? (value + 1.0) / 2.0 : value;
			if (axis.Invert == true)
			{
				value = isUnsigned ? 1.0 - value : -value;
			}

			var deadzone = axis.Deadzone ?? 0.0;
			return Math.Abs(value) <= deadzone ? 0.0 : Math.CopySign((Math.Abs(value) - deadzone) / (1.0 - deadzone), value);
		}

		// 0 to 4, the same in every run.
		private double Phase<T>(object key, T source, Func<T, string> textOf)
		{
			if (!_Phases.TryGetValue(key, out var phase))
			{
				var hash = textOf(source).Aggregate(17u, static (hash, letter) => unchecked(hash * 31u + letter));
				_Phases[key] = phase = hash % 400u / 100.0;
			}

			return phase;
		}

		/// <summary>The routes that work in a mode, by the rules of the runtime's routing table.</summary>
		private HashSet<string> ActiveIn(LayerDto layer)
		{
			var active = new HashSet<string>();
			var sources = new HashSet<string>();
			var targets = new HashSet<string>();
			var current = layer;
			for (var steps = 0; current is not null && steps < _Layers.Length; steps++)
			{
				var own = _Routes.Values.Where(route => Same(route.Layer, current.Id)
				                                        && !sources.Contains(SourceKey(route))
				                                        && !targets.Contains(TargetKey(route))).ToArray();
				foreach (var route in own)
				{
					active.Add(route.Id);
					if (TargetKey(route) is { Length: > 0 } target)
					{
						targets.Add(target);
					}

					if ((current.HideSameSource ?? true) && SourceKey(route) is { Length: > 0 } source)
					{
						sources.Add(source);
					}
				}

				var parent = current.Base ?? LayerDto.MainId;
				current = Same(current.Id, LayerDto.MainId) || current.TakesOverNothing == true ? null : _Layers.FirstOrDefault(other => Same(other.Id, parent));
			}

			return active;
		}

		private static string SourceKey(RouteDto route) => route switch
		{
			AxisRouteDto axis => InputKey(axis.Source),
			ZonesRouteDto zones => InputKey(zones.Source),
			AxisToMouseRouteDto mouse => InputKey(mouse.Source),
			AxisToScrollRouteDto scroll => InputKey(scroll.Source),
			_ => string.Empty,
		};

		private static string InputKey(AxisSourceDto source) => source switch
		{
			DeviceAxisSourceDto axis => $"{axis.Device.ToUpperInvariant()}/{axis.Axis}",
			MouseAxisSourceDto mouse => $"mouse:{mouse.Axis}",
			ComputedAxisSourceDto computed => $"computed:{computed.Source.ToUpperInvariant()}",
			_ => string.Empty,
		};

		private static string TargetKey(RouteDto route) =>
			route is AxisRouteDto axis ? $"{axis.Target.Output.ToUpperInvariant()}/{axis.Target.Axis}" : string.Empty;

		private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
	}
}
