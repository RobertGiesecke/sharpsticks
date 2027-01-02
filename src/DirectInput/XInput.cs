using System.Runtime.InteropServices;

namespace SharpSticks.DirectInput;

/// <summary>What XInput calls XINPUT_STATE. Each trigger goes from 0 to 255 on its own.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct XInputState
{
	public uint Packet;
	public ushort Buttons;
	public byte LeftTrigger;
	public byte RightTrigger;
	public short LeftX;
	public short LeftY;
	public short RightX;
	public short RightY;
}

/// <summary>The four places that XInput has for controllers. Tests have one that they set by hand.</summary>
internal interface IXInput
{
	/// <summary>False if no controller has this place. Asking for an empty one takes long, so never do that in a frame.</summary>
	/// <param name="slot">From 0 to 3.</param>
	/// <param name="state">What it says now.</param>
	bool TryRead(int slot, out XInputState state);
}

/// <summary>Windows' own XInput. Its library is loaded by the first call, so a PC without an Xbox controller never loads it.</summary>
internal sealed unsafe partial class WindowsXInput : IXInput
{
	private const uint Success = 0;

	public static WindowsXInput Instance { get; } = new();

	private volatile bool _IsMissing;

	public bool TryRead(int slot, out XInputState state)
	{
		state = default;
		if (_IsMissing)
		{
			return false;
		}

		try
		{
			fixed (XInputState* place = &state)
			{
				return XInputGetState((uint)slot, place) == Success;
			}
		}
		catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
		{
			// Some editions of Windows come without it. The triggers are then what DirectInput says about them.
			_IsMissing = true;
			return false;
		}
	}

	[LibraryImport("xinput1_4.dll")]
	private static partial uint XInputGetState(uint slot, XInputState* state);
}