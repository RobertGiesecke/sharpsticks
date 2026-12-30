using System.Runtime.CompilerServices;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// Base for modifiers with per-frame state. All mutable state lives in the
/// <typeparamref name="TState"/> struct handed by ref to the core overload:
/// <see cref="ApplyMode.Update"/> calls it with the instance's state,
/// <see cref="ApplyMode.Peek"/> with a throwaway copy — so a derived class is
/// structurally incapable of corrupting its own state on a peek and can write
/// to <c>state</c> unconditionally.
///
/// The mode is still passed to the core for everything the struct copy cannot
/// cover: forward it when evaluating child modifiers, and guard mutations of
/// shared objects (anything reachable outside <c>state</c>) with it.
/// Self-contained modifiers can ignore it.
/// </summary>
public abstract record StatefulRuntimeInputModifier<TValue, TState> : IRuntimeInputModifier<TValue>, IStatefulRuntimeModifier
	where TState : struct
{
	private TState _State;

	protected StatefulRuntimeInputModifier()
	{
		StatefulModifiers.Add(this);
	}

	protected StatefulRuntimeInputModifier(TState state)
	{
		_State = state;
		StatefulModifiers.Add(this);
	}

	bool IStatefulRuntimeModifier.TryTakeState(IStatefulRuntimeModifier previous)
	{
		// A reference would lead into the old runtime, such as to the modifier that was active there.
		if (RuntimeHelpers.IsReferenceOrContainsReferences<TState>()
		    || previous is not StatefulRuntimeInputModifier<TValue, TState> other || other.GetType() != GetType())
		{
			return false;
		}

		_State = other._State;
		return true;
	}

	/// <summary>The committed state, e.g. for debug views.</summary>
	protected ref readonly TState State => ref _State;

	/// <summary>To go on from where another one is, between two frames.</summary>
	internal ref TState ChangeableState => ref _State;

	protected abstract TValue Apply(TValue input, InputFrame frame, ref TState state, ApplyMode applyMode);

	public TValue Apply(TValue input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
	{
		if (applyMode == ApplyMode.Peek)
		{
			var copy = _State;
			return Apply(input, frame, ref copy, applyMode);
		}

		return Apply(input, frame, ref _State, applyMode);
	}
}