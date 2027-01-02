using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace SharpSticks.Profiles;

/// <summary>The setup of a script, as it would be passed to the runtime.</summary>
public sealed record ProfileExportSource
{
	public required string Name { get; init; }
	public ImmutableArray<IConfigurableRoute> Routes { get; init; } = [];
	public ImmutableArray<Layer> Layers { get; init; } = [];

	/// <summary>What outputs with values of their own show.</summary>
	public ImmutableArray<OutputRules> Outputs { get; init; } = [];

	/// <summary>What the setup sends and also reads again on purpose.</summary>
	public ImmutableArray<ReadBackControl> ReadBack { get; init; } = [];

	/// <summary>Where axes stay while the setup is paused.</summary>
	public ImmutableArray<PausedAxisOutput> WhilePaused { get; init; } = [];

	/// <summary>The output axes that are smoothed.</summary>
	public ImmutableArray<SmoothedAxisOutput> SmoothedOutputs { get; init; } = [];

	/// <summary>Settings that are set once for the whole setup.</summary>
	public ImmutableArray<SharedSettings> Defaults { get; init; } = [];

	/// <summary>A profile always has those of the PC. Here they only count for what a layer makes of them.</summary>
	public SettingsOfThisPc? DefaultsOfThisPc { get; init; }
	/// <summary>Where output axes are until a route moves them.</summary>
	public ImmutableArray<StartAxisOutput> AtStart { get; init; } = [];

	/// <summary>What runs for as long as the setup does.</summary>
	public ImmutableArray<IProfileCompanion> Companions { get; init; } = [];

	/// <summary>Only its actions count.</summary>
	public Layer? MainLayer { get; init; }

	/// <summary>The layer that the setup starts in. Null for the main one.</summary>
	public LayerReference? StartLayer { get; init; }

	/// <summary>Set for a setup that starts in the layer it was in when it ended. Nothing is read from it.</summary>
	public ILastLayer? LastLayer { get; init; }

	/// <summary>What pauses the setup for as long as it is on.</summary>
	public IButtonSource? PauseWhilePressed { get; init; }

	/// <summary>File name of the script. A path is cut off, because it can contain the user's name.</summary>
	public string? Script { get; init; }

	public string? Library { get; init; }
	public DateTimeOffset? ExportedAt { get; init; }

	/// <summary>What the script does beside its routes, such as serving an overlay.</summary>
	public ImmutableArray<OriginNoteDto> Notes { get; init; } = [];

	/// <summary>Adds axes and button counts. The export also works without any connected device.</summary>
	public ImmutableArray<AvailableInputDevice> ConnectedInputs { get; init; } = [];

	public ImmutableArray<AvailableOutputDevice> ConnectedOutputs { get; init; } = [];

	/// <summary>The script's own types that a profile can store. Any other becomes a placeholder.</summary>
	public CustomKinds? CustomTypes { get; init; }
}

public sealed record ExportedProfile
{
	public required ProfileDocument Document { get; init; }

	/// <summary>What <see cref="ProfileValidator"/> says about it, including every placeholder.</summary>
	public required ImmutableArray<ProfileProblem> Problems { get; init; }

	/// <summary>Whether the profile can run as it is.</summary>
	public bool IsComplete => !Problems.Any(static problem => problem.Severity == ProblemSeverity.Error);
}

/// <summary>
/// Writes the setup of a script as a profile. Opens no device. What a profile can't express
/// becomes a placeholder at its position, so nothing is left out silently.
/// </summary>
public static partial class ProfileExporter
{
	public const string Unsupported = "type.unknown";
	public const string CustomModifier = "modifier.no-config";

	/// <summary>The type can be stored, but not with the settings this object has.</summary>
	public const string NotWritten = "type.not-written";

	public static ExportedProfile Export(ProfileExportSource source)
	{
		var exporter = new Exporter(source, new(), new());
		var document = exporter.Run();
		if (exporter.Neutral.Count > 0 || exporter.Ends.Count > 0)
		{
			// How a route reads an axis depends on where that rests, and any other route can be the one that says it.
			document = new Exporter(source, exporter.Neutral, exporter.Ends).Run();
		}

		return new()
		{
			Document = document,
			Problems = ProfileValidator.Validate(LoadedProfile.FromDocument(document), source.CustomTypes),
		};
	}

	/// <summary>One route of the profile: a single runtime route, or several that belong together.</summary>
	private sealed record Unit(string Layer, IRoute Route, ImmutableArray<AxisZoneRoute> Zones)
	{
		public string Id { get; set; } = string.Empty;
		public ImmutableArray<RouteReference>? Replaces { get; init; }
	}

	private sealed partial class Exporter(ProfileExportSource source, Dictionary<(int DeviceId, Axis Axis), double> neutral, Dictionary<(int DeviceId, Axis Axis), AxisEnds> ends)
	{
		private readonly HashSet<string> _Ids = new(ProfileIds.Comparer) { LayerDto.MainId };
		private readonly Dictionary<string, string> _LayerIds = new(ProfileIds.Comparer) { [LayerDto.MainId] = LayerDto.MainId };
		private readonly SortedDictionary<int, (string Alias, DeviceDto Dto, DeclaredDeviceNames? Names)> _Devices = [];
		private readonly SortedDictionary<uint, (string Id, DeclaredDeviceNames? Names)> _Outputs = [];
		private readonly HashSet<string> _DeviceAliases = new(ProfileIds.Comparer);
		private readonly HashSet<string> _OutputIds = new(ProfileIds.Comparer);
		private readonly HashSet<OutputAxisBinding> _UsedOutputAxes = [];
		private readonly HashSet<OutputButtonBinding> _UsedOutputButtons = [];

		private readonly Dictionary<IAxisModifier, ModifierUse> _ModifierUses = new(ReferenceEqualityComparer.Instance);
		private readonly Dictionary<IAxisModifier, string> _CurveIds = new(ReferenceEqualityComparer.Instance);
		private readonly ImmutableSortedDictionary<string, ModifierDto>.Builder _Curves =
			ImmutableSortedDictionary.CreateBuilder<string, ModifierDto>();

		private readonly ImmutableDictionary<int, AvailableInputDevice> _Connected = ByDeclaredId(source.ConnectedInputs);

