namespace SharpSticks.InputAbstractions;

/// <summary>A modifier that has others in it.</summary>
internal interface IComposedAxisModifier
{
	/// <summary>
	/// In places that are always the same, null where one is empty. Levers aren't among them: which ones there are is a
	/// setting like any other.
	/// </summary>
	ImmutableArray<IAxisModifier?> InnerModifiers { get; }
}

/// <summary>
/// The runtime object of a modifier that can go on from where the one of an earlier runtime is, also if its settings are
/// others now. It takes the state and never the settings: they work at once, and what is held fits into their limits.
/// </summary>
internal interface IHandsOverState
{
	/// <param name="previous">Of a modifier of the same kind. Does nothing if it is another one after all.</param>
	void TakeStateOf(IRuntimeAxisModifier previous);
}

/// <summary>What a modifier holds goes along to the runtime that takes the place of its own.</summary>
internal static class ModifierHandover
{
	public static void TakeState(IRuntimeAxisModifier? modifier, IRuntimeAxisModifier? previous)
	{
		if (modifier is IHandsOverState state && previous is not null)
		{
			state.TakeStateOf(previous);
		}
	}

	/// <summary>One by one, or nothing if there are more or fewer than before: nobody can tell then which is which.</summary>
	public static void TakeStates(ImmutableArray<IRuntimeAxisModifier> modifiers, ImmutableArray<IRuntimeAxisModifier> previous)
	{
		if (modifiers.Length != previous.Length)
		{
			return;
		}

		for (var index = 0; index < modifiers.Length; index++)
		{
			TakeState(modifiers[index], previous[index]);
		}
	}

	/// <summary>
	/// Whether both are the same kinds of modifiers in the same order, whatever their settings are. The runtime objects
	/// can't tell: a curve has another type when it is straight.
	/// </summary>
	public static bool AreSameKinds(IAxisModifier? modifier, IAxisModifier? previous)
	{
		if (modifier is ModifierChain || previous is ModifierChain)
		{
			using var steps = new PooledList<IAxisModifier>();
			using var previousSteps = new PooledList<IAxisModifier>();
			ModifierChain.AddSteps(modifier, steps);
			ModifierChain.AddSteps(previous, previousSteps);
			if (steps.Count != previousSteps.Count)
			{
				return false;
			}

			for (var index = 0; index < steps.Count; index++)
			{
				if (!AreSameKinds(steps[index], previousSteps[index]))
				{
					return false;
				}
			}

			return true;
		}

		if (modifier is null || previous is null)
		{
			return modifier is null && previous is null;
		}

		if (!IsSameType(modifier, previous))
		{
			return false;
		}

		if (modifier is not IComposedAxisModifier composed || previous is not IComposedAxisModifier previousComposed)
		{
			return true;
		}

		var inner = composed.InnerModifiers;
		var previousInner = previousComposed.InnerModifiers;
		for (var index = 0; index < inner.Length; index++)
		{
			if (!AreSameKinds(inner[index], previousInner[index]))
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>Whether both read the same input, whatever they do with it, such as a deadzone.</summary>
	public static bool IsSameInput(IAxisSource source, IAxisSource previous) =>
		(source is ComputedAxisBinding own ? own.Source : source, previous is ComputedAxisBinding other ? other.Source : previous) switch
		{
			(AxisBinding axis, AxisBinding before) => axis.DeviceId == before.DeviceId && axis.Axis == before.Axis,
			(MouseAxisBinding axis, MouseAxisBinding before) => axis.Axis == before.Axis && axis.Mode == before.Mode,
			// It has no name here, and with other settings it isn't equal anymore.
			(IComputedAxisSource axis, IComputedAxisSource before) => IsSameType(axis, before),
			var (axis, before) => axis.Equals(before),
		};

	// By name: own C# code may have been loaded once more in the meantime.
	private static bool IsSameType(object one, object other) => one.GetType() == other.GetType() || one.GetType().FullName == other.GetType().FullName;
}