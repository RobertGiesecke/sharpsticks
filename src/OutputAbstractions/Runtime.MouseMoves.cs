namespace SharpSticks.OutputAbstractions;

// Buttons that move the mouse steadily. A runtime without one pays one check in each frame.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	private sealed class MouseMoveSink(double x, double y) : IButtonStateSink
	{
		public double X => x;
		public double Y => y;
		public bool IsDown { get; private set; }
		public void SetButtonState(bool pressed) => IsDown = pressed;
	}

	private MouseMoveSink[]? _MouseMoves;

	/// <summary>In pixels for each second, since the last frame.</summary>
	private double _MouseSpeedX;

	private double _MouseSpeedY;

	/// <summary>What was less than a pixel, for the next frame.</summary>
	private double _MouseRestX;

	private double _MouseRestY;
	private long _MouseMovedAt;

	IButtonStateSink IButtonSinkContext.CreateMouseMoveSink(double x, double y)
	{
		var sink = new MouseMoveSink(x, y);
		_FrameRequest ??= new();
		_MouseMoves = [..(_MouseMoves ?? []), sink];
		return sink;
	}

	/// <summary>After the buttons. The time since the last frame belongs to what was held then.</summary>
	private void StepMouseMoves(MouseMoveSink[] moves)
	{
		var now = _Time.GetTimestamp();
		if (_MouseSpeedX != 0.0 || _MouseSpeedY != 0.0)
		{
			var elapsed = (now - _MouseMovedAt) / (double)_Time.Frequency;
			_MouseRestX += _MouseSpeedX * elapsed;
			_MouseRestY += _MouseSpeedY * elapsed;
			var (x, y) = ((int)_MouseRestX, (int)_MouseRestY);
			_MouseRestX -= x;
			_MouseRestY -= y;
			if (x != 0 || y != 0)
			{
				_InputSynthesizer?.MoveMouseRelative(x, y);
			}
		}

		_MouseMovedAt = now;
		_MouseSpeedX = 0.0;
		_MouseSpeedY = 0.0;
		var isDown = false;
		foreach (var move in moves)
		{
			if (move.IsDown)
			{
				_MouseSpeedX += move.X;
				_MouseSpeedY += move.Y;
				isDown = true;
			}
		}

		if (isDown)
		{
			_FrameRequest!.IsWanted = true;
		}
		else
		{
			_MouseRestX = 0.0;
			_MouseRestY = 0.0;
		}
	}

	/// <summary>For a pause: the time in it moves nothing.</summary>
	private void StopMouseMoves()
	{
		_MouseSpeedX = 0.0;
		_MouseSpeedY = 0.0;
	}
}