		public ProfileDocument Run()
		{
			foreach (var layer in source.Layers)
			{
				_LayerIds.TryAdd(layer.Name, UniqueId(Slug(layer.Name, "layer"), _Ids));
			}

			var controls = new List<IConfigurableRoute>();
			var units = new List<Unit>();
			CollectUnits(controls, units);

			foreach (var unit in units)
			{
				CountModifiers(unit);
			}

			AssignCurveIds();

			// Before anything is written, because a layer or another route can name any of them.
			foreach (var unit in units)
			{
				unit.Id = UniqueId("r-" + Hash(Key(unit)), _Ids);
			}

			// Only a state can be used several times, so a mode that has the same expression as a route uses that one.
			foreach (var unit in units)
			{
				IButtonSource? used = unit.Route switch
				{
					ButtonToTargetRoute button => button.Source,
					ButtonMacroRoute macro => macro.Binding,
					_ => null,
				};
				if (used is not null && BuiltInSources.IsExpression(used))
				{
					ComputedId(used);
				}
			}

			ImmutableArray<LayerControlDto> layerControls = [..controls.Select(ToControl)];
			ImmutableArray<RouteDto> routes = [..units.Select(unit => ToRoute(unit) with { Replaces = ReplacedBy(unit) })];
			ImmutableArray<LayerDto> layers =
			[
				new()
				{
					Id = LayerDto.MainId,
					OnActivated = Actions(source.MainLayer?.OnActivated ?? []),
					OnDeactivated = Actions(source.MainLayer?.OnDeactivated ?? []),
				},
				..source.Layers.Select(ToLayer),
			];
			ImmutableArray<ReadBackDto> readBack = [..source.ReadBack.OrEmpty().Select(ToReadBack)];
			ImmutableArray<ValueOutputDto> valueOutputs = [..source.Outputs.OrEmpty().Select(ToValueOutput).OfType<ValueOutputDto>()];

			foreach (var paused in source.WhilePaused.OrEmpty())
			{
				_WhilePaused[Target(paused.Output)] = paused.Position;
			}

			foreach (var smoothed in source.SmoothedOutputs.OrEmpty())
			{
				_Smoothed[Target(smoothed.Output)] = smoothed.Smoothing;
			}

			ReadModesMore();
			var defaults = Defaults();
			foreach (var start in source.AtStart.OrEmpty())
			{
				Target(start.Output);
			}

			// Last, because everything above adds to them.
			return ReadDirectly(WithModesMore(new()
			{
				FormatVersion = ProfileDocument.CurrentFormatVersion,
				Id = "p-" + Hash(source.Name + "|" + ScriptName),
				Name = source.Name,
				Origin = new()
				{
					Script = ScriptName,
					ExportedAt = source.ExportedAt,
					Library = source.Library,
					Os = DeviceMatching.CurrentPlatform,
					Notes = Notes(),
				},
				Packages = _Packages.Count > 0 ? [.._Packages.Values] : null,
				Devices = _Devices.Values.ToImmutableSortedDictionary(static d => d.Alias, static d => d.Dto),
				Outputs = _Outputs.ToImmutableSortedDictionary(static o => o.Value.Id, o => ToOutput(o.Key, o.Value.Names)),
				Curves = _Curves.Count > 0 ? _Curves.ToImmutable() : null,
				Computed = _Computed.Count > 0 ? _Computed.ToImmutable() : null,
				Defaults = defaults,
				NamedSettings = _NamedSettings.Count > 0 ? _NamedSettings.ToImmutable() : null,
				Layers = layers,
				LayerControls = layerControls.Length > 0 ? layerControls : null,
				Routes = routes,
				ValueOutputs = valueOutputs.Length > 0 ? valueOutputs : null,
				ReadBack = readBack.Length > 0 ? readBack : null,
			}));
		}

		private ReadBackDto ToReadBack(ReadBackControl control) => control switch
		{
			Key key => new ReadBackKeyDto { Key = key },
			OutputMouseButton button => new ReadBackMouseButtonDto { Button = button },
			MouseAxis axis => new ReadBackMouseAxisDto { Axis = axis },
			OutputButtonBinding button => new ReadBackOutputButtonDto { Output = Output(button), Button = button.ButtonNumber },
			OutputHatBinding hat => new ReadBackOutputHatDto { Output = Output(hat), Hat = hat.HatNumber, Direction = hat.Direction },
			OutputAxisBinding axis when Target(axis) is var target => new ReadBackOutputAxisDto { Output = target.Output, Axis = target.Axis },
			OutsideState state => new ReadBackOutsideDto { State = state.Name },
			_ => throw new InvalidOperationException("An entry of ReadBack is empty."),
		};

		// Both separators, because a Windows path can be looked at on Linux.
		private string? ScriptName => source.Script?[(source.Script.LastIndexOfAny(['/', '\\']) + 1)..];

		// ---- Routes -----------------------------------------------------------------------------

		private void CollectUnits(List<IConfigurableRoute> controls, List<Unit> units)
		{
			// The runtime also ignores a route that is listed twice in one layer.
			var seen = new HashSet<(string, IRoute)>();
			var unitOf = new Dictionary<(string, IRoute), Unit>();
			// A whole device that is routed at once becomes the routes that it makes.
			foreach (var configured in RoutingEverything.Settle(source.Routes))
			{
				var (route, layer, replaces) = configured is LayeredRoute layered
					? (layered.Route, LayerId(layered.Layer), layered.Replaces)
					: (configured, LayerDto.MainId, null);
				if (route is LayerCycleRoute or LayerHoldRoute or LayerBackRoute)
				{
					controls.Add(route);
					continue;
				}

				var all = Expand(route).ToArray();
				var parts = all.Where(part => seen.Add((layer, part))).ToArray();

				// The zones of one axis that were written together stay together.
				var zones = parts.OfType<AxisZoneRoute>().ToLookup(static zone => zone.Source);
				foreach (var axis in zones)
				{
					ImmutableArray<AxisZoneRoute> axisZones = [..axis];
					Add(new(layer, axisZones[0], axisZones) { Replaces = replaces }, axisZones);
				}

				foreach (var part in parts.Where(static part => part is not AxisZoneRoute))
				{
					Add(new(layer, part, []) { Replaces = replaces }, [part]);
				}

				// One that is listed twice can be named by both.
				_Named.Add(new(configured, layer, [..all.Select(part => unitOf[(layer, part)]).Distinct(ReferenceEqualityComparer.Instance).Cast<Unit>()]));
			}

			void Add(Unit unit, IEnumerable<IRoute> parts)
			{
				units.Add(unit);
				foreach (var part in parts)
				{
					unitOf.Add((unit.Layer, part), unit);
				}
			}
		}

