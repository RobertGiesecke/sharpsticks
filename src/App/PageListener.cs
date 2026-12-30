using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SharpSticks.App;

/// <summary>One connection, and when it was used last.</summary>
internal sealed class PageGuest(Socket socket)
{
	private long _UsedAt = Stopwatch.GetTimestamp();
	private volatile bool _IsKnown;

	public Socket Socket => socket;

	/// <summary>It has shown the key. Its connection is never closed for another one.</summary>
	public bool IsKnown
	{
		get => _IsKnown;
		set => _IsKnown = value;
	}

	/// <summary>In ticks of <see cref="Stopwatch"/>.</summary>
	public long UsedAt => Volatile.Read(ref _UsedAt);

	public void Use() => Volatile.Write(ref _UsedAt, Stopwatch.GetTimestamp());
}

/// <summary>
/// Listens on one port for programs on this PC only. A browser may take either address for "localhost", so it has both:
/// with only one of them, another program could answer on the other.
/// </summary>
internal sealed class PageListener : IDisposable
{
	/// <summary>
	/// A browser has up to six for files and one for each open editor. When there are more, the one goes that was not used for
	/// the longest time. Anybody on this PC can connect without the key, and must not be able to keep the user out. A page from
	/// elsewhere can make a browser open about 300, so it never gets that far.
	/// </summary>
	internal const int MaxConnections = 1024;

	private readonly TcpListener[] _Listeners;
	private readonly HashSet<PageGuest> _Open = [];
	private bool _IsClosed;

	private PageListener(TcpListener[] listeners) => _Listeners = listeners;

	/// <summary>See <see cref="MaxConnections"/>.</summary>
	public int Limit { get; init; } = MaxConnections;

	/// <exception cref="SocketException">The port can't be used.</exception>
	public static PageListener Start(int port, int limit = MaxConnections)
	{
		var first = StartOne(IPAddress.Loopback, port);
		if (!Socket.OSSupportsIPv6)
		{
			return new([first]) { Limit = limit };
		}

		try
		{
			return new([first, StartOne(IPAddress.IPv6Loopback, port)]) { Limit = limit };
		}
		catch (SocketException exception) when (exception.SocketErrorCode is SocketError.AddressNotAvailable or SocketError.AddressFamilyNotSupported)
		{
			// IPv6 is switched off, so nobody else can have that address either.
			return new([first]) { Limit = limit };
		}
		catch
		{
			first.Dispose();
			throw;
		}
	}

	private static TcpListener StartOne(IPAddress address, int port)
	{
		var listener = new TcpListener(address, port);
		try
		{
			if (OperatingSystem.IsWindows())
			{
				// No other program can listen on it as well.
				listener.ExclusiveAddressUse = true;
			}

			listener.Start();
			return listener;
		}
		catch
		{
			listener.Dispose();
			throw;
		}
	}

	/// <summary>Takes connections, until the end.</summary>
	/// <param name="serve">Talks to one browser. The connection is closed after it.</param>
	/// <returns>Done when none is taken anymore.</returns>
	public Task Serve(Func<PageGuest, Task> serve) => Task.WhenAll(_Listeners.Select(listener => AcceptAsync(listener, serve)));

	private async Task AcceptAsync(TcpListener listener, Func<PageGuest, Task> serve)
	{
		while (!Volatile.Read(ref _IsClosed))
		{
			Socket socket;
			try
			{
				socket = await listener.AcceptSocketAsync().ConfigureAwait(false);
			}
			catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
			{
				return;
			}
			catch (SocketException exception) when (exception.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
			{
				// Whoever it was went away already. The next one doesn't wait for that.
				continue;
			}
			catch (SocketException)
			{
				// There are no sockets left for a moment.
				await Task.Delay(20).ConfigureAwait(false);
				continue;
			}

			var guest = new PageGuest(socket);
			if (Add(guest))
			{
				_ = Task.Run(() => ServeAsync(guest, serve));
			}
			else
			{
				socket.Dispose();
			}
		}
	}

	/// <returns>False if there is no room, and nobody who could go for it.</returns>
	private bool Add(PageGuest guest)
	{
		PageGuest? longest = null;
		lock (_Open)
		{
			if (_IsClosed)
			{
				return false;
			}

			if (_Open.Count >= Limit)
			{
				longest = _Open.Where(static one => !one.IsKnown).MinBy(static one => one.UsedAt);
				if (longest is null)
				{
					return false;
				}

				_Open.Remove(longest);
			}

			_Open.Add(guest);
		}

		// Whoever serves it notices that and ends.
		longest?.Socket.Dispose();
		return true;
	}

	private async Task ServeAsync(PageGuest guest, Func<PageGuest, Task> serve)
	{
		try
		{
			await serve(guest).ConfigureAwait(false);
		}
		finally
		{
			lock (_Open)
			{
				_Open.Remove(guest);
			}

			guest.Socket.Dispose();
		}
	}

	/// <summary>Ends the open connections too.</summary>
	public void Dispose()
	{
		PageGuest[] open;
		lock (_Open)
		{
			Volatile.Write(ref _IsClosed, true);
			open = [.._Open];
		}

		foreach (var listener in _Listeners)
		{
			listener.Dispose();
		}

		foreach (var guest in open)
		{
			guest.Socket.Dispose();
		}
	}
}