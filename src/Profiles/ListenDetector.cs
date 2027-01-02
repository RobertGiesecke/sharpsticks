namespace SharpSticks.Profiles;

/// <summary>What a control has done since a round of listening began, as <c>listen.candidate</c> tells it.</summary>
/// <param name="Round">Goes up with every new start. What belongs to an older one is out of date.</param>
/// <param name="Number">Which candidate of the round, from 1, in the order they reacted.</param>
/// <param name="Control">The device is its place in the list that was listened to.</param>
public readonly record struct ListenCandidate(int Round, int Number, RuntimeControl Control)
{
	/// <summary>For an axis: the largest distance from where it was at first, as a share of its whole travel. It never shrinks.</summary>
	public double? Travel { get; init; }

	/// <summary>For an axis of the mouse, which has no whole travel: how far it went.</summary>
	public long? Counts { get; init; }

	public bool Held { get; init; }
	public int Presses { get; init; }

	/// <summary>It is down, and nobody knows since when: see <see cref="JoystickDevice.StartsSilent"/>. Letting it go makes it a press.</summary>
	public bool Unsure { get; init; }

	/// <summary>When it was pressed last, or when it got as far as it is.</summary>
	public TimeSpan At { get; init; }

	/// <summary>When it was let go last. Before <see cref="At"/>, if it was pressed again since. Null: it never was in this round.</summary>
	public TimeSpan? ReleasedAt { get; init; }
}

/// <summary>
/// Finds the controls that somebody uses, among all that devices report (library design, "Listen rules"). It
/// reports every one and never chooses: one control can trigger others, and a hand on a stick moves its axes
/// a little. Not thread safe.
/// </summary>
/// <remarks>The numbers are starting values. Whether they keep out the noise of real devices has to be tried with them.</remarks>
public sealed class ListenDetector
{
	/// <summary>Where an axis is at first is the average of what it reports in this time.</summary>
	public static readonly TimeSpan BaselineTime = TimeSpan.FromMilliseconds(150);

	/// <summary>An axis has to stay away from there for this long.</summary>
	public static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(30);

	/// <summary>A candidate is reported again at most 20 times a second.</summary>
	public static readonly TimeSpan UpdatePause = TimeSpan.FromMilliseconds(50);

	/// <summary>The share of its travel that an axis has to move.</summary>
	public const double MinTravel = 0.02;

	/// <summary>Or this many times what it moved by itself at first, if that is more.</summary>
	public const double NoiseFactor = 3.0;

	/// <summary>An axis that moves more than this at first is in somebody's hand. Its place is measured again from there.</summary>
	public const double MostNoise = 0.1;

	private sealed class Entry(RuntimeControl control)
	{
		public readonly RuntimeControl Control = control;

		/// <summary>0 until it is a candidate.</summary>
		public int Number;

		public bool IsDue;
		public bool WasSent;
		public TimeSpan SentAt;
		public TimeSpan At;

		// A button, a key or a direction of a hat.
		public bool MustRelease;
		public bool IsHeld;
		public bool IsUnsure;
		public int Presses;
		public TimeSpan? ReleasedAt;

		// An axis.
		public double Sum, Min = double.MaxValue, Max = double.MinValue;
		public int Count;
		public bool HasBaseline;

		/// <summary>When measuring its place began, if that was not at the start of the round.</summary>
		public TimeSpan? MeasuredSince;
		public double Baseline, Limit, Furthest, Travel;
		public TimeSpan? AwaySince;

		// An axis of the mouse.
		public long? First;
		public long Counts;
	}

	private readonly HashSet<RuntimeControlKind> _Accepted;
	private readonly Dictionary<RuntimeControl, Entry> _Entries = [];
	private readonly List<Entry> _Candidates = [];
	private TimeSpan _Start;

	/// <param name="accept">The kinds of controls that are wanted. All others are ignored.</param>
	public ListenDetector(IEnumerable<RuntimeControlKind> accept) => _Accepted = [..accept];

	/// <summary>0 before the first <see cref="Restart"/>.</summary>
	public int Round { get; private set; }

	public bool Accepts(RuntimeControlKind kind) => _Accepted.Contains(kind);

	/// <summary>Forgets everything and begins a round.</summary>
	/// <param name="now">Any clock that only goes forward.</param>
	public void Restart(TimeSpan now)
	{
		Round++;
		_Entries.Clear();
		_Candidates.Clear();
		_Start = now;
	}

	/// <summary>The button was down when the round began, so it has to be let go before it counts.</summary>
	public void Held(RuntimeControl control)
	{
		if (Accepts(control.Kind))
		{
			Of(control).MustRelease = true;
		}
	}

	/// <summary>The button is down in the first report of its device, so it may have been before. It is no press until it is let go.</summary>
	public void Unsure(RuntimeControl control, TimeSpan now)
	{
		if (Accepts(control.Kind) && Of(control) is { IsHeld: false, MustRelease: false } entry)
		{
			(entry.IsHeld, entry.IsUnsure, entry.At) = (true, true, now);
			if (entry.Number == 0)
			{
				Report(entry);
			}

			entry.IsDue = true;
		}
	}