		private static IEnumerable<IRoute> Expand(IRoute route) => route switch
		{
			// Their two outputs belong together, so a profile has them as one route too.
			FineAxisRoute or AbsoluteRelativeAxisRoute or SplitAxisRoute or AxisStepsRoute => [route],
			ICombinedRoute combined => combined.GetRoutes().SelectMany(Expand),
			_ => [route],
		};

		private RouteDto ToRoute(Unit unit)
		{
			var layer = unit.Layer;
			var id = unit.Id;
			switch (unit.Route)
			{
				case ButtonToTargetRoute button:
					return new ButtonRouteDto { Id = id, Layer = layer, Source = Source(button.Source), Target = Target(button.Target) };
				case AxisZoneRoute zone:
					return new ZonesRouteDto
					{
						Id = id, Layer = layer, Source = Source(zone.Source),
						Zones = [..unit.Zones.Select(part => WithEntry(ToZone(part, id), part))],
					};
				case AxisRoute { Modifier: MergeAxesModifier merged } axis:
					return new MergedAxisRouteDto
					{
						Id = id, Layer = layer,
						First = new()
						{
							Source = Source(axis.Source),
							Scale = Unless(axis.Scale, RouteAxisOptions.DefaultScale),
							Offset = Unless(axis.Offset, 0),
							Modifier = Modifier(merged.FirstModifier),
						},
						Second = new()
						{
							Source = Source(merged.Second),
							Scale = Unless(merged.SecondScale, RouteAxisOptions.DefaultScale),
							Offset = Unless(merged.SecondOffset, 0),
							Modifier = Modifier(merged.SecondModifier),
						},
						Target = Target(axis.OutputBinding),
						Mode = Unless(merged.Mode, MergeMode.Sum),
						Modifier = Modifier(merged.OutputModifier),
					};
				case AxisRoute axis:
					return new AxisRouteDto
					{
						Id = id, Layer = layer, Source = Source(axis.Source), Target = Target(axis.OutputBinding),
						Scale = Unless(axis.Scale, RouteAxisOptions.DefaultScale),
						Offset = Unless(axis.Offset, 0),
						Modifier = Modifier(axis.Modifier),
					};
				case AxisToMouseRoute { Movement.Kind: MovementKind.Relative } mouse:
					return new AxisToMouseRouteDto
					{
						Id = id, Layer = layer, Source = Source(mouse.Source), Direction = mouse.Direction,
						Sensitivity = mouse.Sensitivity, Modifier = Modifier(mouse.Modifier),
					};
				case AxisToScrollRoute scroll:
					return new AxisToScrollRouteDto
					{
						Id = id, Layer = layer, Source = Source(scroll.Source), Axis = scroll.Axis,
						Unit = Unless(scroll.Unit, MouseScrollUnit.Notch), Sensitivity = scroll.Sensitivity,
						Modifier = Modifier(scroll.Modifier),
					};
				case ButtonMacroRoute macro:
					return WithMore(new()
					{
						Id = id, Layer = layer, Name = macro.Name, Source = Source(macro.Binding),
						OnPress = Actions(macro.OnPress), OnRelease = Actions(macro.OnRelease),
						Reentry = Unless(macro.Reentry, ButtonMacroRoute.DefaultReentry),
					}, macro);
				case FineAxisRoute fine:
					return ToFineAxis(fine, id, layer);
				case AbsoluteRelativeAxisRoute relative:
					return ToAbsoluteRelative(relative, id, layer);
				case SplitAxisRoute split:
					return ToSplit(split, id, layer);
				default:
					return ToSteps(unit.Route, id, layer) ?? (RouteDto)new UnsupportedRouteDto
					{
						Id = id, Layer = layer, Description = Describe(unit.Route), Reason = Unsupported,
					};
			}
		}

		private ZoneDto ToZone(AxisZoneRoute zone, string routeId) => new()
		{
			Id = UniqueId("z-" + Hash($"{routeId}|{Key(zone.Target)}"), _Ids),
			Min = zone.Min,
			Max = zone.Max,
			Target = Target(zone.Target),
			IncludeMax = Unless(zone.IncludeMax, true),
			Inverted = Unless(zone.Inverted, false),
			Mode = Unless(zone.Mode, AxisZoneTriggerMode.Hold),
			// Without pulses the duration has no effect.
			PulseMs = zone.Mode == AxisZoneTriggerMode.Pulse ? zone.PulseDuration?.TotalMilliseconds : null,
			Settings = ChosenSettings(zone.Settings),
		};

		private FineAxisRouteDto ToFineAxis(FineAxisRoute route, string id, string layer)
		{
			var o = route.Options;
			var defaults = new FineAxisOptions { CoarseAxis = o.CoarseAxis, FineAxis = o.FineAxis, FineAxisScale = o.FineAxisScale };
			var sign = o.Invert ? -1 : 1;
			return new()
			{
				Id = id, Layer = layer, Source = Source(route.Binding), Coarse = Target(o.CoarseAxis), Fine = Target(o.FineAxis),
				FineScale = o.FineAxisScale,
				SwitchAxes = Modifiers(o.SwitchAxes) is { Length: > 0 } switchAxes ? switchAxes : null,
				SwitchThreshold = Unless(o.SwitchThreshold, defaults.SwitchThreshold),
				Overflow = Unless(o.Overflow, defaults.Overflow),
				FineDeadzone = Unless(o.FineDeadzone, defaults.FineDeadzone),
				Hysteresis = Unless(o.Hysteresis, defaults.Hysteresis),
				Scale = Unless(sign * o.Scale, defaults.Scale),
				Offset = Unless(sign * o.Offset, defaults.Offset),
				Modifier = Modifier(o.Modifier),
			};
		}

		private SplitAxisRouteDto ToSplit(SplitAxisRoute route, string id, string layer)
		{
			var o = route.Options;
			return new()
			{
				Id = id, Layer = layer, Source = Source(route.Binding), Lower = Half(o.Lower), Upper = Half(o.Upper),
				SplitAt = o.SplitAt,
				Gap = Unless(o.Gap, 0),
				Travel = Unless(o.Travel, SplitTravel.Whole),
			};

			SplitHalfDto Half(SplitHalfOptions? half) => half is null ? new() : new()
			{
				Target = Target(half.OutputBinding), Invert = Unless(half.Invert, false), Modifier = Modifier(half.Modifier),
			};
		}

