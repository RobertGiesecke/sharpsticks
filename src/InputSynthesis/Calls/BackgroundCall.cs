namespace SharpSticks.InputSynthesis.Calls;

/// <summary>
/// A call that does its work on a thread of the pool. Starting it allocates nothing and waits for nobody. What is asked for while it
/// still works ends the work and begins it anew.
/// </summary>
public abstract class BackgroundCall : IPreparedCall, IThreadPoolWorkItem
{
	private readonly Lock _WorkGate = new();

	/// <summary>Each start has a number. This is the last one.</summary>
	private int _Wanted;

	/// <summary>The last one that is over.</summary>
	private int _Done;

	/// <summary>This one and all before it are to end.</summary>
	private int _Cancelled;

	/// <summary>1 while a thread has it, or is about to.</summary>
	private int _IsTaken;

	private bool _IsReady;
	private volatile bool _IsClosed;
	private volatile string? _Problem;

	/// <summary>Set when the work has to look at <see cref="IsOver"/>.</summary>
	protected AutoResetEvent Changed { get; } = new(false);

	public string? Problem
	{
		get => _Problem;
		protected set => _Problem = value;
	}

	public bool IsRunning => Volatile.Read(ref _Done) != Volatile.Read(ref _Wanted);

	/// <summary>Lets <see cref="GetReady"/> run now, so that the first start takes no longer than the others and what is missing is known at once.</summary>
	/// <returns>This one.</returns>
	public BackgroundCall BeginReady()
	{
		if (Interlocked.Exchange(ref _IsTaken, 1) == 0)
		{
			ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
		}

		return this;
	}

	public void Start()
	{
		if (_IsClosed)
		{
			return;
		}

		// Only the frame loop starts something.
		Volatile.Write(ref _Wanted, _Wanted + 1);
		if (Interlocked.Exchange(ref _IsTaken, 1) == 0)
		{
			ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
		}
		else
		{
			Changed.Set();
		}
	}

	public void Cancel()
	{
		Volatile.Write(ref _Cancelled, Volatile.Read(ref _Wanted));
		if (!_IsClosed)
		{
			Changed.Set();
		}
	}

	void IThreadPoolWorkItem.Execute()
	{
		lock (_WorkGate)
		{
			if (!_IsReady && !_IsClosed)
			{
				_IsReady = true;
				Try(GetReady);
			}
		}

		while (true)
		{
			var number = Volatile.Read(ref _Wanted);
			if (number != Volatile.Read(ref _Done))
			{
				lock (_WorkGate)
				{
					DoWork(number);
				}

				Volatile.Write(ref _Done, number);
				continue;
			}

			// A start that comes before this line is seen after it, and one after it queues the work again.
			Interlocked.Exchange(ref _IsTaken, 0);
			if (Volatile.Read(ref _Wanted) == number || Interlocked.Exchange(ref _IsTaken, 1) != 0)
			{
				return;
			}
		}
	}

	private void DoWork(int number)
	{
		if (!IsOver(number))
		{
			Try(() => Work(number));
		}
	}

	private void Try(Action action)
	{
		try
		{
			action();
			Problem = null;
		}
		// Whatever it is, the profile goes on without it, and the user reads why.
		catch (Exception exception)
		{
			Problem = exception.Message;
		}
	}

	/// <summary>Whether the work with this number has to end: it was cancelled, started anew, or the setup has ended.</summary>
	protected bool IsOver(int number) => _IsClosed || Volatile.Read(ref _Wanted) != number || number - Volatile.Read(ref _Cancelled) <= 0;

	/// <summary>Once, before the first work: reads what it needs, and finds out whether it can work at all. An exception becomes the <see cref="Problem"/>.</summary>
	protected virtual void GetReady()
	{
	}

	/// <summary>Does it, and returns when it is through or <see cref="IsOver"/>. An exception becomes the <see cref="Problem"/>.</summary>
	protected abstract void Work(int number);

	/// <summary>After the last work.</summary>
	protected virtual void Close()
	{
	}

	public void Dispose()
	{
		if (_IsClosed)
		{
			return;
		}

		_IsClosed = true;
		Changed.Set();
		// The work ends within a moment now.
		lock (_WorkGate)
		{
			Close();
		}
	}
}

/// <summary>A call that can't be done here, and says why.</summary>
public sealed class ImpossibleCall(string problem) : IPreparedCall
{
	public bool IsRunning => false;
	public string? Problem => problem;

	public void Start()
	{
	}

	public void Cancel()
	{
	}

	public void Dispose()
	{
	}
}