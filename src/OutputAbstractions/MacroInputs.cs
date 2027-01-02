using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.OutputAbstractions;

/// <summary>
/// Passes everything on and remembers which macro pressed the keys and mouse buttons that are down, for who watches.
/// Costs something only when one goes down or up.
/// </summary>
internal sealed class MacroInputs(HeldInputSynthesizer inner) : IInputSynthesizer
{
	private const int KeyCapacity = 32;
	private const int MouseButtonCapacity = 8;

	// More than macros hold at once, so that pressing doesn't allocate. Steps of the user's own that hold still more
	// make them grow, which allocates once.
	private readonly Dictionary<Key, MacroRouteState> _Keys = new(KeyCapacity);
	private readonly Dictionary<OutputMouseButton, MacroRouteState> _MouseButtons = new(MouseButtonCapacity);

	/// <summary>How many of them can be reported at once.</summary>
	public const int Capacity = KeyCapacity + MouseButtonCapacity;

	/// <summary>The macro whose steps run at this moment. Null for everything else that presses something.</summary>
	public MacroRouteState? Acting { get; set; }

	public void KeyDown(Key key)
	{
		if (Acting is { } macro)
		{
			_Keys[key] = macro;
		}

		inner.KeyDown(key);
	}

	// Whoever lets go of a key: after that, nobody holds it.
	public void KeyUp(Key key)
	{
		_Keys.Remove(key);
		inner.KeyUp(key);
	}

	public void MouseButtonDown(OutputMouseButton button)
	{
		if (Acting is { } macro)
		{
			_MouseButtons[button] = macro;
		}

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

	/// <summary>What this macro pressed and nobody has let go of since.</summary>
	public void ReleaseAllOf(MacroRouteState macro)
	{
		// Taking one out doesn't disturb going through them.
		foreach (var (key, holder) in _Keys)
		{
			if (ReferenceEquals(holder, macro))
			{
				_Keys.Remove(key);
				if (inner.IsHeld(key))
				{
					inner.KeyUp(key);
				}
			}
		}

		foreach (var (button, holder) in _MouseButtons)
		{
			if (ReferenceEquals(holder, macro))
			{
				_MouseButtons.Remove(button);
				if (inner.IsHeld(button))
				{
					inner.MouseButtonUp(button);
				}
			}
		}
	}

	/// <summary>Everything was released at once.</summary>
	public void Clear()
	{
		_Keys.Clear();
		_MouseButtons.Clear();
	}

	/// <param name="trace">Where to.</param>
	/// <param name="number">The number of the macro in the trace.</param>
	/// <param name="macro">What it holds.</param>
	public void Record(RuntimeTrace trace, int number, MacroRouteState macro)
	{
		// The inner one can have released everything without a word to this one.
		foreach (var (key, holder) in _Keys)
		{
			if (ReferenceEquals(holder, macro) && inner.IsHeld(key))
			{
				trace.RecordHeld(new(number, HeldControlKind.Key, key.Code));
			}
		}

		foreach (var (button, holder) in _MouseButtons)
		{
			if (ReferenceEquals(holder, macro) && inner.IsHeld(button))
			{
				trace.RecordHeld(new(number, HeldControlKind.MouseButton, (int)button));
			}
		}
	}
}