		private AbsoluteRelativeRouteDto ToAbsoluteRelative(AbsoluteRelativeAxisRoute route, string id, string layer)
		{
			var o = route.Options;
			var d = new AbsoluteRelativeAxisOptions { IncreaseAxis = o.IncreaseAxis, DecreaseAxis = o.DecreaseAxis };
			return new()
			{
				Id = id, Layer = layer, Source = Source(route.Binding),
				Increase = Target(o.IncreaseAxis), Decrease = Target(o.DecreaseAxis),
				SourceInputMinimum = Unless(o.SourceInputMinimum, d.SourceInputMinimum),
				SourceInputMaximum = Unless(o.SourceInputMaximum, d.SourceInputMaximum),
				ResetWhileInputAtMinimum = Unless(o.ResetWhileInputAtMinimum, d.ResetWhileInputAtMinimum),
				ResumeDelayAfterMinimumMs = Unless(o.ResumeDelayAfterMinimum, d.ResumeDelayAfterMinimum),
				IncreaseRestPosition = Unless(o.IncreaseRestPosition, d.IncreaseRestPosition),
				DecreaseRestPosition = Unless(o.DecreaseRestPosition, d.DecreaseRestPosition),
				Minimum = Unless(o.Minimum, d.Minimum),
				Maximum = Unless(o.Maximum, d.Maximum),
				InitialValue = Unless(o.InitialValue, d.InitialValue),
				Gain = Unless(o.Gain, d.Gain),
				TargetVelocityFeedForward = Unless(o.TargetVelocityFeedForward, d.TargetVelocityFeedForward),
				TargetVelocitySmoothingMs = Unless(o.TargetVelocitySmoothingTimeConstant, d.TargetVelocitySmoothingTimeConstant),
				TargetVelocityDeadband = Unless(o.TargetVelocityDeadband, d.TargetVelocityDeadband),
				TargetPositionSmoothingMs = Unless(o.TargetPositionSmoothingTimeConstant, d.TargetPositionSmoothingTimeConstant),
				SuppressOpposingPulseUntilSourceReverses =
					Unless(o.SuppressOpposingPulseUntilSourceReverses, d.SuppressOpposingPulseUntilSourceReverses),
				DirectionReversalBoostMs = Unless(o.DirectionReversalBoostTime, d.DirectionReversalBoostTime),
				IncreaseResponseDeadzone = Unless(o.IncreaseResponseDeadzone, d.IncreaseResponseDeadzone),
				DecreaseResponseDeadzone = Unless(o.DecreaseResponseDeadzone, d.DecreaseResponseDeadzone),
				IncreaseResponseExponent = Unless(o.IncreaseResponseExponent, d.IncreaseResponseExponent),
				DecreaseResponseExponent = Unless(o.DecreaseResponseExponent, d.DecreaseResponseExponent),
				IncreaseResponseMs = Unless(o.IncreaseResponseTimeConstant, d.IncreaseResponseTimeConstant),
				DecreaseResponseMs = Unless(o.DecreaseResponseTimeConstant, d.DecreaseResponseTimeConstant),
				MaxOutput = Unless(o.MaxOutput, d.MaxOutput),
				MinOutput = Unless(o.MinOutput, d.MinOutput),
				ErrorTolerance = Unless(o.ErrorTolerance, d.ErrorTolerance),
				IncreaseEdgeHoldMs = Unless(o.IncreaseEdgeHoldTime, d.IncreaseEdgeHoldTime),
				DecreaseEdgeHoldMs = Unless(o.DecreaseEdgeHoldTime, d.DecreaseEdgeHoldTime),
				OutputRiseMs = Unless(o.OutputRiseTime, d.OutputRiseTime),
				OutputFallMs = Unless(o.OutputFallTime, d.OutputFallTime),
				IncreaseTimeToFullMs = Unless(o.IncreaseTimeToFull, d.IncreaseTimeToFull),
				DecreaseTimeToFullMs = Unless(o.DecreaseTimeToFull, d.DecreaseTimeToFull),
			};
		}

		// ---- Layers -----------------------------------------------------------------------------

		// An unknown name can't run in the script either. The validator reports it by this id.
		private string LayerId(LayerReference layer) =>
			_LayerIds.TryGetValue(layer.LayerName, out var id) ? id : Slug(layer.LayerName, "layer");

		private LayerDto ToLayer(Layer layer) => WithMore(new()
		{
			Id = LayerId(layer),
			Name = layer.Name,
			Base = layer.BaseLayer is { } baseLayer && !ProfileIds.IsMain(baseLayer.LayerName) ? LayerId(baseLayer) : null,
			HideSameSource = Unless(layer.HideSameSource, true),
			HideSameTarget = Unless(layer.HideSameTarget, false),
			Blocks = layer.Blocks.IsDefaultOrEmpty ? null : [..layer.Blocks.SelectMany(block => ToBlocks(block, LayerId(layer)))],
			OnActivated = Actions(layer.OnActivated),
			OnDeactivated = Actions(layer.OnDeactivated),
			Defaults = DefaultsOf(layer),
		}, layer);

		private LayerControlDto ToControl(IConfigurableRoute control)
		{
			switch (control)
			{
				case LayerHoldRoute hold:
					var layer = LayerId(hold.Layer);
					return new HoldLayerDto
					{
						Id = UniqueId("lc-" + Hash($"hold|{Key(hold.Source)}|{layer}"), _Ids),
						Source = Condition(hold.Source), Layer = layer, Inverted = Unless(hold.Inverted, false),
					};
				case LayerCycleRoute cycle:
					return new CycleLayersDto
					{
						Id = UniqueId("lc-" + Hash($"cycle|{Key(cycle.Source)}"), _Ids),
						Source = Source(cycle.Source), Layers = [..cycle.Layers.OrEmpty().Select(LayerId)],
					};
				default:
					return ToPreviousLayer(control) ?? throw new ArgumentOutOfRangeException(nameof(control), control, null);
			}
		}

		// ---- Macros -----------------------------------------------------------------------------

		private ImmutableArray<MacroActionDto>? Actions(ImmutableArray<IMacroAction> actions) =>
			actions.IsDefaultOrEmpty ? null : [..actions.Select(ToAction)];

