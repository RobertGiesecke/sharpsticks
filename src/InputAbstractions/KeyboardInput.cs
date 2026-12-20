using SharpSticks.InputSynthesis.Keyboard;

namespace SharpSticks.InputAbstractions;

/// <summary>The system keyboard as read by the runtime; its own type, not a joystick.</summary>
public abstract class KeyboardDevice : IDisposable
{
	/// <summary>Signalled when a key changed.</summary>
	public abstract WaitHandle DataAvailable { get; }

	public abstract bool TryReadState(out KeyboardState state, out string? error);

	public abstract void Dispose();
}

/// <summary>
/// The held keys, one bit per HID keyboard-page usage (0x00..0xFF), so it is the same on
/// every platform; backends translate their scancodes.
/// </summary>
public readonly record struct KeyboardState
{
	public const int KeyCount = 256;

	private readonly ulong _Keys0;
	private readonly ulong _Keys1;
	private readonly ulong _Keys2;
	private readonly ulong _Keys3;

	/// <summary>
	/// From raw bits: usage <c>u</c> is bit <c>u % 64</c> of word <c>u / 64</c>. For
	/// backends that fill all 256 keys at once.
	/// </summary>
	public KeyboardState(ulong keys0, ulong keys1, ulong keys2, ulong keys3)
	{
		_Keys0 = keys0;
		_Keys1 = keys1;
		_Keys2 = keys2;
		_Keys3 = keys3;
	}

	/// <summary>Whether the key with this HID keyboard-page usage is held.</summary>
	public bool IsKeyDown(int usage) =>
		(uint)usage < KeyCount && ((usage >> 6) switch
		{
			0 => _Keys0,
			1 => _Keys1,
			2 => _Keys2,
			_ => _Keys3,
		} & (1UL << (usage & 63))) != 0;

	public KeyboardState WithKey(int usage, bool down)
	{
		if ((uint)usage >= KeyCount)
		{
			throw new ArgumentOutOfRangeException(nameof(usage), usage, "HID keyboard usages are 0..255.");
		}

		var bit = 1UL << (usage & 63);
		return (usage >> 6) switch
		{
			0 => new(Apply(_Keys0), _Keys1, _Keys2, _Keys3),
			1 => new(_Keys0, Apply(_Keys1), _Keys2, _Keys3),
			2 => new(_Keys0, _Keys1, Apply(_Keys2), _Keys3),
			_ => new(_Keys0, _Keys1, _Keys2, Apply(_Keys3)),
		};

		ulong Apply(ulong word) => down ? word | bit : word & ~bit;
	}
}

/// <summary>
/// A system keyboard key as an <see cref="IButtonSource"/>. Only keys on the HID keyboard
/// page can be read; media keys (consumer page) are rejected when the runtime is built.
/// </summary>
public sealed record KeyBinding(Key Key) : IButtonSource
{
	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	public override string ToString() => $"Key {Key}";
}

/// <summary>Entry point for the system keyboard: <c>Keyboard.Key(NamedKey.NumPad0).UseLayer(...)</c>.</summary>
public static class Keyboard
{
	public static KeyBinding Key(Key key) => new(key);

	public static KeyBinding Key(NamedKey key) => new(key);
}