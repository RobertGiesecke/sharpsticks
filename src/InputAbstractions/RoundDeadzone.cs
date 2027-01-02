namespace SharpSticks.InputAbstractions;

/// <summary>
/// A deadzone in the shape of a circle, for the two axes of one stick. Around the center nothing moves. From there on it counts how far the stick
/// is pushed in whatever direction, so a stick that is pushed sideways doesn't leave the deadzone of one axis later than that of the other.
/// </summary>
/// <remarks>
/// <para>It is for one of the two axes. The route of the other one needs it too, with this axis as <see cref="OtherAxis"/>: <see cref="ForBoth"/> makes both.</para>
/// <para>It has to get the axis itself, so it is the first modifier, and the two axes have no deadzone of their own.</para>
/// <para>Each axis goes on to its own end. So a stick that can be pushed into the corners still reaches them.</para>
/// </remarks>
public sealed record RoundDeadzone : IAxisModifier
{
	/// <summary>The other axis of the same stick.</summary>
	public required IAxisSource OtherAxis { get; init; }

	/// <summary>So far from the center nothing moves, as a share of the way to the end.</summary>
	public double Inner { get; init; } = 0.1;

	/// <summary>So far from the center the end is reached, as a share of the way. Below 1 for a stick that doesn't reach its end in all directions.</summary>
	public double Outer { get; init; } = 1.0;

	/// <summary>Names it for <see cref="CurveTuning"/>: <see cref="Inner"/> and <see cref="Outer"/> can then change while it runs. Both axes can have the same.</summary>
	public string? Id { get; init; }

	/// <summary>The same deadzone for both axes of a stick, each in the form that the route of that axis needs.</summary>
	public static (RoundDeadzone First, RoundDeadzone Second) ForBoth(IAxisSource first, IAxisSource second, double inner = 0.1, double outer = 1.0) =>
		(new() { OtherAxis = second, Inner = inner, Outer = outer }, new() { OtherAxis = first, Inner = inner, Outer = outer });

	/// <summary>What is wrong with its numbers. Null if nothing is.</summary>
	public string? FindFault() =>
		!(Inner is >= 0.0 and < 1.0) ? "The inner radius is from 0 to below 1."
		: !(Outer > Inner && Outer <= 1.0) ? "The outer radius is above the inner one, and at most 1."
		: null;

	public void FillDevices(ICollection<int> deviceIds) => OtherAxis.FillDevices(deviceIds);

	/// <exception cref="InvalidOperationException">Its numbers don't fit, or the other axis has no center.</exception>
	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		var problem = FindFault() ?? (AxisArithmetic.Lowest(OtherAxis) < 0.0 ? null : "The other axis is read from 0 to 1, so it has no center.");
		if (problem is not null)
		{
			throw new InvalidOperationException($"A round deadzone: {problem}");
		}

		var modifier = new RuntimeModifier(context.RegisterAxisSource(OtherAxis), this);
		if (Id is { } id)
		{
			context.LiveTuning?.Add(id, modifier);
		}

		return modifier;
	}

	private sealed record Radii(double Inner, double Scale);

	// An axis whose device is gone is in its center, and then this is a usual deadzone.
	private sealed class RuntimeModifier(AxisSourceSlot other, RoundDeadzone deadzone) : IRuntimeAxisModifier, ITunableModifier
	{
		private Radii _Radii = RadiiOf(deadzone);

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			var radii = _Radii;
			var across = frame.GetAxisValue(other);
			var radius = Math.Sqrt(input * input + across * across);
			return radius <= radii.Inner ? 0.0 : Math.Clamp(input * ((radius - radii.Inner) * radii.Scale / radius), -1.0, 1.0);
		}

		public object? Prepare(IAxisModifier parameters) => parameters is RoundDeadzone numbers && numbers.FindFault() is null ? RadiiOf(numbers) : null;

		public void Take(object prepared) => _Radii = (Radii)prepared;

		private static Radii RadiiOf(RoundDeadzone numbers) => new(numbers.Inner, 1.0 / (numbers.Outer - numbers.Inner));
	}
}