		private MacroActionDto ToAction(IMacroAction action) => action switch
		{
			Macros.PressAction press => new PressDto { Output = Output(press.Button), Button = press.Button.ButtonNumber },
			Macros.ReleaseAction release => new ReleaseDto { Output = Output(release.Button), Button = release.Button.ButtonNumber },
			Macros.WaitAction wait => new WaitDto { DurationMs = wait.Duration.TotalMilliseconds },
			Macros.KeyAction { Down: true } key => new PressKeyDto { Key = key.Key },
			Macros.KeyAction key => new ReleaseKeyDto { Key = key.Key },
			Macros.MouseButtonAction { Down: true } mouse => new PressMouseButtonDto { Button = mouse.Button },
			Macros.MouseButtonAction mouse => new ReleaseMouseButtonDto { Button = mouse.Button },
			Macros.MoveMouseAction move => new MoveMouseDto { Dx = move.Dx, Dy = move.Dy },
			Macros.MoveMouseToAction move => new MoveMouseToDto { X = move.X, Y = move.Y },
			Macros.ScrollAction scroll => new ScrollDto
			{
				Direction = Direction(scroll.Axis, scroll.Amount), Amount = Unless(Math.Abs(scroll.Amount), 1),
				Unit = Unless(scroll.Unit, MouseScrollUnit.Notch),
			},
			Macros.ActivateLayerAction activate => new ActivateLayerDto { Layer = LayerId(activate.Layer) },
			Macros.DeactivateLayerAction deactivate => new DeactivateLayerDto { Layer = LayerId(deactivate.Layer) },
			Macros.CycleLayersAction cycle => new CycleLayersActionDto { Layers = [..cycle.Layers.OrEmpty().Select(LayerId)] },
			Macros.TargetAction press => ToHatStep(press) ?? OutputStep(press),
			_ => ToMacroStep(action) ?? ToModeStep(action) ?? CustomAction(action),
		};

		private static ScrollDirection Direction(ScrollAxis axis, int amount) => (axis, amount < 0) switch
		{
			(ScrollAxis.Vertical, false) => ScrollDirection.Up,
			(ScrollAxis.Vertical, true) => ScrollDirection.Down,
			(_, false) => ScrollDirection.Right,
			(_, true) => ScrollDirection.Left,
		};

		// ---- Sources and targets ----------------------------------------------------------------

		private AxisSourceDto Source(INumberSource axisSource) => axisSource switch
		{
			AxisBinding axis => DeviceAxis(axis),
			MouseAxisBinding mouse => new MouseAxisSourceDto
			{
				Axis = mouse.Axis, Mode = Unless(mouse.Mode, MouseAxisMode.VirtualStick), CountsPerUnit = mouse.CountsPerUnit,
				Invert = Unless(mouse.Invert, false), Recenter = mouse.Recenter is { } recenter ? Source(recenter) : null,
			},
			IComputedAxisSource or IComputedValueSource => ComputedAxis(axisSource),
			ComputedAxisBinding computed => ComputedAxis(computed.Source, computed.Invert, computed.Deadzone),
			_ => new UnsupportedAxisSourceDto { Description = Describe(axisSource), Reason = Unsupported },
		};

		private ButtonSourceDto Source(IButtonSource buttonSource) => ToPress(buttonSource) ?? buttonSource switch
		{
			ButtonBinding button => new DeviceButtonSourceDto { Device = Device(button.DeviceId).Alias, Button = button.ButtonNumber },
			HatBinding hat => new HatSourceDto { Device = Device(hat.DeviceId).Alias, Hat = hat.HatNumber, Direction = hat.Direction },
			KeyBinding key => new KeySourceDto { Key = key.Key },
			MouseButtonBinding mouse => new MouseButtonSourceDto { Button = mouse.Button },
			ProcessCondition process => new ProcessSourceDto { Program = process.ProcessName, Condition = process.Kind },
			IComputedButtonSource or AxisZoneState or ToggleState or InvertedButton or CombinedState or ComparedState or RangeState or LayerState => ComputedButton(buttonSource),
			_ => new UnsupportedButtonSourceDto { Description = Describe(buttonSource), Reason = Unsupported },
		};

		private AxisTargetDto Target(OutputAxisBinding target)
		{
			_UsedOutputAxes.Add(target);
			return new() { Output = Output(target.OutputDeviceId), Axis = target.Axis };
		}

		private ButtonTargetDto Target(ButtonTarget target) => ToOutputHat(target) ?? ToMouseMove(target) ?? target switch
		{
			OutputButtonBinding button => new OutputButtonTargetDto { Output = Output(button), Button = button.ButtonNumber },
			KeyTarget key => new KeyTargetDto { Key = key.Key },
			MouseButtonTarget mouse => new MouseButtonTargetDto { Button = mouse.Button },
			ScrollTarget scroll => new ScrollTargetDto
			{
				Direction = Direction(scroll.Axis, scroll.Amount), Amount = Unless(Math.Abs(scroll.Amount), 1),
				Unit = Unless(scroll.Unit, MouseScrollUnit.Notch),
			},
			_ => CustomOutput(target),
		};

		// ---- Modifiers --------------------------------------------------------------------------

		private sealed class ModifierUse
		{
			public int Count { get; set; }

			/// <summary>Where it is used first. The id is made from it.</summary>
			public required string Key { get; init; }

			public List<string> Labels { get; } = [];
			public required string Role { get; init; }
		}

		private void CountModifiers(Unit unit)
		{
			var key = Key(unit);
			switch (unit.Route)
			{
				case AxisRoute { Modifier: MergeAxesModifier merged } axis:
					Count(merged.FirstModifier, key + "|first", Label(axis.Source), "");
					Count(merged.SecondModifier, key + "|second", Label(merged.Second), "");
					Count(merged.OutputModifier, key + "|output", Label(axis.Source), " merged");
					break;
				case AxisRoute axis:
					Count(axis.Modifier, key, Label(axis.Source), "");
					break;
				case AxisToMouseRoute mouse:
					Count(mouse.Modifier, key, Label(mouse.Source), "");
					break;
				case AxisToScrollRoute scroll:
					Count(scroll.Modifier, key, Label(scroll.Source), "");
					break;
				case FineAxisRoute fine:
					Count(fine.Options.Modifier, key, Label(fine.Binding), "");
					CountAll(fine.Options.SwitchAxes, key + "|switch", Label(fine.Binding), " switch");
					break;
				case SplitAxisRoute split:
					Count(split.Options.Lower?.Modifier, key + "|lower", Label(split.Binding), " lower");
					Count(split.Options.Upper?.Modifier, key + "|upper", Label(split.Binding), " upper");
					break;
			}
		}

