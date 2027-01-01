namespace SharpSticks.InputAbstractions;

/// <summary>
/// For an input and an output of an extension that are about the same thing outside, such as a shift state of a stick that
/// a route can hold and another one can read. Both say its name, so a setup that reads what it sets itself is found.
/// </summary>
/// <remarks>
/// It belongs on the <see cref="ButtonTarget"/>, and on the <see cref="IComputedButtonSource"/> or
/// <see cref="IComputedAxisSource"/>, and not on what they make for the runtime. An <see cref="IMacroAction"/> that sets a
/// state itself can have it too. An <see cref="OutputTarget{T}"/> has <see cref="INamesOutsideState{T}"/>.
/// </remarks>
public interface INamesOutsideState
{
	/// <summary>
	/// What users would call it, with the device: "Shift 1 of the left stick". Equal names are the same state, and upper and
	/// lower case make no difference. Null if it is about none, or if nobody else can read or set it.
	/// </summary>
	/// <remarks>Must not open anything: it is also asked while a profile is only being edited.</remarks>
	string? OutsideState { get; }
}

/// <summary>
/// The same for an <see cref="OutputTarget{T}"/>, where it can depend on the value which state is set. What shows a value while it
/// reads the same state may be what somebody wants, such as a light that blinks, so that is only a warning.
/// </summary>
/// <typeparam name="T">The values of the output.</typeparam>
public interface INamesOutsideState<in T> where T : struct
{
	/// <inheritdoc cref="INamesOutsideState.OutsideState"/>
	/// <param name="value">What a rule shows.</param>
	string? OutsideStateOf(T value);
}
