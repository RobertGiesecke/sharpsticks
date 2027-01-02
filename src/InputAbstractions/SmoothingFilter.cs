namespace SharpSticks.InputAbstractions;

/// <summary>
/// One number that is smoothed as a <see cref="Smoothing"/> says. It counts the time that passes and not the frames, so it gives the same
/// however often it is asked. Nothing is allocated after it was made.
/// </summary>
/// <remarks>
/// A value counts from the frame in which it came until the next one. So a change moves the output from the following frame on, except
/// where nothing is smoothed.
/// </remarks>
internal sealed class SmoothingFilter
{
	/// <summary>The places that the last moments are divided into, see <see cref="_Places"/>.</summary>
	internal const int Places = 32;

	/// <summary>A spike of the longest time that is ignored touches one place more than this, and so never more than half of them.</summary>
	private const double PlacesPerSpike = 15.0;

	/// <summary>How long it remembers how fast the value has moved.</summary>
	private const double SpeedSeconds = 0.060;

	/// <summary>In full travels per second. From here on, a move is as fast as can be.</summary>
	private const double FastSpeed = 3.0;

	/// <summary>Closer than this, it has arrived. Less than one step of an output axis.</summary>
	private const double Arrived = 1.0 / 65536.0;

	private readonly double _Travel;

	// Only changed between two frames.
	private double _OverSeconds;
	private double _FallingSeconds;
	private double _Follow;
	private double _MostPerSecond;
	private double _PlaceSeconds;

	/// <summary>
	/// What came in the last moments, one value for each place, the oldest at <see cref="_Oldest"/>. Null if no spikes are ignored.
	/// Frames come at no fixed rate, so a place stands for a time and not for a frame.
	/// </summary>
	private double[]? _Places;

	/// <summary>The same in order. Kept so, because to sort them in each frame takes longer.</summary>
	private double[]? _Sorted;
	private int _Oldest;

	// The place that isn't full yet: how much of its time has passed, and the values in it by how long they were there.
	private double _Filled;
	private double _Sum;
	private double _First;
	private bool _IsMixed;

	private double _Raw;
	private double _Target;
	private double _Value;
	private double _Speed;
	private bool _IsSettled;

	/// <param name="smoothing">What to do.</param>
	/// <param name="travel">How far it is from one end to the other.</param>
	public SmoothingFilter(Smoothing smoothing, double travel)
	{
		_Travel = travel;
		Take(smoothing);
	}

	public bool HasStarted { get; private set; }

	/// <summary>Where it is now.</summary>
	public double Value => _Value;

	/// <summary>What came in last.</summary>
	public double Raw => _Raw;

	/// <summary>Whether it stays where it is until another value comes.</summary>
	public bool IsSettled => _IsSettled;

	/// <summary>Uses other settings from now on. It stays where it is. Allocates only if it ignores spikes from now on and didn't before.</summary>
	public void Take(Smoothing smoothing)
	{
		_OverSeconds = smoothing.Over.TotalSeconds;
		_FallingSeconds = (smoothing.Falling ?? smoothing.Over).TotalSeconds;
		_Follow = smoothing.FollowFastMoves;
		_MostPerSecond = smoothing.FullTravel is { Ticks: > 0 } time ? _Travel / time.TotalSeconds : double.PositiveInfinity;
		_IsSettled = false;
		var place = Math.Min(smoothing.IgnoreSpikes.TotalSeconds, Smoothing.LongestSpike.TotalSeconds) / PlacesPerSpike;
		if (place == _PlaceSeconds)
		{
			return;
		}

		_PlaceSeconds = place;
		if (place > 0.0)
		{
			_Places ??= new double[Places];
			_Sorted ??= new double[Places];
		}

		// What is in the places had another time.
		Fill(_Target);
	}

	private void Fill(double value)
	{
		_Places?.AsSpan().Fill(value);
		_Sorted?.AsSpan().Fill(value);
		_Oldest = 0;
		_Filled = 0.0;
	}

	/// <summary>It is here now, and nothing is on its way.</summary>
	public void Start(double value)
	{
		HasStarted = true;
		_Raw = _Target = _Value = value;
		_Speed = 0.0;
		_IsSettled = true;
		Fill(value);
	}

	/// <summary>The next value is where it starts.</summary>
	public void Forget() => HasStarted = false;

	/// <summary>It goes on from here with the next value.</summary>
	public void StartFrom(double value)
	{
		Start(value);
		_IsSettled = false;
	}