		private void Count(IAxisModifier? modifier, string key, string label, string role)
		{
			if (modifier is null)
			{
				return;
			}

			if (!_ModifierUses.TryGetValue(modifier, out var use))
			{
				use = new() { Key = key, Role = role };
				_ModifierUses.Add(modifier, use);
			}

			use.Count++;
			if (!use.Labels.Contains(label))
			{
				use.Labels.Add(label);
			}

			if (use.Count > 1)
			{
				// Its parts are written once, inside the shared entry. They only get another name.
				AddLabel(modifier, label);
				return;
			}

			switch (modifier)
			{
				case BlendedAxisCurve blended:
					Count(blended.NormalCurve, key + "|normal", label, role + " normal");
					Count(blended.PrecisionCurve, key + "|precision", label, role + " precision");
					Count(blended.BlendFactorCurve, key + "|factorCurve", label, role + " blend");
					CountAll(blended.ModifierAxes, key + "|factor", label, role + " lever");
					break;
				case WhenButtonPressedAxisModifier whenPressed:
					Count(whenPressed.WhenPressed, key + "|pressed", label, role + " pressed");
					Count(whenPressed.WhenNotPressed, key + "|notPressed", label, role + " released");
					break;
				case AxisBindingWithModifier axisValue:
					Count(axisValue.Modifier, key + "|value", label, role);
					break;
				case ModifierChain chain:
					CountAll(chain.Steps, key + "|step", label, role + " step");
					break;
				default:
					CountAll(CustomParts(modifier), key + "|custom", label, role + " part");
					break;
			}
		}

		private void CountAll(ImmutableArray<IAxisModifier> modifiers, string key, string label, string role)
		{
			for (var index = 0; index < modifiers.OrEmpty().Length; index++)
			{
				Count(modifiers[index], $"{key}{index}", label, role);
			}
		}

		private void AddLabel(IAxisModifier? modifier, string label)
		{
			foreach (var part in Parts(modifier))
			{
				if (_ModifierUses.TryGetValue(part, out var use) && !use.Labels.Contains(label))
				{
					use.Labels.Add(label);
				}

				AddLabel(part, label);
			}
		}

		private IEnumerable<IAxisModifier> Parts(IAxisModifier? modifier)
		{
			IEnumerable<IAxisModifier?> parts = modifier switch
			{
				BlendedAxisCurve blended =>
					[blended.NormalCurve, blended.PrecisionCurve, blended.BlendFactorCurve, ..blended.ModifierAxes.OrEmpty()],
				WhenButtonPressedAxisModifier whenPressed => [whenPressed.WhenPressed, whenPressed.WhenNotPressed],
				AxisBindingWithModifier axisValue => [axisValue.Modifier],
				ModifierChain chain => chain.Steps.OrEmpty(),
				null => [],
				_ => (IEnumerable<IAxisModifier?>)CustomParts(modifier),
			};
			return parts.OfType<IAxisModifier>();
		}

		private void AssignCurveIds()
		{
			var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var shared = _ModifierUses
				.Where(static use => use.Value.Count > 1 && use.Key is not (AxisBinding or AxisBindingWithModifier))
				.ToArray();
			foreach (var (modifier, use) in shared)
			{
				_CurveIds.Add(modifier, UniqueId("c-" + Hash(use.Key), _Ids));
			}

			foreach (var (modifier, use) in shared)
			{
				_Curves.Add(_CurveIds[modifier], Definition(modifier) with { Name = CurveName(use, names), AutoName = true });
			}
		}

		// The variable's name is gone at runtime, so a curve is called after the axes that use it.
		private static string CurveName(ModifierUse use, HashSet<string> names)
		{
			const int maxLabels = 4;
			var name = string.Join(", ", use.Labels.Take(maxLabels))
			           + (use.Labels.Count > maxLabels ? $" +{use.Labels.Count - maxLabels}" : "")
			           + use.Role;
			var unique = name;
			for (var number = 2; !names.Add(unique); number++)
			{
				unique = $"{name} {number}";
			}

			return unique;
		}

		private ImmutableArray<ModifierDto> Modifiers(ImmutableArray<IAxisModifier> modifiers) =>
			[..modifiers.OrEmpty().Select(modifier => Modifier(modifier))];

		[return: NotNullIfNotNull(nameof(modifier))]
		private ModifierDto? Modifier(IAxisModifier? modifier) =>
			modifier is null ? null
			: _CurveIds.TryGetValue(modifier, out var id) ? new CurveReferenceDto { Curve = id }
			: Definition(modifier);

		private ModifierDto Definition(IAxisModifier modifier)
		{
			switch (modifier)
			{
				case AxisCurve curve:
					var linear = new AxisCurve();
					return new CurveDto
					{
						Max = Unless(curve.Max, linear.Max), Exponent = Unless(curve.Exponent, linear.Exponent),
						LinearShare = Unless(curve.LinearShare, linear.LinearShare),
						Saturation = Unless(curve.Saturation, linear.Saturation),
					};
				case BlendedAxisCurve blended:
					var defaults = new BlendedAxisCurve
					{
						NormalCurve = blended.NormalCurve, PrecisionCurve = blended.PrecisionCurve, ModifierAxes = [],
					};
					return new BlendedCurveDto
					{
						Normal = Modifier(blended.NormalCurve), Precision = Modifier(blended.PrecisionCurve),
						Factors = Modifiers(blended.ModifierAxes), FactorCurve = Modifier(blended.BlendFactorCurve),
						FactorLow = Unless(blended.FactorLow, defaults.FactorLow),
						FactorHigh = Unless(blended.FactorHigh, defaults.FactorHigh),
						Stateful = Unless(blended.Stateful, defaults.Stateful),
						RestThreshold = Unless(blended.RestThreshold, defaults.RestThreshold),
						OffsetDecayMs = Unless(blended.OffsetDecayTime, defaults.OffsetDecayTime),
						OffsetFadeStart = Unless(blended.OffsetFadeStart, defaults.OffsetFadeStart),
						OffsetFadeEnd = Unless(blended.OffsetFadeEnd, defaults.OffsetFadeEnd),
						LeverSmoothingMs = Unless(blended.LeverSmoothingTimeConstant, defaults.LeverSmoothingTimeConstant),
					};
				case Smoothing smoothing:
					return SmoothingDto.Of(smoothing);
				case WhenButtonPressedAxisModifier whenPressed:
					return new WhenPressedDto
					{
						Buttons = [..whenPressed.Buttons.OrEmpty().Select(Source)],
						Pressed = Modifier(whenPressed.WhenPressed), NotPressed = Modifier(whenPressed.WhenNotPressed),
						Stateful = Unless(whenPressed.Stateful, WhenButtonPressedStateful.None),
					};
				case AxisBinding axis:
					return new AxisValueDto { Source = Source((IAxisSource)axis) };
				case AxisBindingWithModifier axis:
					return new AxisValueDto { Source = Source(axis.SourceAxis), Modifier = Modifier(axis.Modifier) };
				case ModifierChain chain:
					// As it is built: the steps of a chain inside a chain are steps of the outer one. A shared one is an entry of its own.
					return ModifierChainDto.Of([..Modifiers(chain.Steps).SelectMany(static step => step is ModifierChainDto inner ? inner.Steps : [step])]) ?? new CurveDto();
				default:
					return ToPoints(modifier) ?? ToAxisModifier(modifier) ?? CustomDefinition(modifier);
			}
		}

