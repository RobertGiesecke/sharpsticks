using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.InputSynthesis;

/// <summary>
/// Passes everything on and remembers which keys and mouse buttons are down, so that they can be released
/// when whatever pressed them ends in the middle of a macro or of a held button. A runtime wraps its
/// synthesizer in one. Give two runtimes the same one to let the second take over from the first, see
/// <see cref="BeginHandover"/>.
/// </summary>
public sealed class HeldInputSynthesizer(IInputSynthesizer inner) : IInputSynthesizer
{
	// More than a profile holds at once, so that pressing doesn't allocate.
	private readonly HashSet<Key> _Keys = new(32);
	private readonly HashSet<OutputMouseButton> _MouseButtons = new(8);

	// What the one before held and this one hasn't pressed yet. Null outside of a handover.
	private HashSet<Key>? _CarriedKeys;
	private HashSet<OutputMouseButton>? _CarriedMouseButtons;

	/// <summary>Where the events go.</summary>
	public IInputSynthesizer Inner => inner;

	public bool IsHeld(Key key) => _Keys.Contains(key);
	public bool IsHeld(OutputMouseButton button) => _MouseButtons.Contains(button);

	/// <summary>Whether anything is down.</summary>
	public bool HoldsAnything => _Keys.Count != 0 || _MouseButtons.Count != 0;

	public void KeyDown(Key key)
	{
		// Still down from the one before: the system must not see it pressed a second time.
		if (_CarriedKeys?.Remove(key) == true)
		{
			return;
		}

		_Keys.Add(key);
		inner.KeyDown(key);
	}

	public void KeyUp(Key key)
	{
		_CarriedKeys?.Remove(key);
		_Keys.Remove(key);
		inner.KeyUp(key);
	}

	public void MouseButtonDown(OutputMouseButton button)
	{
		if (_CarriedMouseButtons?.Remove(button) == true)
		{
			return;
		}

		_MouseButtons.Add(button);
		inner.MouseButtonDown(button);
	}

	public void MouseButtonUp(OutputMouseButton button)
	{
		_CarriedMouseButtons?.Remove(button);
		_MouseButtons.Remove(button);
		inner.MouseButtonUp(button);
	}

	public void MoveMouseRelative(int dx, int dy) => inner.MoveMouseRelative(dx, dy);
	public void MoveMouseAbsolute(double x, double y) => inner.MoveMouseAbsolute(x, y);

	public void Scroll(int vertical, int horizontal, MouseScrollUnit unit = MouseScrollUnit.Notch) =>
		inner.Scroll(vertical, horizontal, unit);

	public void EnsureInitialized() => inner.EnsureInitialized();
	public void Flush() => inner.Flush();

	/// <summary>
	/// Another runtime takes over. What is down stays down. Whatever the new one presses of it in its first
	/// frame is not sent again, and <see cref="EndHandover"/> releases the rest.
	/// </summary>
	public void BeginHandover()
	{
		_CarriedKeys = [.._Keys];
		_CarriedMouseButtons = [.._MouseButtons];
	}

	/// <summary>After the first frame of the runtime that took over: releases what it didn't press.</summary>
	public void EndHandover()
	{
		var (keys, buttons) = (_CarriedKeys, _CarriedMouseButtons);
		(_CarriedKeys, _CarriedMouseButtons) = (null, null);
		if (keys is null || buttons is null || keys.Count + buttons.Count == 0)
		{
			return;
		}

		foreach (var key in keys)
		{
			_Keys.Remove(key);
			inner.KeyUp(key);
		}

		foreach (var button in buttons)
		{
			_MouseButtons.Remove(button);
			inner.MouseButtonUp(button);
		}

		inner.Flush();
	}

	/// <summary>Releases every key and mouse button that is down.</summary>
	public void ReleaseAll()
	{
		(_CarriedKeys, _CarriedMouseButtons) = (null, null);
		if (!HoldsAnything)
		{
			return;
		}

		foreach (var key in _Keys)
		{
			inner.KeyUp(key);
		}

		foreach (var button in _MouseButtons)
		{
			inner.MouseButtonUp(button);
		}

		_Keys.Clear();
		_MouseButtons.Clear();
		inner.Flush();
	}
}
