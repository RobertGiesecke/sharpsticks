namespace SharpSticks.OutputAbstractions;

// Outputs with values of their own, such as a light with a color. The frame only looks for the first rule that holds.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>Null if there are none, so a setup without them pays one comparison in a frame.</summary>
	private readonly ValueOutputSlot[]? _ValueOutputs;

	/// <param name="Target">Its settings, to find it again in the runtime that takes the place of this one.</param>
	/// <param name="Output">Null in a runtime that only shows values.</param>
	/// <param name="Rules">In the order in which they count.</param>
	private readonly record struct ValueOutputSlot(OutputTarget Target, ExtensionOutputs.ValueOutput? Output, ValueRule[] Rules);

	/// <param name="When">What the rest is for.</param>
	/// <param name="Source">Only for <see cref="ValueRuleKind.Input"/>.</param>
	/// <param name="Layers">By the number of the active layer. Only for <see cref="ValueRuleKind.Layer"/>.</param>
	private readonly record struct ValueRule(ValueRuleKind When, ButtonSourceSlot Source, bool[]? Layers)
	{
		/// <summary>What the value follows, or null.</summary>
		public AxisSourceSlot? Along { get; init; }

		/// <summary>What the axis reads at its low end.</summary>
		public double Lowest { get; init; }

		/// <summary>Null if it is the same rule over the whole axis.</summary>
		public ZoneTrack? Zones { get; init; }
	}

	/// <summary>Finds the zone in which an axis is, and keeps to it a little past its edges.</summary>
	private sealed class ZoneTrack
	{
		private readonly INumberSource _Along;
		private readonly FollowedSettings<ZoneSettings> _Settings;

		/// <summary>Those that <see cref="_Outer"/> is made with.</summary>
		private ZoneSettings _Taken;

		private readonly (double From, double To)[] _Zones;
		private readonly (double Low, double High)[] _Outer;

		/// <summary>How long an axis is. A value has no ends, so each of its zones counts as all of it.</summary>
		private readonly double _Length;

		private int _Now = -1;

		public ZoneTrack(ImmutableArray<AnyOutputZone> zones, INumberSource along, FollowedSettings<ZoneSettings> settings)
		{
			_Along = along;
			_Settings = settings;
			_Zones = [..zones.Select(static zone => (zone.From, zone.To))];
			_Outer = new (double, double)[_Zones.Length];
			_Length = along is IAxisSource axis ? 1.0 - AxisArithmetic.Lowest(axis) : 0.0;
			_Taken = settings.Current;
			OutputZones.Fill(_Outer, _Zones, along, _Taken);
		}

		/// <returns>-1 if it is in none.</returns>
		public int Find(double value)
		{
			if (_Now >= 0 && value >= _Outer[_Now].Low && value <= _Outer[_Now].High)
			{
				return _Now;
			}

			// The zone that was left until now has kept the margins that it was entered with.
			if (!ReferenceEquals(_Taken, _Settings.Current))
			{
				_Taken = _Settings.Current;
				OutputZones.Fill(_Outer, _Zones, _Along, _Taken);
			}

			// An edge between two belongs to the upper one.
			_Now = _Zones.Length - 1;
			while (_Now >= 0 && value < _Zones[_Now].From)
			{
				_Now--;
			}

			return _Now >= 0 && value <= _Zones[_Now].To ? _Now : _Now = -1;
		}

		public AxisPlace PlaceOf(double value)
		{
			var (from, to) = _Zones[_Now];
			// A single whole number has no way from one end to the other.
			return new(to > from ? Math.Clamp((value - from) / (to - from), 0.0, 1.0) : 0.0, _Now, _Length > 0.0 ? Math.Min((to - from) / _Length, 1.0) : 1.0);
		}
	}

	private enum ValueRuleKind : byte
	{
		Input,
		Layer,

		/// <summary>Only for one that follows an axis.</summary>
		Always,
	}

	private ValueOutputSlot[]? OpenValueOutputs(ImmutableArray<OutputRules> outputs)
	{
		if (outputs.IsDefaultOrEmpty)
		{
			return null;
		}

		var slots = new ValueOutputSlot[outputs.Length];
		for (var index = 0; index < slots.Length; index++)
		{
			var rules = outputs[index];
			// The sources first: if one of them can't be read, nothing has to be closed.
			ValueRule[] conditions = [..Enumerable.Range(0, rules.Count).Select(rule => ToRule(rules[rule]))];
			slots[index] = new(rules.Of, _ExtensionOutputs!.Open(rules), conditions);
		}

		return slots;
	}

	private ValueRule ToRule(AnyOutputRule rule)
	{
		ValueRule when = rule.When.Value switch
		{
			null when rule.Along is not null => new(ValueRuleKind.Always, default, null),
			IButtonSource source => new(ValueRuleKind.Input, RegisterButtonSource(source), null),
			Layer layer => new(ValueRuleKind.Layer, default, LayersWith(layer)),
			_ => throw new InvalidOperationException("A rule of an output doesn't say when it counts."),
		};
		if (rule.Along is not { } axis)
		{
			return when;
		}

		return when with
		{
			Along = axis is IComputedValueSource value ? new(RegisterValueSource(value).Index) : RegisterAxisSource((IAxisSource)axis),
			Lowest = Lowest(axis), Zones = rule.Zones.IsDefaultOrEmpty ? null : new(rule.Zones, axis, Follow<ZoneSettings>()),
		};
	}

	/// <summary>By the number of the active layer: whether this one is active then.</summary>
	private bool[] LayersWith(LayerReference layer) => _LayerTable.LayerIds.TryGetValue(layer, out var layerId)
		? [.._LayerTable.Ancestries.Select(ancestry => ancestry.Contains(layerId))]
		: throw new InvalidOperationException($"Unknown layer '{layer.LayerName}'.");

	/// <summary>After everything else in the frame, so that macros and changes of the layer in it count already.</summary>
	private void ShowValues(ValueOutputSlot[] outputs)
	{
		var frame = _Frame;
		foreach (ref readonly var slot in outputs.AsSpan())
		{
			if (slot.Output is { } output)
			{
				var rule = FindRule(slot.Rules, frame);
				output.Show(rule, rule < 0 ? null : PlaceOf(slot.Rules[rule], frame));
			}
		}
	}

	/// <returns>The place of the first one that holds, or -1.</returns>
	private int FindRule(ValueRule[] rules, in InputFrame frame)
	{
		for (var index = 0; index < rules.Length; index++)
		{
			ref readonly var rule = ref rules[index];
			var holds = rule.When switch
			{
				ValueRuleKind.Input => frame.IsButtonPressed(rule.Source),
				ValueRuleKind.Layer => rule.Layers![_ActiveLayerId],
				_ => true,
			};
			// An axis that only reads neutral, because its data is away, says nothing.
			if (holds && (rule.Along is not { } axis || (frame.IsAxisAvailable(axis) && _AxisLost[axis.Index] == LossCause.None
				&& (rule.Zones is not { } zones || zones.Find(frame.GetAxisValue(axis)) >= 0))))
			{
				return index;
			}
		}

		return -1;
	}

	/// <summary>For a rule that holds.</summary>
	/// <returns>Null for one that follows no axis.</returns>
	private static AxisPlace? PlaceOf(in ValueRule rule, in InputFrame frame) => rule.Along is not { } axis ? null
		: rule.Zones is { } zones ? zones.PlaceOf(frame.GetAxisValue(axis))
		: new AxisPlace(Math.Clamp((frame.GetAxisValue(axis) - rule.Lowest) / (1.0 - rule.Lowest), 0.0, 1.0));

	private void ReleaseValues()
	{
		EndTest(isLast: false);
		foreach (var slot in _ValueOutputs ?? [])
		{
			slot.Output?.Release();
		}
	}

	/// <summary>
	/// Lets go of what the next runtime doesn't show anymore. What it still shows only gets another value, without the device deciding in between.
	/// </summary>
	private void ReleaseValuesFor(Runtime<TInputDevice, TOutputDevice> next)
	{
		EndTest(isLast: true);
		foreach (var slot in _ValueOutputs ?? [])
		{
			if (next._ValueOutputs is not { } others || !others.Any(other => other.Target.Equals(slot.Target) && next.FindRule(other.Rules, next._Frame) >= 0))
			{
				slot.Output?.Release();
			}
		}
	}
}