		// ---- Devices ----------------------------------------------------------------------------

		private (string Alias, DeviceDto Dto, DeclaredDeviceNames? Names) Device(int deviceId)
		{
			if (_Devices.TryGetValue(deviceId, out var known))
			{
				return known;
			}

			var names = DeclaredControlNames.FindInput(deviceId);
			InputDeviceIdentity? identity = DeclaredInputDevices.TryGet(deviceId, out var declared) ? declared.Identity : null;
			AvailableInputDevice? connected = _Connected.TryGetValue(deviceId, out var found) ? found : null;
			identity ??= connected is { } device ? IdentityOf(device) : null;

			var name = names?.Name ?? identity?.ProductName ?? $"Device {deviceId}";
			var created = (UniqueId(Alias(name, "device"), _DeviceAliases), new DeviceDto
			{
				Name = name,
				Identities = identity is { } hardware && DeviceMatching.CurrentPlatform is { } platform
					? ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(platform, new()
					{
						ProductName = hardware.ProductName,
						ProductGuid = hardware.ProductGuid == Guid.Empty ? null : hardware.ProductGuid,
						InstanceGuid = hardware.InstanceGuid == Guid.Empty ? null : hardware.InstanceGuid,
						Axes = connected?.Axes,
						ButtonCount = (int?)connected?.ButtonCount,
						HatCount = (int?)connected?.HatCount,
					})
					: null,
				Axes = AxesOf(deviceId, names),
				Buttons = names is { Buttons.Length: > 0 }
					? names.Buttons.ToImmutableSortedDictionary(static b => Text(b.Button), static b => new NamedControlDto { Name = b.Name })
					: null,
			}, names);
			_Devices.Add(deviceId, created);
			return created;
		}

		private string Output(OutputButtonBinding button)
		{
			_UsedOutputButtons.Add(button);
			return Output(button.OutputDeviceId);
		}

		private string Output(uint deviceId)
		{
			if (!_Outputs.TryGetValue(deviceId, out var output))
			{
				var names = DeclaredControlNames.FindOutput(deviceId);
				output = (UniqueId(OutputId(deviceId, names), _OutputIds), names);
				_Outputs.Add(deviceId, output);
			}

			return output.Id;
		}

		private static string OutputId(uint deviceId, DeclaredDeviceNames? names) => Alias(names?.Name ?? $"Output{deviceId}", "output");

		/// <summary>Where axes stay while the setup is paused.</summary>
		private readonly Dictionary<AxisTargetDto, BlockedAxisOutput> _WhilePaused = [];

		private ImmutableSortedDictionary<string, PausedAxisDto>? WhilePausedOf(string output) =>
			_WhilePaused.Where(paused => paused.Key.Output == output).ToImmutableSortedDictionary(static paused => AxisKey(paused.Key.Axis), static paused =>
			{
				var (behavior, value) = ToPosition(paused.Value);
				return new PausedAxisDto { Output = behavior ?? BlockedAxisBehavior.Center, Value = value };
			}) is { IsEmpty: false } all ? all : null;

		/// <summary>Output axes that are smoothed.</summary>
		private readonly Dictionary<AxisTargetDto, Smoothing> _Smoothed = [];

		private ImmutableSortedDictionary<string, SmoothingDto>? SmoothedOf(string output) =>
			_Smoothed.Where(smoothed => smoothed.Key.Output == output).ToImmutableSortedDictionary(static smoothed => AxisKey(smoothed.Key.Axis), static smoothed => SmoothingDto.Of(smoothed.Value))
				is { IsEmpty: false } all ? all : null;

		private OutputDto ToOutput(uint deviceId, DeclaredDeviceNames? names)
		{
			// Declared and connected devices can have more than the routes use, never less.
			var axes = new SortedSet<Axis>(_UsedOutputAxes.Where(axis => axis.OutputDeviceId == deviceId).Select(static axis => axis.Axis));
			var buttons = _UsedOutputButtons.Where(button => button.OutputDeviceId == deviceId)
				.Select(static button => button.ButtonNumber).DefaultIfEmpty().Max();
			if (DeclaredOutputDevices.TryGet(deviceId, out var declared))
			{
				axes.UnionWith(declared.Axes.OrEmpty());
				buttons = Math.Max(buttons, (int)declared.ButtonCount);
			}

			foreach (var connected in source.ConnectedOutputs.OrEmpty().Where(device => device.DeviceId == deviceId))
			{
				axes.UnionWith(connected.Axes.OrEmpty());
				buttons = Math.Max(buttons, (int)connected.ButtonCount);
			}

			return WithAtStart(WithHats(new()
			{
				DeviceId = deviceId,
				Name = names?.Name,
				Axes = [..axes],
				ButtonCount = buttons,
				AxisNames = names is { Axes.Length: > 0 }
					? names.Axes.ToImmutableSortedDictionary(static a => AxisKey(a.Axis), static a => a.Name)
					: null,
				ButtonNames = names is { Buttons.Length: > 0 }
					? names.Buttons.ToImmutableSortedDictionary(static b => Text(b.Button), static b => b.Name)
					: null,
				WhilePaused = WhilePausedOf(_Outputs[deviceId].Id),
				Smoothed = SmoothedOf(_Outputs[deviceId].Id),
			}, deviceId));
		}

		// The connected devices with the ids the platform would give them when the script runs.
		private static ImmutableDictionary<int, AvailableInputDevice> ByDeclaredId(ImmutableArray<AvailableInputDevice> devices)
		{
			var connected = devices.OrEmpty();
			var ids = DeclaredInputDevices.AssignDeviceIds([..connected.Select(IdentityOf)]);
			return ids.Zip(connected).ToImmutableDictionary(static pair => pair.First, static pair => pair.Second);
		}

