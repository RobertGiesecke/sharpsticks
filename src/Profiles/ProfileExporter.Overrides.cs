using System.Globalization;

namespace SharpSticks.Profiles;

// Routes that replace single inherited ones, blocks, and where the axes rest.
public static partial class ProfileExporter
{
	/// <summary>A route as the script lists it, and what became of it.</summary>
	private sealed record NamedRoute(IConfigurableRoute Configured, string Layer, ImmutableArray<Unit> Units);

	private sealed partial class Exporter
	{
		private readonly List<NamedRoute> _Named = [];
		private readonly List<OriginNoteDto> _OwnNotes = [];

		/// <summary>Where the axes rest, as far as the bindings that were written say it.</summary>
		public Dictionary<(int DeviceId, Axis Axis), double> Neutral { get; } = [];

		private ImmutableArray<string>? ReplacedBy(Unit unit) => unit.Replaces is not { } replaces
			? null
			: [..replaces.OrEmpty().SelectMany(reference => Find(reference, unit.Layer)).Select(static found => found.Id).Distinct()];

		/// <summary>Null for the middle. A position beyond the two ends can't be asked for, so nothing is lost.</summary>
		private static (BlockedAxisBehavior? Behavior, double? Value) ToPosition(BlockedAxisOutput position) => position switch
		{
			{ IsKept: true } => (BlockedAxisBehavior.Keep, null),
			{ Position: 0 } => (null, null),
			{ Position: -1 } => (BlockedAxisBehavior.Min, null),
			{ Position: 1 } => (BlockedAxisBehavior.Max, null),
			{ Position: var at } => (BlockedAxisBehavior.Value, at),
		};

		private IEnumerable<BlockDto> ToBlocks(LayerBlock block, string layer)
		{
			var (output, value) = ToPosition(block.AxisOutput);
			var dto = new BlockDto { Output = output, Value = value };
			return block switch
			{
				{ Route: { } route } => Find(route, layer).Select(unit => dto with { Route = unit.Id }),
				{ Source: IAxisSource axis } => [dto with { Axis = Source(axis) }],
				{ Source: IButtonSource button } => [new() { Button = Source(button) }],
				_ => [],
			};
		}

		/// <summary>The routes that a layer inherits under a name, found as the runtime does it.</summary>
		private IEnumerable<Unit> Find(RouteReference reference, string layer)
		{
			var inherited = _Named.Where(named => IsAbove(named.Layer, layer)).ToArray();
			NamedRoute[] found = reference switch
			{
				string id => [..inherited.Where(named => named.Configured is LayeredRoute { Id: { } known } && ProfileIds.Comparer.Equals(known, id))],
				IConfigurableRoute wanted => [..inherited.Where(named => ReferenceEquals(named.Configured, wanted) || ReferenceEquals(Inner(named), wanted))],
				_ => [],
			};
			if (found.Length == 0 && reference is IConfigurableRoute other)
			{
				found = [..inherited.Where(named => named.Configured.Equals(other) || Inner(named).Equals(other))];
			}

			if (found.Length == 0)
			{
				// The script itself doesn't start with that.
				_OwnNotes.Add(new()
				{
					Code = "route.not-inherited",
					Text = $"a route that the mode '{layer}' replaces or blocks, but does not inherit",
				});
			}

			return found.SelectMany(static named => named.Units);

			static IConfigurableRoute Inner(NamedRoute named) => named.Configured is LayeredRoute layered ? layered.Route : named.Configured;
		}

		private bool IsAbove(string ancestor, string layer)
		{
			// A layer that is based on itself is a problem that the validator reports.
			var seen = new HashSet<string>(ProfileIds.Comparer);
			while (!ProfileIds.IsMain(layer) && seen.Add(layer))
			{
				var known = source.Layers.FirstOrDefault(other => ProfileIds.Comparer.Equals(LayerId(other), layer));
				layer = known?.BaseLayer is { } baseLayer ? LayerId(baseLayer) : LayerDto.MainId;
				if (ProfileIds.Comparer.Equals(layer, ancestor))
				{
					return true;
				}
			}

			return false;
		}

		private DeviceAxisSourceDto DeviceAxis(AxisBinding axis)
		{
			var key = (axis.DeviceId, axis.Axis);
			if (axis.Neutral is { } position && !Neutral.TryAdd(key, position) && Neutral[key] != position)
			{
				// In a profile the axis has only one.
				var note = new OriginNoteDto
				{
					Code = "neutral.differs",
					Text = string.Create(CultureInfo.InvariantCulture,
						$"the neutral position {position} of '{Label(axis)}', because another route says {Neutral[key]}"),
				};
				if (!_OwnNotes.Contains(note))
				{
					_OwnNotes.Add(note);
				}
			}

			NoteEnds(axis);
			var (alias, device, _) = Device(axis.DeviceId);
			return new()
			{
				Device = alias, Axis = axis.Axis,
				// A script reads the raw travel wherever the axis rests, and the profile has to do the same.
				Base = AxisReading.RestingEnd(device, axis.Axis) is null ? null : AxisBase.Raw,
				Mode = Unless(axis.Mode, AxisMode.Signed),
				Invert = Unless(axis.Invert, false), Deadzone = Unless(axis.Deadzone, 0),
			};
		}

		private ImmutableSortedDictionary<string, DeviceAxisDto>? AxesOf(int deviceId, DeclaredDeviceNames? names)
		{
			var axes = ImmutableSortedDictionary.CreateBuilder<string, DeviceAxisDto>();
			foreach (var (axis, name) in names?.Axes.OrEmpty() ?? [])
			{
				axes[AxisKey(axis)] = new() { Name = name };
			}

			foreach (var ((id, axis), position) in neutral)
			{
				if (id == deviceId)
				{
					axes[AxisKey(axis)] = axes.GetValueOrDefault(AxisKey(axis), new()) with { Neutral = ToNeutral(position) };
				}
			}

			foreach (var ((id, axis), measured) in ends)
			{
				if (id == deviceId)
				{
					axes[AxisKey(axis)] = axes.GetValueOrDefault(AxisKey(axis), new()) with { Ends = new() { Min = measured.Lowest, Rest = measured.Rest, Max = measured.Highest } };
				}
			}

			return axes.Count > 0 ? axes.ToImmutable() : null;
		}

		private static NeutralDto ToNeutral(double position) => position switch
		{
			0 => new() { Kind = NeutralKind.Center },
			-1 => new() { Kind = NeutralKind.Min },
			1 => new() { Kind = NeutralKind.Max },
			_ => new() { Kind = NeutralKind.Value, Value = position },
		};
	}
}
