using System.Runtime.ExceptionServices;

namespace SharpSticks.InputAbstractions;

/// <summary>The clients that one user has opened, such as a runtime. It gives them back at its end.</summary>
internal sealed class OpenConnections : IDisposable, IConnectionContext
{
	private readonly Lock _Gate = new();
	private readonly Dictionary<Connection, SharedClient> _Held = [];
	private bool _IsClosed;

	public TClient Open<TClient>(Connection<TClient> connection) where TClient : class, IDisposable
	{
		ArgumentNullException.ThrowIfNull(connection);
		lock (_Gate)
		{
			ObjectDisposedException.ThrowIf(_IsClosed, this);
			if (!_Held.TryGetValue(connection, out var shared))
			{
				shared = SharedClient.Take(connection, this);
				_Held.Add(connection, shared);
			}

			return (TClient)shared.Client;
		}
	}

	/// <summary>Those that can say how they are.</summary>
	public ImmutableArray<(object Part, IReportsProblem Reporter)> Reporters
	{
		get
		{
			lock (_Gate)
			{
				return [..from held in _Held where held.Value.Client is IReportsProblem select ((object)held.Key, (IReportsProblem)held.Value.Client)];
			}
		}
	}

	/// <summary>One that can't be closed must not keep the others open.</summary>
	public void Dispose()
	{
		SharedClient[] held;
		lock (_Gate)
		{
			_IsClosed = true;
			held = [.._Held.Values];
			_Held.Clear();
		}

		Exception? first = null;
		foreach (var client in held)
		{
			try
			{
				client.GiveBack();
			}
			catch (Exception exception)
			{
				first ??= exception;
			}
		}

		if (first is not null)
		{
			ExceptionDispatchInfo.Throw(first);
		}
	}

	/// <summary>One client for everybody in this process who has equal settings.</summary>
	private sealed class SharedClient(Connection connection)
	{
		private static readonly Lock _AllGate = new();
		private static readonly Dictionary<Connection, SharedClient> _All = [];

		/// <summary>Held while the client is made and closed, so that there are never two at the same time. Taken before <see cref="_AllGate"/>.</summary>
		private readonly Lock _ClientGate = new();

		/// <summary>Under <see cref="_AllGate"/>.</summary>
		private int _Users;

		private IDisposable? _Client;

		/// <summary>Only for who has taken it.</summary>
		public IDisposable Client => _Client!;

		public static SharedClient Take(Connection connection, IConnectionContext context)
		{
			SharedClient? shared;
			lock (_AllGate)
			{
				if (!_All.TryGetValue(connection, out shared))
				{
					shared = new(connection);
					_All.Add(connection, shared);
				}

				shared._Users++;
			}

			try
			{
				lock (shared._ClientGate)
				{
					shared._Client ??= shared.Create(context);
				}

				return shared;
			}
			catch
			{
				shared.GiveBack();
				throw;
			}
		}

		public void GiveBack()
		{
			lock (_ClientGate)
			{
				lock (_AllGate)
				{
					if (--_Users > 0)
					{
						return;
					}
				}

				var client = _Client;
				_Client = null;
				try
				{
					client?.Dispose();
				}
				finally
				{
					lock (_AllGate)
					{
						// Somebody may have come in the meantime. That one waits, and makes a new client.
						if (_Users == 0)
						{
							_All.Remove(connection);
						}
					}
				}
			}
		}

		private IDisposable Create(IConnectionContext context) =>
			connection.CreateClient(context) ?? throw new InvalidOperationException($"{connection.GetType().Name} has made no client.");
	}
}