		private static InputDeviceIdentity IdentityOf(AvailableInputDevice device) => new()
		{
			ProductName = device.ProductName, ProductGuid = device.ProductGuid, InstanceGuid = device.InstanceGuid,
		};

		// ---- Ids and names ----------------------------------------------------------------------

		// What a route is about, without its settings: changing a curve or a deadzone in the script
		// must not give the route another id in the next export.
		private string Key(Unit unit) => unit.Layer + "|" + unit.Route switch
		{
			ButtonToTargetRoute button => $"button|{Key(button.Source)}|{Key(button.Target)}",
			AxisRoute { Modifier: MergeAxesModifier merged } axis =>
				$"merged|{Key(axis.Source)}|{Key(merged.Second)}|{Key(axis.OutputBinding)}",
			AxisRoute axis => $"axis|{Key(axis.Source)}|{Key(axis.OutputBinding)}",
			AxisZoneRoute zone => $"zones|{Key(zone.Source)}",
			AxisToMouseRoute mouse => $"mouse|{Key(mouse.Source)}|{mouse.Direction}",
			AxisToScrollRoute scroll => $"scroll|{Key(scroll.Source)}|{scroll.Axis}",
			ButtonMacroRoute macro => $"macro|{Key(macro.Binding)}",
			FineAxisRoute fine => $"fine|{Key(fine.Binding)}|{Key(fine.Options.CoarseAxis)}|{Key(fine.Options.FineAxis)}",
			AbsoluteRelativeAxisRoute relative =>
				$"relative|{Key(relative.Binding)}|{Key(relative.Options.IncreaseAxis)}|{Key(relative.Options.DecreaseAxis)}",
			SplitAxisRoute { Options: var options } split =>
				$"split|{Key(split.Binding)}|{(options.Lower is { } lower ? Key(lower.OutputBinding) : null)}|{(options.Upper is { } upper ? Key(upper.OutputBinding) : null)}",
			AxisStepsRoute { Options: var options } steps => $"steps|{Key(steps.Source)}|{(options.More is { } more ? Key(more) : null)}|{(options.Less is { } less ? Key(less) : null)}",
			_ => $"unsupported|{Describe(unit.Route)}",
		};

		private string Key(IAxisSource axisSource) => axisSource switch
		{
			AxisBinding axis => $"{Device(axis.DeviceId).Alias}.{axis.Axis}",
			MouseAxisBinding mouse => $"mouse.{mouse.Axis}",
			ComputedAxisBinding computed => Describe(computed.Source),
			_ => Describe(axisSource),
		};

		private string Key(IButtonSource buttonSource) => buttonSource switch
		{
			ButtonBinding button => $"{Device(button.DeviceId).Alias}.{button.ButtonNumber}",
			HatBinding hat => $"{Device(hat.DeviceId).Alias}.hat{hat.HatNumber}.{hat.Direction}",
			KeyBinding key => $"key.{key.Key.Code}",
			MouseButtonBinding mouse => $"mouse.{mouse.Button.Index}",
			ProcessCondition process => $"process.{process.ProcessName}.{process.Kind}",
			// The same button can have a route for each way to press it.
			PressState { While: { } condition } press => $"{Key(press.Button)}.{press.Kind}({Key(condition)})",
			PressState press => $"{Key(press.Button)}.{press.Kind}",
			_ => Describe(buttonSource),
		};

		private static string Key(ButtonTarget target) => target switch
		{
			OutputButtonBinding button => $"{button.OutputDeviceId}.{button.ButtonNumber}",
			OutputHatBinding hat => $"{hat.OutputDeviceId}.hat{hat.HatNumber}.{hat.Direction}",
			KeyTarget key => $"key.{key.Key.Code}",
			MouseButtonTarget mouse => $"mouse.{mouse.Button}",
			ScrollTarget scroll => $"scroll.{Direction(scroll.Axis, scroll.Amount)}",
			_ => Describe(target),
		};

		private static string Key(OutputAxisBinding target) => $"{target.OutputDeviceId}.{target.Axis}";

		private string Label(IAxisSource axisSource) => axisSource switch
		{
			AxisBinding axis => Device(axis.DeviceId).Names?.Axes.Where(name => name.Axis == axis.Axis)
				.Select(static name => name.Name).FirstOrDefault() ?? axis.Axis.ToStringFast(),
			MouseAxisBinding mouse => $"Mouse {mouse.Axis}",
			ComputedAxisBinding computed => Describe(computed.Source),
			_ => Describe(axisSource),
		};

		private static string Describe(object value) => value.GetType().Name;

		private static string AxisKey(Axis axis) => axis.ToStringFast().ToLowerInvariant();
		private static string Text(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);

		// Longer than needed for one profile, short enough to read in the file.
		private static string Hash(string text) =>
			Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 5));

		private const int MaxSlugLength = 48;

		/// <summary>Keeps a name that is already a valid id, so the file stays readable.</summary>
		private static string Slug(string name, string fallback)
		{
			var text = new StringBuilder();
			foreach (var c in name)
			{
				if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
				{
					text.Append(c);
				}
				else if (text.Length > 0 && text[^1] != '-')
				{
					text.Append('-');
				}
			}

			var slug = text.ToString().Trim('-');
			return slug.Length == 0 ? fallback : slug[..Math.Min(slug.Length, MaxSlugLength)];
		}

		/// <summary><c>RightStick</c> and <c>Right Stick</c> become <c>rightStick</c>.</summary>
		private static string Alias(string name, string fallback)
		{
			var text = new StringBuilder();
			var startsWord = false;
			foreach (var c in name)
			{
				if (!char.IsAsciiLetterOrDigit(c))
				{
					startsWord = text.Length > 0;
					continue;
				}

				text.Append(text.Length == 0 ? char.ToLowerInvariant(c) : startsWord ? char.ToUpperInvariant(c) : c);
				startsWord = false;
			}

			return text.Length == 0 ? fallback : text.ToString(0, Math.Min(text.Length, MaxSlugLength));
		}

		private static string UniqueId(string id, HashSet<string> used)
		{
			var unique = id;
			for (var number = 2; !used.Add(unique); number++)
			{
				unique = $"{id}-{number}";
			}

			return unique;
		}

		private static T? Unless<T>(T value, T defaultValue) where T : struct =>
			EqualityComparer<T>.Default.Equals(value, defaultValue) ? null : value;

		private static double? Unless(TimeSpan value, TimeSpan defaultValue) =>
			value == defaultValue ? null : value.TotalMilliseconds;
	}
}
