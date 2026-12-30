namespace SharpSticks.Profiles;

/// <summary>
/// Stands before the keyboard and the mouse of a profile and can hold everything back: while the profile runs only
/// because its editor is in front, a macro that is tried out would type into the editor. What the profile holds then
/// is still remembered, so that it is down for real when the game is back.
/// </summary>
/// <remarks>
/// It is what a <see cref="HeldInputSynthesizer"/> sends to, so the mouse movement of a frame passes it too.
/// </remarks>
internal sealed class HeldBackInput(IInputSynthesizer inner) : IInputSynthesizer
{
	// As many as the HeldInputSynthesizer before it has room for, so that pressing doesn't allocate in a frame.
	private readonly HashSet<Key> _Keys = new(32);
	private readonly HashSet<OutputMouseButton> _MouseButtons = new(8);

	/// <summary>Set by any thread. The profile's own thread follows it before the next thing it sends, and at the end of its next frame.</summary>
	private volatile bool _ShouldHoldBack;

	private bool _HoldsBack;

	/// <summary>Nothing reaches the system until this is false again. That takes effect with the next <see cref="Flush"/>.</summary>
	public bool HoldBack
	{
		get => _ShouldHoldBack;
		set => _ShouldHoldBack = value;
	}

	/// <summary>
	/// Asked before every key and movement: in the frame in which the profile goes on for its editor, a key would reach the page
	/// otherwise. What is down already is let go first.
	/// </summary>
	private bool MaySend()
	{
		if (_ShouldHoldBack && !_HoldsBack)
		{
			FollowHoldBack();
		}

		return !_HoldsBack;
	}

	public void KeyDown(Key key)
	{
		var maySend = MaySend();
		_Keys.Add(key);
		if (maySend)
		{
			inner.KeyDown(key);
		}
	}

	public void KeyUp(Key key)
	{
		var maySend = MaySend();
		_Keys.Remove(key);
		if (maySend)
		{
			inner.KeyUp(key);
		}
	}

	public void MouseButtonDown(OutputMouseButton button)
	{
		var maySend = MaySend();
		_MouseButtons.Add(button);
		if (maySend)
		{
			inner.MouseButtonDown(button);
		}
	}

	public void MouseButtonUp(OutputMouseButton button)
	{
		var maySend = MaySend();
		_MouseButtons.Remove(button);
		if (maySend)
		{
			inner.MouseButtonUp(button);
		}
	}

	public void MoveMouseRelative(int dx, int dy)
	{
		if (MaySend())
		{
			inner.MoveMouseRelative(dx, dy);
		}
	}

	public void MoveMouseAbsolute(double x, double y)
	{
		if (MaySend())
		{
			inner.MoveMouseAbsolute(x, y);
		}
	}

	public void Scroll(int vertical, int horizontal, MouseScrollUnit unit = MouseScrollUnit.Notch)
	{
		if (MaySend())
		{
			inner.Scroll(vertical, horizontal, unit);
		}
	}

	public void EnsureInitialized() => inner.EnsureInitialized();

	public void Flush()
	{
		if (_ShouldHoldBack != _HoldsBack)
		{
			FollowHoldBack();
		}

		inner.Flush();
	}

	private void FollowHoldBack()
	{
		_HoldsBack = _ShouldHoldBack;
		foreach (var key in _Keys)
		{
			if (_HoldsBack)
			{
				inner.KeyUp(key);
			}
			else
			{
				inner.KeyDown(key);
			}
		}

		foreach (var button in _MouseButtons)
		{
			if (_HoldsBack)
			{
				inner.MouseButtonUp(button);
			}
			else
			{
				inner.MouseButtonDown(button);
			}
		}
	}
}
