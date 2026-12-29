using System.Runtime.CompilerServices;

namespace SharpSticks.Tests;

/// <summary>A device writes its state into the frame's entry (Runtime.ReadInputs); the entry then has to say so.</summary>
public sealed class JoystickStateEntryTests
{
	private static readonly JoystickState _State = new(11, -22, 33, -44, 55, -66, 77, -88, 0xF000_0000_0000_000F, 0x0123_4567_89AB_CDEF)
	{
		Hats = new(0x1248),
	};

	private static JoystickState? Written()
	{
		JoystickState? entry = null;
		Unsafe.AsRef(in Nullable.GetValueRefOrDefaultRef(in entry)) = _State;
		Assert.False(entry.HasValue);
		return entry;
	}

	[Fact]
	public void ANullable_HasItsFlagFirst_OnThisRuntime()
	{
		// If this fails, frames still read right, with one copy more of each state: see JoystickStateEntry.
		Assert.True(JoystickStateEntry.HasFlagFirst());
		Assert.True(JoystickStateEntry.CanMarkInPlace);
	}

	[Fact]
	public void MarkAsRead_GivesTheEntryTheStateThatWasWritten()
	{
		var entry = Written();

		JoystickStateEntry.MarkAsRead(ref entry);

		Assert.Equal(_State, entry);
	}

	[Fact]
	public void AssignAsRead_GivesTheSameEntry()
	{
		var marked = Written();
		var assigned = Written();

		JoystickStateEntry.MarkAsRead(ref marked);
		JoystickStateEntry.AssignAsRead(ref assigned);

		Assert.Equal(_State, assigned);
		Assert.Equal(marked, assigned);
	}

	[Fact]
	public void MarkAsRead_OfAnEntryThatHasAState_LeavesIt()
	{
		JoystickState? entry = _State;

		JoystickStateEntry.MarkAsRead(ref entry);

		Assert.Equal(_State, entry);
	}
}
