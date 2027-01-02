using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>A profile as the runtime takes it.</summary>
public sealed record CompiledProfile
{
	public required string Name { get; init; }
	public required Layer MainLayer { get; init; }
	public required ImmutableArray<Layer> Layers { get; init; }
	public required ImmutableArray<IConfigurableRoute> Routes { get; init; }

	/// <summary>The aliases of the devices that routes read. The others don't have to be connected.</summary>
	public required ImmutableSortedSet<string> UsedDevices { get; init; }

	/// <summary>Whether the profile presses keys, or presses, moves or scrolls the mouse.</summary>
	public required bool SynthesizesInput { get; init; }

	/// <summary>Which route of the profile each library route came from, in the profile's order. For live values.</summary>
	public ImmutableArray<RouteOrigin> Origins { get; init; } = [];

	/// <summary>The computed sources that something uses, and <see cref="UnusedStates"/>.</summary>
	public ImmutableArray<ComputedOrigin> ComputedSources { get; init; } = [];

	/// <summary>The connections that something uses, with their <see cref="ConnectionKeys"/>. Equal ones share one client, and one of the keys.</summary>
	public ImmutableDictionary<Connection, string> Connections { get; init; } = ImmutableDictionary<Connection, string>.Empty;

	/// <summary>The outputs of extensions, as the profile names them. For live values.</summary>
	public ImmutableDictionary<ButtonTarget, CustomButtonTargetDto> ExtensionTargets { get; init; } = ImmutableDictionary<ButtonTarget, CustomButtonTargetDto>.Empty;

	/// <summary>What the outputs with values of their own show. One without rules is left out, so nothing opens its device.</summary>
	public ImmutableArray<OutputRules> Outputs { get; init; } = [];

	/// <summary>What runs beside the profile.</summary>
	public ImmutableArray<WantedCompanion> Companions { get; init; } = [];

	/// <summary>The ids of <see cref="ProfileDocument.ValueOutputs"/>. For live values.</summary>
	public ImmutableDictionary<OutputTarget, string> ValueOutputs { get; init; } = ImmutableDictionary<OutputTarget, string>.Empty;

	/// <summary>
	/// The names under which toggles and virtual sticks of the mouse go along to the profile's next process: a toggle
	/// by the id of its state, a stick by the id of the route or computed source that reads it and its axis.
	/// </summary>
	public HandoverNames HandoverNames { get; init; } = new();

	/// <summary>
	/// The states that nothing uses, only for live values. Their devices aren't among <see cref="UsedDevices"/>, and
	/// one that would need a class of the user that nothing else needs is left out.
	/// </summary>
	public ImmutableArray<IButtonSource> UnusedStates { get; init; } = [];

	/// <summary>The output axes that don't go to their neutral position while the profile is paused.</summary>
	public ImmutableArray<PausedAxisOutput> WhilePaused { get; init; } = [];

	/// <summary>The output axes that are smoothed.</summary>
	public ImmutableArray<SmoothedAxisOutput> SmoothedOutputs { get; init; } = [];

	/// <summary>Settings that are set once for the whole profile, one of each type. Those of a mode are in its <see cref="Layer"/>.</summary>
	public ImmutableArray<SharedSettings> Defaults { get; init; } = [];

	/// <summary>What the user has set for all profiles. Null if nobody has asked for it, see <see cref="LoadedProfile.DefaultsOfThisPc"/>.</summary>
	public SettingsOfThisPc? DefaultsOfThisPc { get; init; }

	/// <summary>The mode that it starts in. Null for the main one.</summary>
	public LayerReference? StartLayer { get; init; }

	/// <summary>It starts in the mode that was active when it ended.</summary>
	public bool StartsInLastLayer { get; init; }

	/// <summary>The profile is paused for as long as this is on.</summary>
	public IButtonSource? PausedWhile { get; init; }

	/// <summary>Where output axes are until a route moves them.</summary>
	public ImmutableArray<StartAxisOutput> AtStart { get; init; } = [];
}

/// <summary>A library route and the profile route it was made from. A route with zones gives one per zone, and one for the steps of an axis one per output.</summary>
public sealed record RouteOrigin
{
	public required string Id { get; init; }
	public required string Layer { get; init; }
	public required IConfigurableRoute Route { get; init; }
}

public static partial class ProfileCompiler
{
	/// <param name="profile">The profile and its devices.</param>
	/// <param name="deviceIds">The device id of each alias that is assigned to a device.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <exception cref="ProfileException">The profile has errors, or uses a device that has no id.</exception>
	public static CompiledProfile Compile(LoadedProfile profile, IReadOnlyDictionary<string, int> deviceIds,
		CustomKinds? customTypes = null) => Compile(profile, deviceIds, customTypes, isTunable: false);

	/// <param name="profile">The profile and its devices.</param>
	/// <param name="deviceIds">The device id of each alias that is assigned to a device.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <param name="isTunable">
	/// Curves get the names of <see cref="CurveTunes"/>, so that a runtime built with live tuning can change their
	/// numbers. Without it they have none, and equal curves stay equal for the runtime.
	/// </param>
	/// <exception cref="ProfileException">The profile has errors, or uses a device that has no id.</exception>
	public static CompiledProfile Compile(LoadedProfile profile, IReadOnlyDictionary<string, int> deviceIds,
		CustomKinds? customTypes, bool isTunable) => Compile(profile, deviceIds, customTypes, isTunable, isWatch: false);

