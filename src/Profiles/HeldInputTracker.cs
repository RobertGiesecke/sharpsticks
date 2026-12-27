namespace SharpSticks.Profiles;

/// <summary>
/// Passes everything on and remembers what is held down, so that stopping a profile in the middle
/// of a macro or a held button doesn't leave a key stuck in the system.
/// </summary>
internal sealed class HeldInputTracker(IInputSynthesizer inner) : IInputSynthesizer
{
	private readonly HashSet<Key> _Keys = [];
	private readonly HashSet<OutputMouseButton> _MouseButtons = [];

	public void KeyDown(Key key)
	{
		_Keys.Add(key);
		inner.KeyDown(key);
	}

	public void KeyUp(Key key)
	{
		_Keys.Remove(key);
		inner.KeyUp(key);
	}

	public void MouseButtonDown(OutputMouseButton button)
	{
		_MouseButtons.Add(button);
		inner.MouseButtonDown(button);
	}

	public void MouseButtonUp(OutputMouseButton button)
	{
		_MouseButtons.Remove(button);
		inner.MouseButtonUp(button);
	}

	public void MoveMouseRelative(int dx, int dy) => inner.MoveMouseRelative(dx, dy);
	public void MoveMouseAbsolute(double x, double y) => inner.MoveMouseAbsolute(x, y);

	public void Scroll(int vertical, int horizontal, MouseScrollUnit unit = MouseScrollUnit.Notch) =>
		inner.Scroll(vertical, horizontal, unit);

	public void EnsureInitialized() => inner.EnsureInitialized();
	public void Flush() => inner.Flush();

	public void ReleaseAll()
	{
		if (_Keys.Count == 0 && _MouseButtons.Count == 0)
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
