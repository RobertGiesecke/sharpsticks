using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

// Computed sources. They come after everything that is read from devices, in the order in which they were
// registered. A profile without any pays one length check for them (at the end of ResolveSources).
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	private readonly record struct ComputedSlot
	{
		public required int Slot { get; init; }

		/// <summary>One of these two is set.</summary>
		public IRuntimeAxisSource? Axis { get; init; }

		public IRuntimeButtonSource? Button { get; init; }

		/// <summary>The slots that all have to be available.</summary>
		public required int[] AxisInputs { get; init; }

		public required int[] ButtonInputs { get; init; }

		/// <summary>The lowest value of an axis.</summary>
		public double Minimum { get; init; }

		/// <summary>Null if it only has a route's settings for another one.</summary>
		public object? Source { get; init; }
	}

	/// <summary>What a computed source has registered while its runtime object is made.</summary>
	private sealed class ComputedInputs
	{
		public SortedSet<int> Axes { get; } = [];
		public SortedSet<int> Buttons { get; } = [];
	}

	private PooledList<ComputedSlot>? _ComputedSlotBuilder = new();
	private readonly ComputedSlot[] _ComputedSlots;

	/// <summary>Only set while a computed source is being made.</summary>
	private ComputedInputs? _ComputedInputs;

	private bool HasContinuousComputedSource =>
		_ComputedSlots.Any(static slot => slot.Axis is IContinuousRuntimeModifier || slot.Button is IContinuousRuntimeModifier);

	public AxisSourceSlot RegisterAxisSource(IAxisSource source)
	{
		var slot = AddAxisSource(source);
		_ComputedInputs?.Axes.Add(slot.Index);
		return slot;
	}

	public ButtonSourceSlot RegisterButtonSource(IButtonSource source)
	{
		var slot = AddButtonSource(source);
		_ComputedInputs?.Buttons.Add(slot.Index);
		return slot;
	}

	private void ThrowIfNested(object source)
	{
		// Also for one that is registered already. Otherwise it would depend on the order of the routes.
		if (_ComputedInputs is not null && source is IComputedAxisSource or ComputedAxisBinding or IComputedButtonSource)
		{
			throw new NotSupportedException($"A computed source can't read another one, such as {source}.");
		}
	}

	private int AddComputedAxis(IComputedAxisSource source)
	{
		var inputs = _ComputedInputs = new();
		IRuntimeAxisSource axis;
		try
		{
			axis = source.CreateRuntimeSource(this);
		}
		finally
		{
			_ComputedInputs = null;
		}

		// Only now, because its inputs have taken slots too.
		var slot = _AxisSourceRegistry!.Count;
		_ComputedSlotBuilder!.Add(new()
		{
			Slot = slot, Axis = axis, AxisInputs = [..inputs.Axes], ButtonInputs = [..inputs.Buttons],
			Minimum = source is IUncenteredComputedAxisSource ? 0.0 : -1.0, Source = source,
		});
		return slot;
	}

	private int AddComputedAxis(ComputedAxisBinding binding)
	{
		if (binding.Deadzone is not (>= 0 and < 1))
		{
			throw new InvalidOperationException($"{binding}: Deadzone must be from 0 to below 1.");
		}

		var source = AddAxisSource(binding.Source);
		if (binding is { Invert: false, Deadzone: 0 })
		{
			return source.Index;
		}

		var isUncentered = binding.Source is IUncenteredComputedAxisSource;
		var slot = _AxisSourceRegistry!.Count;
		_ComputedSlotBuilder!.Add(new()
		{
			Slot = slot, Axis = new AdjustedAxis(source, binding, isUncentered), AxisInputs = [source.Index], ButtonInputs = [],
			Minimum = isUncentered ? 0.0 : -1.0,
		});
		return slot;
	}

	private int AddComputedButton(IComputedButtonSource source)
	{
		var inputs = _ComputedInputs = new();
		IRuntimeButtonSource button;
		try
		{
			button = source.CreateRuntimeSource(this);
		}
		finally
		{
			_ComputedInputs = null;
		}

		var slot = _ButtonSourceRegistry!.Count;
		_ComputedSlotBuilder!.Add(new()
		{
			Slot = slot, Button = button, AxisInputs = [..inputs.Axes], ButtonInputs = [..inputs.Buttons], Source = source,
		});
		return slot;
	}

	/// <summary>A route's own settings, applied to an axis that comes earlier in the same loop.</summary>
	private sealed class AdjustedAxis(AxisSourceSlot source, ComputedAxisBinding binding, bool isUncentered) : IRuntimeAxisSource
	{
		private readonly bool _Invert = binding.Invert;
		private readonly double _Deadzone = binding.Deadzone;

		public double GetValue(InputFrame frame)
		{
			var value = frame.GetAxisValue(source);
			if (_Invert)
			{
				value = isUncentered ? 1.0 - value : -value;
			}

			var magnitude = Math.Abs(value);
			return magnitude <= _Deadzone ? 0.0 : Math.CopySign((magnitude - _Deadzone) / (1.0 - _Deadzone), value);
		}
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private void ResolveComputedSources()
	{
		foreach (ref readonly var slot in _ComputedSlots.AsSpan())
		{
			var available = true;
			foreach (var input in slot.AxisInputs)
			{
				available &= _AxisAvailable[input];
			}

			foreach (var input in slot.ButtonInputs)
			{
				available &= _ButtonsAvailable[input];
			}

			if (slot.Axis is { } axis)
			{
				var value = available ? Math.Clamp(axis.GetValue(_Frame), slot.Minimum, 1.0) : 0.0;
				available &= !double.IsNaN(value);
				_AxisValues[slot.Slot] = available ? value : 0.0;
				_AxisAvailable[slot.Slot] = available;
			}
			else
			{
				_ButtonsPressed[slot.Slot] = available && slot.Button!.IsPressed(_Frame);
				_ButtonsAvailable[slot.Slot] = available;
			}
		}
	}
}