	/// <param name="isWatch">
	/// The profile is only read, to show values. So <see cref="CompiledProfile.UnusedStates"/> has those of the user's own classes
	/// too: somebody who has just added one wants to see whether it works, before anything uses it.
	/// </param>
	/// <param name="isTrial">Its route only hears what an input gives, and presses nothing. So it can have one that must not press anything.</param>
	internal static CompiledProfile Compile(LoadedProfile profile, IReadOnlyDictionary<string, int> deviceIds,
		CustomKinds? customTypes, bool isTunable, bool isWatch, bool isTrial = false)
	{
		// A description alone is enough for an editor, but not to run anything.
		var runnable = (customTypes ?? CustomKinds.Empty).Runnable;
		var errors = ProfileValidator.Validate(profile, runnable)
			.RemoveAll(problem => problem.Severity != ProblemSeverity.Error || (isTrial && problem.Code == ProfileValidator.PressesWithoutLeave));
		return errors.Length > 0
			? throw new ProfileException(errors)
			: new Compiler(profile, deviceIds, runnable) { IsTunable = isTunable, IsWatch = isWatch }.Run();
	}

	/// <summary>
	/// One curve of a profile with other numbers, as <see cref="ITunableRuntime.TryTune"/> takes it.
	/// </summary>
	/// <param name="profile">The profile that runs.</param>
	/// <param name="deviceIds">As for <see cref="Compile(LoadedProfile,IReadOnlyDictionary{string,int},CustomKinds)"/>.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <param name="tuneId">Its name, see <see cref="CurveTunes"/>.</param>
	/// <param name="modifier">A curve, a blended curve or a smoothing, from <see cref="CurveTunes.With"/>.</param>
	public static IAxisModifier CompileTuned(LoadedProfile profile, IReadOnlyDictionary<string, int> deviceIds,
		CustomKinds? customTypes, string tuneId, ModifierDto modifier) =>
		new Compiler(profile, deviceIds, (customTypes ?? CustomKinds.Empty).Runnable) { IsTunable = true }.Tuned(modifier, tuneId);

	/// <summary>An output with a value, as <see cref="IOutputTestRuntime.TestOutput"/> takes it. Its rules don't count.</summary>
	/// <param name="profile">The profile that runs. The output doesn't have to be in it, but the devices that it names do.</param>
	/// <param name="deviceIds">As for <see cref="Compile(LoadedProfile,IReadOnlyDictionary{string,int},CustomKinds)"/>.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <param name="output">Its type and settings.</param>
	/// <param name="value">What it is to show.</param>
	internal static OutputRules CompileTest(LoadedProfile profile, IReadOnlyDictionary<string, int> deviceIds, CustomKinds? customTypes, ValueOutputDto output, JsonNode value) =>
		new Compiler(profile, deviceIds, (customTypes ?? CustomKinds.Empty).Runnable).Test(output, value);

	/// <summary>Makes everything that extensions offer and that the user doesn't have to set up first, with the connections of this profile.</summary>
	/// <param name="packages">The extensions.</param>
	internal static ImmutableArray<OfferedType> CompileOffers(LoadedProfile profile, IReadOnlyDictionary<string, int> deviceIds, CustomKinds? customTypes, ImmutableArray<string> packages)
	{
		var kinds = (customTypes ?? CustomKinds.Empty).Runnable;
		var compiler = new Compiler(profile, deviceIds, kinds);
		var devices = OfferedEntries.Describe(profile.Devices);
		return
		[
			..from package in packages
			from kind in kinds
			where OfferedEntries.HasAny(kind) && OfferedEntries.IsOf(kind.Schema, package)
			let schema = CustomEntries.DescribeFor(kind, CustomEntries.Describe(kind, kind.Schema, static _ => { }), devices)
			from list in OfferedEntries.Lists(schema, profile.Devices)
			select new OfferedType(schema.Type, package, [..list.Entries.Select(entry => Create(schema, entry))], list.Device),
		];

		OfferedSource Create(CustomSchema schema, CustomEntry entry)
		{
			if (!OfferedEntries.IsReadable(schema, entry))
			{
				return default;
			}

			try
			{
				return new(compiler.ToCustomAlone(new ComputedSourceDto { Type = schema.Type, Package = schema.Package, Settings = entry.Values }), null);
			}
			catch (CustomTypeException exception)
			{
				return new(null, exception.Cause.Message);
			}
			catch (ProfileException exception)
			{
				return new(null, exception.Message);
			}
		}
	}

