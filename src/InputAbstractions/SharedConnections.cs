namespace SharpSticks.InputAbstractions;

/// <summary>
/// Opens something once for all who need it, such as the connection to a device, and closes it when the last of them is done.
/// Keep it in a static field: then all outputs and sources of a program share it, also those of a version of the profile
/// that is just being replaced.
/// </summary>
/// <param name="open">Opens the one for a key. If it throws, whoever asked gets the exception, and the next one tries again.</param>
/// <typeparam name="TKey">Says which one it is, such as the path of the device.</typeparam>
/// <typeparam name="T">What is shared.</typeparam>
public sealed class SharedConnections<TKey, T>(Func<TKey, T> open)
	where TKey : notnull
	where T : class, IDisposable
{
	private readonly Dictionary<TKey, Entry> _Open = [];

	/// <summary>The one for this key, opened now if nobody has it yet. Dispose what you get when you are done with it.</summary>
	public SharedConnection<T> Open(TKey key)
	{
		// Also held while one is opened or closed: nobody may open a device that is just being closed.
		lock (_Open)
		{
			if (!_Open.TryGetValue(key, out var entry))
			{
				_Open[key] = entry = new(open(key));
			}

			entry.Users++;
			return new(entry.Value, () => Leave(key, entry));
		}
	}

	private void Leave(TKey key, Entry entry)
	{
		lock (_Open)
		{
			if (--entry.Users == 0)
			{
				_Open.Remove(key);
				entry.Value.Dispose();
			}
		}
	}

	private sealed class Entry(T value)
	{
		public T Value { get; } = value;
		public int Users { get; set; }
	}
}

/// <summary>One user's hold on something from <see cref="SharedConnections{TKey, T}"/>.</summary>
public sealed class SharedConnection<T> : IDisposable
	where T : class, IDisposable
{
	private Action? _Leave;

	internal SharedConnection(T value, Action leave) => (Value, _Leave) = (value, leave);

	/// <summary>Not to be disposed. That happens when nobody has it anymore.</summary>
	public T Value { get; }

	/// <summary>Only the first call counts.</summary>
	public void Dispose() => Interlocked.Exchange(ref _Leave, null)?.Invoke();
}
