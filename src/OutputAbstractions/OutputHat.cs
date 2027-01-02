using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

/// <summary>
/// One hat of an output device, with the directions that are held on it. Each of them is a button of its own for the routes and macros.
/// The device gets the sum of them once in each frame, so a hat that goes from up to right is never at rest in between.
/// </summary>
internal sealed class OutputHat(OutputDevice device, int number)
{
	private const int Vertical = 0b0101;
	private const int Horizontal = 0b1010;

	/// <summary>The bit of each direction that is held, by <see cref="HatDirection"/>.</summary>
	private int _Held;

	/// <summary>From the start, so that the first frame says where the hat is, whatever somebody else has left there.</summary>
	private bool _HasChanged = true;

	public OutputDevice Device => device;

	/// <summary>From 1.</summary>
	public int Number => number;

	/// <summary>Where the hat is with all that is held.</summary>
	public HatDirection? Direction => Sum(_Held);

	/// <summary>Only remembers it, until <see cref="Write"/>.</summary>
	public void Set(HatDirection direction, bool isHeld)
	{
		var bit = 1 << (int)direction;
		_Held = isHeld ? _Held | bit : _Held & ~bit;
		_HasChanged = true;
	}

	/// <summary>Nobody knows where the hat is, so it is written again. What is held stays so.</summary>
	public void Forget() => _HasChanged = true;

	/// <summary>Nothing is held anymore as far as this knows. Whoever holds something says so again.</summary>
	public void Clear()
	{
		_Held = 0;
		_HasChanged = true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Write()
	{
		if (_HasChanged)
		{
			WriteNow();
		}
	}

	private void WriteNow()
	{
		if (device.IsReleased)
		{
			// Somebody else has it. It is written when it is back.
			return;
		}

		device.SetHatState(number, Direction);
		_HasChanged = false;
	}

	/// <summary>Where a hat is that is pushed in several directions at once. Up and down together are nothing, and so are left and right.</summary>
	/// <param name="held">A bit for each <see cref="HatDirection"/>.</param>
	internal static HatDirection? Sum(int held)
	{
		var bits = 0;
		for (var direction = 0; held != 0; direction++, held >>= 1)
		{
			if ((held & 1) != 0)
			{
				bits |= HatStates.Test(1, (HatDirection)direction).Value;
			}
		}

		if ((bits & Vertical) == Vertical)
		{
			bits &= ~Vertical;
		}

		if ((bits & Horizontal) == Horizontal)
		{
			bits &= ~Horizontal;
		}

		return new HatStates((ushort)bits)[1];
	}
}

/// <summary>One direction of a hat of an output device.</summary>
internal sealed class OutputHatSink(OutputHat hat, HatDirection direction) : IButtonStateSink
{
	public void SetButtonState(bool pressed) => hat.Set(direction, pressed);
}
