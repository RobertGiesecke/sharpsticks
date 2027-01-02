using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.InputAbstractions;

/// <summary>The common directions of a <see cref="MouseMoveTarget"/>, clockwise.</summary>
public enum MouseMoveDirection
{
	Up,
	UpRight,
	Right,
	DownRight,
	Down,
	DownLeft,
	Left,
	UpLeft,
}

/// <summary>Moves the mouse steadily for as long as a button is held. Two at once add up, so up and right together go diagonally.</summary>
public sealed record MouseMoveTarget : ButtonTarget
{
	/// <summary>In degrees, clockwise: 0 is up, 90 is right.</summary>
	public required double Direction { get; init; }

	/// <param name="direction">Where to.</param>
	/// <param name="speed">In pixels for each second.</param>
	public static MouseMoveTarget Towards(MouseMoveDirection direction, double speed = 500.0) => new() { Direction = 45.0 * (int)direction, Speed = speed };

	/// <summary>In pixels for each second. The same in every direction, also diagonally.</summary>
	public double Speed { get; init; } = 500.0;

	internal override bool IsOfExtension => false;

	/// <summary>To the right and down, in pixels for each second.</summary>
	internal (double X, double Y) Velocity
	{
		get
		{
			var (sin, cos) = Math.SinCos(Direction * Math.PI / 180.0);
			return (Exact(sin) * Speed, -Exact(cos) * Speed);

			// Straight to the right must not move the mouse up by a tiny bit.
			static double Exact(double share) => Math.Abs(share) < 1e-9 ? 0.0 : share;
		}
	}

	public override IButtonStateSink CreateRuntimeSink(IButtonSinkContext context)
	{
		RequireSynthesizer(context);
		var (x, y) = Velocity;
		return context.CreateMouseMoveSink(x, y);
	}
}