	/// <summary>Goes on where another one is. What that one still had to come, this one has as well if it ignores spikes of the same time.</summary>
	public void ContinueFrom(SmoothingFilter other)
	{
		if (!other.HasStarted)
		{
			return;
		}

		Start(other._Value);
		(_Raw, _Target, _Speed, _IsSettled) = (other._Raw, other._Target, other._Speed, false);
		if (_PlaceSeconds > 0.0 && _PlaceSeconds == other._PlaceSeconds)
		{
			other._Places.AsSpan().CopyTo(_Places);
			other._Sorted.AsSpan().CopyTo(_Sorted);
			(_Oldest, _Filled, _Sum, _First, _IsMixed) = (other._Oldest, other._Filled, other._Sum, other._First, other._IsMixed);
		}
		else
		{
			Fill(other._Target);
		}
	}

	/// <param name="raw">What comes in from now on.</param>
	/// <param name="elapsed">The seconds since the last call. The value of then was there all this time.</param>
	/// <returns>Where the output is now.</returns>
	public double Step(double raw, double elapsed)
	{
		if (!HasStarted)
		{
			Start(raw);
			return raw;
		}

		if (_IsSettled && raw == _Raw)
		{
			// Only the speed of the last move goes on fading.
			if (_Speed > 0.0)
			{
				_Speed = elapsed < 1.0 ? _Speed * Math.Exp(-elapsed / SpeedSeconds) : 0.0;
			}

			return _Value;
		}

		if (elapsed > 0.0)
		{
			Pass(elapsed);
		}

		_Raw = raw;
		if (_PlaceSeconds <= 0.0)
		{
			Aim(raw);
		}

		// Nothing to smooth: then it isn't late by a frame either.
		if (_Value != _Target && double.IsPositiveInfinity(_MostPerSecond) && SecondsTo(_Target) <= 0.0)
		{
			_Value = _Target;
		}

		_IsSettled = _Value == _Target && HasOnly(raw);
		return _Value;
	}

	private void Pass(double elapsed)
	{
		// In the middle of this time. So it makes no difference in how many steps it passes.
		var fade = _Speed > 0.0 || _Follow > 0.0 ? Math.Exp(-elapsed / (2.0 * SpeedSeconds)) : 1.0;
		_Speed *= fade;
		if (_Value != _Target)
		{
			var seconds = SecondsTo(_Target);
			var step = seconds > 0.0 ? (_Target - _Value) * -Math.Exp(-elapsed / seconds) + (_Target - _Value) : _Target - _Value;
			var most = _MostPerSecond * elapsed;
			_Value += Math.Clamp(step, -most, most);
			if (Math.Abs(_Target - _Value) < Arrived)
			{
				_Value = _Target;
			}
		}

		_Speed *= fade;
		if (_PlaceSeconds > 0.0)
		{
			FillPlaces(elapsed);
		}
	}

	/// <summary>How softly it goes there.</summary>
	private double SecondsTo(double target) =>
		(target < _Value ? _FallingSeconds : _OverSeconds) * (1.0 - _Follow * Math.Min(1.0, _Speed / FastSpeed));

	private void Aim(double target)
	{
		if (target != _Target)
		{
			_Speed += Math.Abs(target - _Target) / _Travel / SpeedSeconds;
			_Target = target;
		}
	}

	private void FillPlaces(double elapsed)
	{
		if (elapsed >= _PlaceSeconds * (Places + 1))
		{
			Fill(_Raw);
			Aim(_Raw);
			return;
		}

		while (elapsed > 0.0)
		{
			if (_Filled <= 0.0)
			{
				(_First, _IsMixed, _Sum) = (_Raw, false, 0.0);
			}

			_IsMixed |= _First != _Raw;
			var part = Math.Min(elapsed, _PlaceSeconds - _Filled);
			_Sum += _Raw * part;
			_Filled += part;
			elapsed -= part;
			if (_PlaceSeconds - _Filled > _PlaceSeconds * 1e-9)
			{
				return;
			}

			// Exactly the value if it was the only one, so that it can arrive there.
			Push(_IsMixed ? _Sum / _Filled : _First);
			_Filled = 0.0;
		}
	}

	private void Push(double value)
	{
		var sorted = _Sorted.AsSpan();
		var oldest = _Places![_Oldest];
		_Places[_Oldest] = value;
		_Oldest = (_Oldest + 1) % Places;
		if (value != oldest)
		{
			var at = sorted.BinarySearch(oldest);
			while (at < Places - 1 && sorted[at + 1] < value)
			{
				sorted[at] = sorted[++at];
			}

			while (at > 0 && sorted[at - 1] > value)
			{
				sorted[at] = sorted[--at];
			}

			sorted[at] = value;
		}

		// Two are in the middle. Between them it stays where it was: so exactly half of the places can't move it, whether they are higher or lower.
		Aim(Math.Clamp(_Target, sorted[Places / 2 - 1], sorted[Places / 2]));
	}

	private bool HasOnly(double raw) =>
		_PlaceSeconds <= 0.0 || _Sorted![0] == raw && _Sorted[Places - 1] == raw && (_Filled <= 0.0 || !_IsMixed && _First == raw);
}