	private sealed partial class Compiler(LoadedProfile profile, IReadOnlyDictionary<string, int> deviceIds,
		CustomKinds customTypes)
	{
		private readonly ProfileDocument _Document = profile.Document;

		/// <summary>See <see cref="ProfileCompiler.Compile(LoadedProfile,IReadOnlyDictionary{string,int},CustomKinds,bool)"/>.</summary>
		public bool IsTunable { get; init; }

		public IAxisModifier Tuned(ModifierDto modifier, string tuneId) => Modifier(modifier, tuneId)!;

		private string? TuneOf(RouteDto route) => IsTunable ? CurveTunes.OfRoute(route.Id) : null;

		private static string? Inside(string? tuneId, string part) => tuneId is null ? null : CurveTunes.Inside(tuneId, part);

		private readonly HashSet<string> _UsedDevices = [];
		private readonly List<RouteOrigin> _Origins = [];
		private readonly Dictionary<ButtonTarget, CustomButtonTargetDto> _ExtensionTargets = [];
		private readonly Dictionary<OutputTarget, string> _ValueOutputs = [];
		private readonly Dictionary<string, MouseAxisBinding> _MouseSticks = new(StringComparer.Ordinal);

		/// <summary>The route that is being made.</summary>
		private string? _RouteId;

		public CompiledProfile Run()
		{
			var layers = _Document.Layers.OrEmpty();
			var main = layers.First(static layer => ProfileIds.IsMain(layer.Id));
			var compiled = new CompiledProfile
			{
				Name = profile.Name,
				MainLayer = new(LayerDto.MainId)
				{
					OnActivated = Actions(main.OnActivated, main),
					OnDeactivated = Actions(main.OnDeactivated, main),
				},
				Layers = [],
				Routes =
				[
					.._Document.LayerControls.OrEmpty().Select(ToControl),
					.._Document.Routes.OrEmpty().SelectMany(ToRoutes),
				],
				Outputs = [.._Document.ValueOutputs.OrEmpty().Where(static output => !output.Rules.OrEmpty().IsEmpty).Select(ToOutput)],
				StartLayer = StartLayer(),
				StartsInLastLayer = _Document.StartsIn?.LastUsed == true,
				PausedWhile = _Document.PausedWhile is { } paused ? Source(paused) : null,
				UsedDevices = [],
				SynthesizesInput = SynthesizesInput(),
				Defaults = ToDefaults(_Document.Defaults),
				DefaultsOfThisPc = ToDefaultsOfThisPc(),
				Companions = Companions(),
			};
			ImmutableSortedSet<string> usedDevices = [.._UsedDevices];
			var unusedStates = UnusedStates();
			return compiled with
			{
				// After the devices in use: what a mode only blocks is never read for that, so it is free for live values.
				Layers = [..layers.Where(static layer => !ProfileIds.IsMain(layer.Id)).Select(ToLayer)],
				UsedDevices = usedDevices,
				Origins = [.._Origins],
				ExtensionTargets = _ExtensionTargets.ToImmutableDictionary(),
				Connections = _ConnectionKeys.ToImmutableDictionary(),
				ValueOutputs = _ValueOutputs.ToImmutableDictionary(),
				UnusedStates = unusedStates,
				WhilePaused = [..WhilePaused()],
				SmoothedOutputs = [..SmoothedOutputs()],
				AtStart = [..AtStart()],
				ComputedSources =
				[
					.._Computed.OrderBy(static source => source.Key, StringComparer.Ordinal)
						.Select(static source => new ComputedOrigin { Id = source.Key, Source = source.Value }),
				],
				HandoverNames = HandoverNames(),
			};
		}

		private IEnumerable<PausedAxisOutput> WhilePaused() =>
			from output in _Document.Outputs?.Values ?? []
			from paused in output.WhilePaused ?? ImmutableSortedDictionary<string, PausedAxisDto>.Empty
			where ControlNames.TryParseAxis(paused.Key, out _)
			select new PausedAxisOutput
			{
				Output = new(output.DeviceId, ControlNames.TryParseAxis(paused.Key, out var axis) ? axis : default),
				Position = paused.Value.Output switch
				{
					BlockedAxisBehavior.Keep => BlockedAxisOutput.Keep,
					BlockedAxisBehavior.Min => BlockedAxisOutput.Min,
					BlockedAxisBehavior.Max => BlockedAxisOutput.Max,
					BlockedAxisBehavior.Value => BlockedAxisOutput.At(paused.Value.Value ?? 0),
					_ => BlockedAxisOutput.Center,
				},
			};

		private IEnumerable<SmoothedAxisOutput> SmoothedOutputs() =>
			from output in _Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty
			from smoothed in output.Value.Smoothed ?? ImmutableSortedDictionary<string, SmoothingDto>.Empty
			let axis = ControlNames.TryParseAxis(smoothed.Key, out var known) ? known : (Axis?)null
			where axis is not null
			select new SmoothedAxisOutput
			{
				Output = new(output.Value.DeviceId, axis.Value),
				Smoothing = smoothed.Value.ToSmoothing(IsTunable ? CurveTunes.OfOutput(output.Key, axis.Value) : null),
			};

		private bool SynthesizesInput() =>
			_Document.Layers.OrEmpty().Any(static layer =>
				layer.OnActivated.OrEmpty().Any(IsInput) || layer.OnDeactivated.OrEmpty().Any(IsInput))
			|| _Document.Routes.OrEmpty().Any(static route => route switch
			{
				AxisToMouseRouteDto or AxisToScrollRouteDto => true,
				// An output of an extension can press keys, but if it only sets a light, nobody should be asked for permissions.
				ButtonRouteDto button => button.Target is not (OutputButtonTargetDto or OutputHatTargetDto or CustomButtonTargetDto),
				ZonesRouteDto zones => zones.Bound.Any(static zone => zone.Target is not (OutputButtonTargetDto or OutputHatTargetDto or CustomButtonTargetDto)),
				StepsRouteDto steps => steps is not { More: null or OutputButtonTargetDto or OutputHatTargetDto or CustomButtonTargetDto, Less: null or OutputButtonTargetDto or OutputHatTargetDto or CustomButtonTargetDto },
				MacroRouteDto macro => macro.OnPress.OrEmpty().Any(IsInput) || macro.OnRelease.OrEmpty().Any(IsInput),
				_ => false,
			});

		private static bool IsInput(MacroActionDto action) =>
			action is not (PressDto or ReleaseDto or WaitDto or ActivateLayerDto or DeactivateLayerDto or CycleLayersActionDto or PreviousLayerActionDto or PressCustomDto or ReleaseCustomDto
				or PressHatDto or ReleaseHatDto or UnsupportedActionDto) && !IsMacroStep(action);

		// The id is the layer's name at runtime. The display name can change or repeat.
		private Layer ToLayer(LayerDto layer) => WithDefaults(ToPlainLayer(layer), layer);

		private Layer ToPlainLayer(LayerDto layer) => new(layer.Id, layer.Base ?? LayerDto.MainId)
		{
			TakesOverNothing = layer.TakesOverNothing ?? false,
			HideSameSource = layer.HideSameSource ?? true,
			HideSameTarget = layer.HideSameTarget ?? false,
			Blocks = [..layer.Blocks.OrEmpty().SelectMany(ToBlocks)],
			OnActivated = Actions(layer.OnActivated, layer),
			OnDeactivated = Actions(layer.OnDeactivated, layer),
		};

		private IConfigurableRoute ToControl(LayerControlDto control) => control switch
		{
			HoldLayerDto hold => Source(hold.Source).UseLayer(hold.Layer, hold.Inverted ?? false),
			CycleLayersDto cycle => new LayerCycleRoute(Source(cycle.Source), LayerList(cycle.Layers)),
			PreviousLayerDto previous => ToPreviousLayer(previous),
			_ => throw Unknown(control),
		};

		private static ImmutableArray<LayerReference> LayerList(ImmutableArray<string> ids) =>
			[..ids.Select(static id => (LayerReference)id)];

		private IEnumerable<IConfigurableRoute> ToRoutes(RouteDto route)
		{
			_RouteId = route.Id;
			ImmutableArray<IConfigurableRoute> routes = [..ToUnlayeredRoutes(route)];
			_RouteId = null;
			_Origins.AddRange(routes.SelectMany(Reported).Select(inner => new RouteOrigin { Id = route.Id, Layer = route.Layer, Route = inner }));
			return InLayer(route, routes);
		}

		private IEnumerable<IConfigurableRoute> ToUnlayeredRoutes(RouteDto route) => route switch
		{
			ButtonRouteDto button => [new ButtonToTargetRoute { Source = Source(button.Source), Target = Target(button.Target) }],
			AxisRouteDto axis =>
			[
				new AxisRoute
				{
					Source = Source(axis.Source, AxisReading.HasSettings(axis.Scale, axis.Offset)),
					OutputBinding = Target(axis.Target),
					Scale = axis.Scale ?? RouteAxisOptions.DefaultScale,
					Offset = axis.Offset ?? 0,
					Modifier = Modifier(axis.Modifier, TuneOf(axis)),
				},
			],
			ZonesRouteDto zones => zones.Bound.Select(zone => (IConfigurableRoute)ToZone(zones.Source, zone, zone.Target!)),
			AxisToMouseRouteDto mouse => [ToMouse(mouse)],
			AxisToScrollRouteDto scroll => [ToScroll(scroll)],
			MacroRouteDto macro => [ToMacro(macro)],
			StepsRouteDto steps => steps.SendsNothing() ? [] : [ToSteps(steps)],
			UnsupportedRouteDto { Why: not null } => [],
			MergedAxisRouteDto merged =>
			[
				Source(merged.First).MergeWith(Source(merged.Second), new()
				{
					OutputBinding = Target(merged.Target),
					First = AxisOptions(merged.First),
					Second = AxisOptions(merged.Second),
					Mode = merged.Mode ?? MergeMode.Sum,
					Modifier = Modifier(merged.Modifier, TuneOf(merged)),
				}),
			],
			FineAxisRouteDto fine => [ToFineAxis(fine)],
			AbsoluteRelativeRouteDto relative => [ToAbsoluteRelative(relative)],
			SplitAxisRouteDto split => split.SendsNothing() ? [] : [ToSplit(split)],
			_ => throw Unknown(route),
		};

		private ButtonMacroRoute ToMacro(MacroRouteDto macro)
		{
			var route = new ButtonMacroRoute
			{
				Name = macro.Name,
				Binding = Source(macro.Source),
				OnPress = Actions(macro.OnPress),
				OnRelease = Actions(macro.OnRelease),
				Reentry = macro.Reentry ?? ButtonMacroRoute.DefaultReentry,
			};
			return macro.Repeat is not null || macro.OthersWait == true ? WithMore(route, macro) : route;
		}

		private AxisZoneRoute ToZone(AxisSourceDto source, ZoneDto zone, ButtonTargetDto target)
		{
			var route = new AxisZoneRoute
			{
				Source = Source(source, hasRouteSettings: true),
				Target = Target(target),
				Min = zone.Min,
				Max = zone.Max,
			};
			route = route with
			{
				IncludeMax = zone.IncludeMax ?? route.IncludeMax,
				Inverted = zone.Inverted ?? route.Inverted,
				Mode = zone.Mode ?? route.Mode,
				PulseDuration = Duration(zone.PulseMs),
				Settings = Chosen<ZoneSettings>(zone.Settings),
			};
			return zone.From is { } from ? WithEntry(route, from) : route;
		}

		private AxisToMouseRoute ToMouse(AxisToMouseRouteDto mouse)
		{
			var route = new AxisToMouseRoute
			{
				Source = Source(mouse.Source, hasRouteSettings: false),
				Direction = mouse.Direction,
				Modifier = Modifier(mouse.Modifier, TuneOf(mouse)),
			};
			return route with { Sensitivity = mouse.Sensitivity ?? route.Sensitivity };
		}

		private AxisToScrollRoute ToScroll(AxisToScrollRouteDto scroll)
		{
			var route = new AxisToScrollRoute
			{
				Source = Source(scroll.Source, hasRouteSettings: false),
				Axis = scroll.Axis,
				Modifier = Modifier(scroll.Modifier, TuneOf(scroll)),
			};
			return route with
			{
				Unit = scroll.Unit ?? route.Unit,
				Sensitivity = scroll.Sensitivity ?? route.Sensitivity,
			};
		}

		private IAxisSource Source(MergedInputDto input) =>
			Source(input.Source, AxisReading.HasSettings(input.Scale, input.Offset));

		private RouteAxisOptions AxisOptions(MergedInputDto input) => new()
		{
			Scale = input.Scale ?? RouteAxisOptions.DefaultScale,
			Offset = input.Offset ?? 0,
			Modifier = Modifier(input.Modifier),
		};

		private FineAxisRoute ToFineAxis(FineAxisRouteDto fine)
		{
			var options = new FineAxisOptions
			{
				CoarseAxis = Target(fine.Coarse),
				FineAxis = Target(fine.Fine),
				FineAxisScale = fine.FineScale,
				SwitchAxes = Modifiers(fine.SwitchAxes.OrEmpty()),
				Modifier = Modifier(fine.Modifier, TuneOf(fine)),
			};
			return Source(fine.Source, AxisReading.HasSettings(fine.Scale, fine.Offset)).RouteWithFineAxis(options with
			{
				SwitchThreshold = fine.SwitchThreshold ?? options.SwitchThreshold,
				Overflow = fine.Overflow ?? options.Overflow,
				FineDeadzone = fine.FineDeadzone ?? options.FineDeadzone,
				Hysteresis = fine.Hysteresis ?? options.Hysteresis,
				Scale = fine.Scale ?? options.Scale,
				Offset = fine.Offset ?? options.Offset,
			});
		}

		private SplitAxisRoute ToSplit(SplitAxisRouteDto split)
		{
			var tuneId = TuneOf(split);
			return Source(split.Source, split.HasPositions).SplitIntoHalves(new()
			{
				Id = tuneId,
				Lower = Half(split.Lower, SplitAxisRouteDto.LowerPath),
				Upper = Half(split.Upper, SplitAxisRouteDto.UpperPath),
				SplitAt = split.SplitAt,
				Gap = split.Gap ?? 0.0,
				Travel = split.Travel ?? SplitTravel.Whole,
			});

			SplitHalfOptions? Half(SplitHalfDto half, string part) => half.Target is not { } target ? null : new()
			{
				OutputBinding = Target(target),
				Modifier = Modifier(half.Modifier, Inside(tuneId, part)),
				Invert = half.Invert ?? false,
			};
		}

		private AbsoluteRelativeAxisRoute ToAbsoluteRelative(AbsoluteRelativeRouteDto dto)
		{
			var o = new AbsoluteRelativeAxisOptions
			{
				// The tracked position goes along when the profile is applied while it runs.
				Id = dto.Id,
				IncreaseAxis = Target(dto.Increase),
				DecreaseAxis = Target(dto.Decrease),
			};
			return Source(dto.Source, hasRouteSettings: false).RouteAbsoluteRelative(o with
			{
				SourceInputMinimum = dto.SourceInputMinimum ?? o.SourceInputMinimum,
				SourceInputMaximum = dto.SourceInputMaximum ?? o.SourceInputMaximum,
				ResetWhileInputAtMinimum = dto.ResetWhileInputAtMinimum ?? o.ResetWhileInputAtMinimum,
				ResumeDelayAfterMinimum = Duration(dto.ResumeDelayAfterMinimumMs) ?? o.ResumeDelayAfterMinimum,
				IncreaseRestPosition = dto.IncreaseRestPosition ?? o.IncreaseRestPosition,
				DecreaseRestPosition = dto.DecreaseRestPosition ?? o.DecreaseRestPosition,
				Minimum = dto.Minimum ?? o.Minimum,
				Maximum = dto.Maximum ?? o.Maximum,
				InitialValue = dto.InitialValue ?? o.InitialValue,
				Gain = dto.Gain ?? o.Gain,
				TargetVelocityFeedForward = dto.TargetVelocityFeedForward ?? o.TargetVelocityFeedForward,
				TargetVelocitySmoothingTimeConstant =
					Duration(dto.TargetVelocitySmoothingMs) ?? o.TargetVelocitySmoothingTimeConstant,
				TargetVelocityDeadband = dto.TargetVelocityDeadband ?? o.TargetVelocityDeadband,
				TargetPositionSmoothingTimeConstant =
					Duration(dto.TargetPositionSmoothingMs) ?? o.TargetPositionSmoothingTimeConstant,
				SuppressOpposingPulseUntilSourceReverses =
					dto.SuppressOpposingPulseUntilSourceReverses ?? o.SuppressOpposingPulseUntilSourceReverses,
				DirectionReversalBoostTime = Duration(dto.DirectionReversalBoostMs) ?? o.DirectionReversalBoostTime,
				IncreaseResponseDeadzone = dto.IncreaseResponseDeadzone ?? o.IncreaseResponseDeadzone,
				DecreaseResponseDeadzone = dto.DecreaseResponseDeadzone ?? o.DecreaseResponseDeadzone,
				IncreaseResponseExponent = dto.IncreaseResponseExponent ?? o.IncreaseResponseExponent,
				DecreaseResponseExponent = dto.DecreaseResponseExponent ?? o.DecreaseResponseExponent,
				IncreaseResponseTimeConstant = Duration(dto.IncreaseResponseMs) ?? o.IncreaseResponseTimeConstant,
				DecreaseResponseTimeConstant = Duration(dto.DecreaseResponseMs) ?? o.DecreaseResponseTimeConstant,
				MaxOutput = dto.MaxOutput ?? o.MaxOutput,
				MinOutput = dto.MinOutput ?? o.MinOutput,
				ErrorTolerance = dto.ErrorTolerance ?? o.ErrorTolerance,
				IncreaseEdgeHoldTime = Duration(dto.IncreaseEdgeHoldMs) ?? o.IncreaseEdgeHoldTime,
				DecreaseEdgeHoldTime = Duration(dto.DecreaseEdgeHoldMs) ?? o.DecreaseEdgeHoldTime,
				OutputRiseTime = Duration(dto.OutputRiseMs) ?? o.OutputRiseTime,
				OutputFallTime = Duration(dto.OutputFallMs) ?? o.OutputFallTime,
				IncreaseTimeToFull = Duration(dto.IncreaseTimeToFullMs) ?? o.IncreaseTimeToFull,
				DecreaseTimeToFull = Duration(dto.DecreaseTimeToFullMs) ?? o.DecreaseTimeToFull,
			});
		}

		private static TimeSpan? Duration(double? milliseconds) =>
			milliseconds is { } value ? TimeSpan.FromMilliseconds(value) : null;

		private IAxisSource ModifierAxis(AxisSourceDto source) => source is DeviceAxisSourceDto axis
			? Binding(axis, AxisReading.InModifier(profile.Devices, axis))
			: Source(source, hasRouteSettings: false);

		// The axis of a device is a modifier itself. A computed one is not.
		private IAxisModifier AxisValue(AxisSourceDto source) => ModifierAxis(source) switch
		{
			AxisBinding axis => axis,
			var other => new AxisBindingWithModifier { SourceAxis = other, Modifier = null },
		};

		// The runtime knows nothing of where an axis rests: what the source reads is in the binding, and so is the
		// position that stands in for the axis while its device is gone.
		private AxisBinding Binding(DeviceAxisSourceDto axis, AxisReading reading) =>
			!IsLenient && profile.Devices.TryGetValue(axis.Device, out var measured) && AxisReading.Entry(measured, axis.Axis)?.Ends is { } ends
				? WithEnds(PlainBinding(axis, reading), ends)
				: PlainBinding(axis, reading);

		private AxisBinding PlainBinding(DeviceAxisSourceDto axis, AxisReading reading) =>
			new(DeviceId(axis.Device), axis.Axis, reading.Mode, reading.Invert, axis.Deadzone ?? 0)
			{
				Neutral = profile.Devices.TryGetValue(axis.Device, out var device)
					? AxisReading.Entry(device, axis.Axis)?.Neutral switch
					{
						{ Kind: NeutralKind.Center } => 0.0,
						{ Kind: NeutralKind.Min } => -1.0,
						{ Kind: NeutralKind.Max } => 1.0,
						{ Kind: NeutralKind.Value, Value: { } value } => Math.Clamp(value, -1.0, 1.0),
						_ => null,
					}
					: null,
			};

		/// <param name="source">What the route reads.</param>
		/// <param name="hasRouteSettings">See <see cref="RouteAxisSource.HasRouteSettings"/>.</param>
		private IAxisSource Source(AxisSourceDto source, bool hasRouteSettings)
		{
			switch (source)
			{
				case DeviceAxisSourceDto axis:
					return Binding(axis, AxisReading.Of(profile.Devices, axis, hasRouteSettings));
				case MouseAxisSourceDto mouse:
					MouseAxisBinding binding = new()
					{
						Axis = mouse.Axis,
						Mode = mouse.Mode ?? MouseAxisMode.VirtualStick,
						CountsPerUnit = mouse.CountsPerUnit ?? MouseAxisBinding.DefaultCountsPerUnit,
						Invert = mouse.Invert ?? false,
						Recenter = mouse.Recenter is { } recenter ? Source(recenter) : null,
					};
					if (binding.Mode == MouseAxisMode.VirtualStick && MouseStickOwner() is { } owner)
					{
						// The first one, if a route reads the same axis of the mouse twice.
						_MouseSticks.TryAdd($"{owner}/{binding.Axis}", binding);
					}

					return binding;
				case ComputedAxisSourceDto computed:
					return ComputedAxis(computed);
				default:
					throw Unknown(source);
			}
		}

		/// <summary>What reads the mouse, as a name that lasts: the innermost computed source, or else the route.</summary>
		private string? MouseStickOwner() => _ComputedPath.Count != 0
			? $"computed:{_ComputedPath[^1]}"
			: _RouteId is { } route ? $"route:{route}" : null;

		private IButtonSource Source(ButtonSourceDto source) => source switch
		{
			DeviceButtonSourceDto button => new ButtonBinding(DeviceId(button.Device), button.Button),
			HatSourceDto hat => new HatBinding(DeviceId(hat.Device), hat.Hat, hat.Direction),
			KeySourceDto key => new KeyBinding(key.Key),
			MouseButtonSourceDto mouse => new MouseButtonBinding(mouse.Button),
			ProcessSourceDto { Condition: ProcessConditionKind.Running } process => ProcessEvents.For(process.Program).Running,
			ProcessSourceDto process => ProcessEvents.For(process.Program).Focused,
			ComputedButtonSourceDto computed => (IButtonSource)Computed(computed.Source),
			GroupSourceDto group => new CombinedState { Kind = group.Of, Parts = [..group.Parts.Select(Source)] },
			CompareSourceDto compare => new ComparedState
			{
				Value = Compared(compare.Value), Sign = compare.Sign, Number = compare.Number ?? 0.0, Other = compare.Other is { } other ? Compared(other) : null,
			},
			RangeSourceDto range => new RangeState { Value = Compared(range.Value), Lower = Limit(range.Lower), Upper = Limit(range.Upper) },
			// It is found by its name, whatever else it has.
			LayerSourceDto mode => new LayerState(ProfileIds.IsMain(mode.Layer) ? Layer.Main : new Layer(mode.Layer)),
			NotSourceDto not => Source(not.Source).Inverted(),
			PressSourceDto press => ToPress(press),
			_ => throw Unknown(source),
		};

		private RangeLimit Limit(RangeLimitDto limit) => new() { Number = limit.Number ?? 0.0, Other = limit.Other is { } other ? Compared(other) : null, IsIncluded = limit.IsIncluded };

		private int DeviceId(string alias)
		{
			_UsedDevices.Add(alias);
			return deviceIds.TryGetValue(alias, out var id)
				? id
				: throw NotAssigned(alias);
		}

		private ProfileException NotAssigned(string alias) => new(new ProfileProblem
		{
			Severity = ProblemSeverity.Error,
			Code = "device.no-identity",
			Path = $"devices.{alias}",
			Message = $"'{profile.Devices[alias].Name ?? alias}' is used, but not assigned to a device.",
		});

		private uint OutputId(string id) => IsLenient ? LenientOutputId(id) : _Document.Outputs![id].DeviceId;

		// Only has to tell the outputs apart: a simulated route sends nothing.
		private uint LenientOutputId(string id)
		{
			var place = (_Document.Outputs?.Keys ?? []).TakeWhile(key => !ProfileIds.Comparer.Equals(key, id)).Count();
			return (uint)place + 1;
		}

		private ButtonTarget ExtensionTarget(CustomButtonTargetDto custom)
		{
			var target = (ButtonTarget)ToCustom(custom);
			_ExtensionTargets.TryAdd(target, custom);
			return target;
		}

		private OutputAxisBinding Target(AxisTargetDto target) => new(OutputId(target.Output), target.Axis);

		private ButtonTarget Target(ButtonTargetDto target) => target switch
		{
			OutputButtonTargetDto button => new OutputButtonBinding(OutputId(button.Output), button.Button),
			KeyTargetDto key => new KeyTarget(key.Key),
			MouseButtonTargetDto mouse => new MouseButtonTarget { Button = mouse.Button },
			ScrollTargetDto scroll => ScrollTarget.Towards(scroll.Direction, scroll.Amount ?? 1,
				scroll.Unit ?? MouseScrollUnit.Notch),
			OutputHatTargetDto hat => ToOutputHat(hat),
			MouseMoveTargetDto move => ToMouseMove(move),
			CustomButtonTargetDto custom => ExtensionTarget(custom),
			_ => throw Unknown(target),
		};

		private ImmutableArray<IAxisModifier> Modifiers(ImmutableArray<ModifierDto> modifiers) =>
			[..modifiers.Select(modifier => Modifier(modifier)!)];

		private IAxisModifier? Modifier(ModifierDto? modifier) => Modifier(modifier, null);

		/// <param name="modifier">What to make.</param>
		/// <param name="tuneId">Its name for live tuning, see <see cref="CurveTunes"/>. Null: its numbers stay as they are.</param>
		private IAxisModifier? Modifier(ModifierDto? modifier, string? tuneId) =>
			HasStandIns ? ModifierOrStandIn(modifier, tuneId) : MakeModifier(modifier, tuneId);

		private IAxisModifier? MakeModifier(ModifierDto? modifier, string? tuneId) => modifier switch
		{
			null => null,
			CurveTunes.SplitNumbersDto numbers => SplitMath.Tuned(numbers.SplitAt, numbers.Gap ?? 0.0),
			CurveTunes.MovedNumbersDto numbers => numbers.ToAxis().ForTuning(),
			CurveReferenceDto reference => Referenced(reference),
			CurveDto curve => IsLenient ? ToLenientCurve(curve) : ToCurve(curve) with { Id = tuneId },
			BlendedCurveDto blended => ToBlended(blended, tuneId),
			PointCurveDto points => ToPointCurve(points, tuneId),
			RoundDeadzoneDto deadzone => ToRoundDeadzone(deadzone, tuneId),
			TrimDto trim => ToTrim(trim, tuneId),
			// A graph has no time. It shows where the output ends up, and that is where it would be without this.
			SmoothingDto smoothing => IsLenient ? ToLenientCurve(new()) : smoothing.ToSmoothing(tuneId),
			WhenPressedDto whenPressed => new WhenButtonPressedAxisModifier
			{
				Buttons = HasStandIns ? [..whenPressed.Buttons.Select(static button => new SimulatedButton(button))] : [..whenPressed.Buttons.Select(Source)],
				WhenPressed = Modifier(whenPressed.Pressed, Inside(tuneId, CurveTunes.Pressed)),
				WhenNotPressed = Modifier(whenPressed.NotPressed, Inside(tuneId, CurveTunes.NotPressed)),
				Stateful = whenPressed.Stateful ?? WhenButtonPressedStateful.None,
			},
			AxisValueDto { Modifier: null } value => AxisValue(value.Source),
			AxisValueDto value => new AxisBindingWithModifier
			{
				SourceAxis = ModifierAxis(value.Source),
				Modifier = Modifier(value.Modifier, Inside(tuneId, CurveTunes.Modifier)),
			},
			ModifierChainDto chain => new ModifierChain
			{
				Steps = [..chain.Steps.OrEmpty().Select((step, index) => Modifier(step, tuneId is null ? null : CurveTunes.InsideStep(tuneId, index))!)],
			},
			CustomModifierDto custom => (IAxisModifier)ToCustom(custom),
			_ => throw Unknown(modifier),
		};

		private readonly HashSet<string> _Following = new(ProfileIds.Comparer);

		// The validator reports curves that refer to each other in a circle. Without it, as for a graph in the editor, this ends them.
		private IAxisModifier? Referenced(CurveReferenceDto reference)
		{
			if (!_Following.Add(reference.Curve))
			{
				throw new InvalidOperationException("Curves refer to each other in a loop.");
			}

			try
			{
				// A shared curve has one name, whoever uses it.
				return Modifier(_Document.Curves![reference.Curve], IsTunable ? reference.Curve : null);
			}
			finally
			{
				_Following.Remove(reference.Curve);
			}
		}

		private static AxisCurve ToCurve(CurveDto curve)
		{
			var defaults = new AxisCurve();
			return new()
			{
				Max = curve.Max ?? defaults.Max,
				Exponent = curve.Exponent ?? defaults.Exponent,
				LinearShare = curve.LinearShare ?? defaults.LinearShare,
				Saturation = curve.Saturation ?? defaults.Saturation,
			};
		}

		private BlendedAxisCurve ToBlended(BlendedCurveDto dto, string? tuneId)
		{
			var curve = new BlendedAxisCurve
			{
				Id = tuneId,
				NormalCurve = Modifier(dto.Normal, Inside(tuneId, CurveTunes.Normal))!,
				PrecisionCurve = Modifier(dto.Precision, Inside(tuneId, CurveTunes.Precision))!,
				ModifierAxes = HasOneLever ? [SimulatedLever.Instance] : Modifiers(dto.Factors),
				BlendFactorCurve = Modifier(dto.FactorCurve, Inside(tuneId, CurveTunes.FactorCurve)),
			};
			return curve with
			{
				FactorLow = dto.FactorLow ?? curve.FactorLow,
				FactorHigh = dto.FactorHigh ?? curve.FactorHigh,
				Stateful = dto.Stateful ?? curve.Stateful,
				RestThreshold = dto.RestThreshold ?? curve.RestThreshold,
				OffsetDecayTime = Duration(dto.OffsetDecayMs) ?? curve.OffsetDecayTime,
				OffsetFadeStart = dto.OffsetFadeStart ?? curve.OffsetFadeStart,
				OffsetFadeEnd = dto.OffsetFadeEnd ?? curve.OffsetFadeEnd,
				LeverSmoothingTimeConstant = Duration(dto.LeverSmoothingMs) ?? curve.LeverSmoothingTimeConstant,
			};
		}

		/// <param name="mode">The mode that they belong to. Null in a macro.</param>
		private ImmutableArray<IMacroAction> Actions(ImmutableArray<MacroActionDto>? actions, LayerDto? mode = null) =>
			// What an importer only noted doesn't run.
			[..actions.OrEmpty().Where(static action => action is not UnsupportedActionDto { Why: not null }).Select(action => ToAction(action, mode))];

		private IMacroAction ToAction(MacroActionDto action) => ToAction(action, null);

		private IMacroAction ToAction(MacroActionDto action, LayerDto? mode) => action switch
		{
			_ when IsMacroStep(action) => ToMacroStep(action, mode),
			PreviousLayerActionDto => ToPreviousLayer(),
			PressHatDto press => ToPressHat(press),
			ReleaseHatDto release => ToReleaseHat(release),
			PressDto press => new OutputButtonBinding(OutputId(press.Output), press.Button).Press(),
			ReleaseDto release => new OutputButtonBinding(OutputId(release.Output), release.Button).Release(),
			WaitDto wait => Macros.WaitFor(TimeSpan.FromMilliseconds(wait.DurationMs)),
			PressKeyDto key => Macros.PressKey(key.Key),
			ReleaseKeyDto key => Macros.ReleaseKey(key.Key),
			PressMouseButtonDto mouse => Macros.PressMouseButton(mouse.Button),
			ReleaseMouseButtonDto mouse => Macros.ReleaseMouseButton(mouse.Button),
			MoveMouseDto move => Macros.MoveMouse(move.Dx, move.Dy),
			MoveMouseToDto move => Macros.MoveMouseTo(move.X, move.Y),
			ScrollDto scroll => Macros.Scroll(scroll.Direction, scroll.Amount ?? 1, scroll.Unit ?? MouseScrollUnit.Notch),
			ActivateLayerDto activate => Macros.ActivateLayer(activate.Layer),
			DeactivateLayerDto deactivate => Macros.DeactivateLayer(deactivate.Layer),
			CycleLayersActionDto cycle => Macros.CycleLayers(LayerList(cycle.Layers).AsSpan()),
			CustomActionDto custom => (IMacroAction)ToCustom(custom),
			PressCustomDto press => ExtensionTarget(press.Target).Press(),
			ReleaseCustomDto release => ExtensionTarget(release.Target).Release(),
			_ => throw Unknown(action),
		};

		// People read this, so it doesn't name the class. Whoever debugs it has the value.
		private static NotSupportedException Unknown(object value) =>
			new("This version of SharpSticks doesn't know a part of this.") { Data = { ["value"] = value.GetType().FullName } };
	}
}
