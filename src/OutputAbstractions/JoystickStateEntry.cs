using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

/// <summary>
/// An entry of a frame's states that a device has written its state into, see <c>Runtime.ReadInputs</c>. The value
/// is there, but nothing public says so without constructing the nullable again, which copies the state.
/// </summary>
internal static class JoystickStateEntry
{
	/// <summary>
	/// Whether a nullable has its flag first, as one byte that is 1. Every runtime of .NET has it so, but none
	/// promises it, so it is tried once. Not in the generic runtime class, so that it is a constant for the compiler.
	/// </summary>
	public static readonly bool CanMarkInPlace = HasFlagFirst();

	/// <summary>
	/// Says that the entry has the value that was written into its place. Only after the device has said that it
	/// could read, and with all entries cleared at the start of the frame: so an entry that is written halfway, by
	/// a device that fails or throws, is one without a state.
	/// </summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void MarkAsRead(ref JoystickState? entry) => Unsafe.As<JoystickState?, bool>(ref entry) = true;

	/// <summary>The same where <see cref="CanMarkInPlace"/> doesn't hold: one copy more, and never a wrong state.</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void AssignAsRead(ref JoystickState? entry) => entry = Nullable.GetValueRefOrDefaultRef(in entry);

	[MethodImpl(MethodImplOptions.NoInlining)]
	internal static bool HasFlagFirst()
	{
		var state = new JoystickState(1, -2, 3, -4, 5, -6, 7, -8, 0x8000_0000_0000_0001, 0x4000_0000_0000_0002)
		{
			Hats = new(0xA5C3),
		};

		// From nothing: the value is written into its place, then marked.
		JoystickState? empty = null;
		Unsafe.AsRef(in Nullable.GetValueRefOrDefaultRef(in empty)) = state;
		MarkAsRead(ref empty);

		// One that has a value stays as it is.
		JoystickState? full = state;
		MarkAsRead(ref full);

		return Unsafe.SizeOf<bool>() == 1
			&& empty.HasValue && empty.GetValueOrDefault() == state
			&& full.HasValue && full.GetValueOrDefault() == state
			&& Unsafe.As<JoystickState?, byte>(ref empty) == Unsafe.As<JoystickState?, byte>(ref full);
	}
}