	/// <summary>Where the axis was so far means nothing, see <see cref="JoystickDevice.StartsSilent"/>. Its place is measured from now on.</summary>
	public void Measure(RuntimeControl control, TimeSpan now)
	{
		if (Accepts(control.Kind) && Of(control) is { Number: 0 } entry)
		{
			(entry.HasBaseline, entry.Sum, entry.Count, entry.Min, entry.Max, entry.MeasuredSince, entry.AwaySince, entry.Furthest) = (false, 0.0, 0, double.MaxValue, double.MinValue, now, null, 0.0);
		}
	}

	/// <summary>A button, a key or a direction of a hat is down or up now. Saying the same again changes nothing.</summary>
	public void Button(RuntimeControl control, bool isPressed, TimeSpan now)
	{
		if (!Accepts(control.Kind))
		{
			return;
		}

		var entry = Of(control);
		if (!isPressed)
		{
			entry.MustRelease = false;
			if (entry.IsHeld)
			{
				entry.IsHeld = false;
				entry.IsDue = true;
				entry.ReleasedAt = now;
				if (entry.IsUnsure)
				{
					// A switch that is always on isn't let go by itself, so somebody has used it.
					(entry.IsUnsure, entry.At) = (false, now);
					entry.Presses++;
				}
			}
		}
		else if (entry is { MustRelease: false, IsHeld: false })
		{
			entry.IsHeld = true;
			entry.Presses++;
			entry.At = now;
			Report(entry);
		}
	}

	/// <summary>Where an axis of a joystick is.</summary>
	/// <param name="control">The axis.</param>
	/// <param name="position">From 0 at one end of its travel to 1 at the other.</param>
	/// <param name="now">The clock of <see cref="Restart"/>.</param>
	public void Axis(RuntimeControl control, double position, TimeSpan now)
	{
		if (!Accepts(control.Kind))
		{
			return;
		}

		var entry = Of(control);
		if (!entry.HasBaseline)
		{
			var isMeasuring = now - (entry.MeasuredSince ?? _Start) < BaselineTime;
			// What it does after that time is a move, also if nobody could look in between because the PC is busy.
			if (isMeasuring && entry.Count > 0 && Math.Max(entry.Max, position) - Math.Min(entry.Min, position) > MostNoise)
			{
				// Taken for noise, it would keep the axis from ever being heard in this round.
				(entry.Sum, entry.Count, entry.Min, entry.Max, entry.MeasuredSince) = (0.0, 0, double.MaxValue, double.MinValue, now);
			}

			// A device that has sent nothing in that time starts from where it is.
			if (isMeasuring || entry.Count == 0)
			{
				entry.Sum += position;
				entry.Count++;
				entry.Min = Math.Min(entry.Min, position);
				entry.Max = Math.Max(entry.Max, position);
				if (isMeasuring)
				{
					return;
				}
			}

			entry.HasBaseline = true;
			entry.Baseline = entry.Sum / entry.Count;
			entry.Limit = Math.Max(MinTravel, NoiseFactor * (entry.Max - entry.Min));
		}

		var distance = Math.Abs(position - entry.Baseline);
		if (entry.Number > 0)
		{
			if (distance > entry.Travel)
			{
				(entry.Travel, entry.At, entry.IsDue) = (distance, now, true);
			}
		}
		else if (distance <= entry.Limit)
		{
			// A single jump is noise too.
			(entry.AwaySince, entry.Furthest) = (null, 0);
		}
		else
		{
			entry.AwaySince ??= now;
			entry.Furthest = Math.Max(entry.Furthest, distance);
			if (now - entry.AwaySince >= HoldTime)
			{
				(entry.Travel, entry.At) = (entry.Furthest, now);
				Report(entry);
			}
		}
	}

	/// <summary>How far an axis of the mouse has gone in all, by the device's own count.</summary>
	public void Counts(RuntimeControl control, long total, TimeSpan now)
	{
		if (!Accepts(control.Kind))
		{
			return;
		}

		var entry = Of(control);
		entry.First ??= total;
		var counts = Math.Abs(total - entry.First.Value);
		if (counts > entry.Counts)
		{
			(entry.Counts, entry.At) = (counts, now);
			if (entry.Number > 0)
			{
				entry.IsDue = true;
			}
			else
			{
				Report(entry);
			}
		}
	}

	/// <summary>Adds the candidates that are new or have changed, each at most as often as <see cref="UpdatePause"/> allows. The last state always follows.</summary>
	public void Collect(TimeSpan now, List<ListenCandidate> due)
	{
		foreach (var entry in _Candidates)
		{
			if (!entry.IsDue || entry.WasSent && now - entry.SentAt < UpdatePause)
			{
				continue;
			}

			(entry.IsDue, entry.WasSent, entry.SentAt) = (false, true, now);
			due.Add(new(Round, entry.Number, entry.Control)
			{
				Travel = entry.Control.Kind == RuntimeControlKind.Axis ? Math.Min(entry.Travel, 1.0) : null,
				Counts = entry.Control.Kind == RuntimeControlKind.MouseAxis ? entry.Counts : null,
				Held = entry.IsHeld,
				Presses = entry.Presses,
				Unsure = entry.IsUnsure,
				At = entry.At,
				ReleasedAt = entry.ReleasedAt,
			});
		}
	}

	private void Report(Entry entry)
	{
		_Candidates.Add(entry);
		entry.Number = _Candidates.Count;
		entry.IsDue = true;
	}

	private Entry Of(RuntimeControl control)
	{
		if (!_Entries.TryGetValue(control, out var entry))
		{
			_Entries[control] = entry = new(control);
		}

		return entry;
	}
}
