using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.Testing;

/// <summary>
/// In-memory <see cref="IInputSynthesizer"/> for deterministic tests: records
/// every synthesized event in order and counts <see cref="Flush"/> calls, so a
/// test can assert exactly what a macro emitted without touching the OS.
/// </summary>
public sealed class FakeInputSynthesizer : IInputSynthesizer
{
	public enum EventKind
	{
		KeyDown,
		KeyUp,
		MouseButtonDown,
		MouseButtonUp,
		MouseMove,
		MouseMoveAbsolute,
		Scroll,
	}

	/// <summary>
	/// One synthesized event. For <see cref="EventKind.MouseMove"/>, <see cref="Dx"/>/<see cref="Dy"/>
	/// are the pixel delta. For <see cref="EventKind.MouseMoveAbsolute"/>, <see cref="X"/>/<see cref="Y"/>
	/// are the normalized [0,1] position. For <see cref="EventKind.Scroll"/>, <see cref="Dy"/> is the
	/// vertical amount, <see cref="Dx"/> the horizontal amount, in <see cref="Unit"/>.
	/// </summary>
	public readonly record struct Event(
		EventKind Kind,
		Key Key = default,
		OutputMouseButton MouseButton = default,
		int Dx = 0,
		int Dy = 0,
		MouseScrollUnit Unit = default,
		double X = 0,
		double Y = 0);

	private readonly List<Event> _Events = [];

	public IReadOnlyList<Event> Events => _Events;
	public int FlushCount { get; private set; }

	/// <summary>Forgets what was sent so far.</summary>
	public void Clear() => _Events.Clear();

	public void KeyDown(Key key) => _Events.Add(new(EventKind.KeyDown, Key: key));
	public void KeyUp(Key key) => _Events.Add(new(EventKind.KeyUp, Key: key));
	public void MouseButtonDown(OutputMouseButton button) => _Events.Add(new(EventKind.MouseButtonDown, MouseButton: button));
	public void MouseButtonUp(OutputMouseButton button) => _Events.Add(new(EventKind.MouseButtonUp, MouseButton: button));
	public void MoveMouseRelative(int dx, int dy) => _Events.Add(new(EventKind.MouseMove, Dx: dx, Dy: dy));
	public void MoveMouseAbsolute(double x, double y) => _Events.Add(new(EventKind.MouseMoveAbsolute, X: x, Y: y));
	public void Scroll(int vertical, int horizontal, MouseScrollUnit unit = MouseScrollUnit.Notch) =>
		_Events.Add(new(EventKind.Scroll, Dx: horizontal, Dy: vertical, Unit: unit));
	public void Flush() => FlushCount++;
}
