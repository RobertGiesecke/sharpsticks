namespace SharpSticks.Tests;

/// <summary>A clock that only moves when a test moves it. Timers ring on the thread that moves it.</summary>
internal sealed class ManualTimers : TimeProvider
{
	private readonly Lock _Gate = new();
	private readonly List<Alarm> _Alarms = [];
	private TimeSpan _Now = FromHours(1);

	public override long TimestampFrequency => TicksPerSecond;

	/// <summary>Runs each time somebody looks at the clock, before it tells the time.</summary>
	public Action? OnLook { get; set; }

	public override long GetTimestamp()
	{
		OnLook?.Invoke();
		return _Now.Ticks;
	}

	public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + _Now;

	/// <summary>How many timers wait.</summary>
	public int Waiting
	{
		get
		{
			lock (_Gate)
			{
				return _Alarms.Count;
			}
		}
	}

	/// <summary>How long until the next timer is due. Null if none waits.</summary>
	public TimeSpan? UntilNext
	{
		get
		{
			lock (_Gate)
			{
				return _Alarms.Count == 0 ? null : _Alarms.Min(static alarm => alarm.Due) - _Now;
			}
		}
	}

	public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
	{
		var alarm = new Alarm(this, () => callback(state));
		alarm.Change(dueTime, period);
		return alarm;
	}

	public void Pass(TimeSpan time)
	{
		List<Alarm> due;
		lock (_Gate)
		{
			_Now += time;
			due = _Alarms.FindAll(alarm => alarm.Due <= _Now);
			_Alarms.RemoveAll(due.Contains);
		}

		foreach (var alarm in due)
		{
			alarm.Ring();
		}
	}

	private sealed class Alarm(ManualTimers clock, Action ring) : ITimer
	{
		public TimeSpan Due { get; private set; }
		public void Ring() => ring();

		public bool Change(TimeSpan dueTime, TimeSpan period)
		{
			lock (clock._Gate)
			{
				clock._Alarms.Remove(this);
				if (dueTime != Timeout.InfiniteTimeSpan)
				{
					Due = clock._Now + dueTime;
					clock._Alarms.Add(this);
				}
			}

			return true;
		}

		public void Dispose()
		{
			lock (clock._Gate)
			{
				clock._Alarms.Remove(this);
			}
		}

		public ValueTask DisposeAsync()
		{
			Dispose();
			return ValueTask.CompletedTask;
		}
	}
}
