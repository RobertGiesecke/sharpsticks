namespace SharpSticks.Profiles;

/// <summary>
/// Between the editor connections and the profiles that send live values: the one that runs, and those that
/// are only watched. Connections come and go without the profile, and the profile restarts without them, so
/// both are kept here.
/// </summary>
/// <remarks>
/// A profile is asked for everything any connection wants from it, as often as the fastest one wants it,
/// and all these connections get all of its messages. Sorting them out would mean parsing each one; a page
/// ignores routes that it doesn't show. Each question has a number, and its answer begins with a <see cref="LiveLayout"/> of
/// that number, so a page that comes later isn't confused by what is still on its way. A profile id is a
/// <see cref="WatchKey"/> everywhere here.
/// </remarks>
/// <param name="revision">The current revision of a profile's file.</param>
public sealed class TelemetryHub(Func<string, int> revision) : IProfileTelemetry
{
	private sealed record Subscriber(string ProfileId, ImmutableArray<string> Routes, int MaxHz, Action<string> Send, TelemetrySink SendLive, bool Controls, ImmutableArray<string> Extensions, long Number);

	private readonly Lock _Gate = new();
	private readonly Dictionary<object, Subscriber> _Subscribers = new(ReferenceEqualityComparer.Instance);
	private readonly List<RunningProfile> _Running = [];

	/// <summary>By profile id, why there are no values. Only of profiles that an editor wants values of.</summary>
	private readonly Dictionary<string, WatchObstacle> _Obstacles = new(ProfileIds.Comparer);

	/// <summary>The profiles for which an editor waits to hear whether another try has helped.</summary>
	private readonly HashSet<string> _Retried = new(ProfileIds.Comparer);

	/// <summary>Goes up with each subscription.</summary>
	private long _LastNumber;

	/// <summary>Goes up with each question to any profile.</summary>
	private uint _LastQuestion;

	/// <summary>The profile's end of the hub, for as long as its process runs. Disposing it says that it has ended.</summary>
	public sealed class RunningProfile : IDisposable
	{
		private readonly TelemetryHub _Hub;
		internal readonly string ProfileId;

		/// <summary>The revision of the profile's file that the values are about.</summary>
		public int Revision { get; internal set; }

		internal readonly Action<string> Ask;

		/// <summary>Replaced as a whole, so that messages don't have to take the lock.</summary>
		internal volatile TelemetrySink[] Receivers = [];

		internal bool IsWatched;

		internal RunningProfile(TelemetryHub hub, string profileId, int revision, Action<string> ask)
		{
			_Hub = hub;
			ProfileId = profileId;
			Revision = revision;
			Ask = ask;
		}

		/// <summary>Passes a message from the profile on to the editors, as it is.</summary>
		public void Publish(ReadOnlySpan<byte> message)
		{
			foreach (var send in Receivers)
			{
				send(message);
			}
		}

		/// <summary>The process goes on with the current state of the profile's file, and is asked for the values of that.</summary>
		/// <param name="reload">Tells the process. What it is asked before that is about the old state. It must not block.</param>
		public void Renew(Action reload) => _Hub.Renew(this, reload);

		public void Dispose() => _Hub.End(this);
	}

	/// <summary>
	/// An editor has subscribed, also if only to other routes, or has gone. Raised on the thread of the
	/// connection, which must not be held up.
	/// </summary>
	public event Action? SubscriptionsChanged;

	/// <summary>An editor asks to try a profile again that couldn't be watched. Raised as <see cref="SubscriptionsChanged"/> is.</summary>
	public event Action<string>? RetryWanted;

	/// <summary>The profiles that an editor wants values of, whether or not they run. The one that was asked for last comes first.</summary>
	public ImmutableArray<string> Wanted
	{
		get
		{
			lock (_Gate)
			{
				return [.._Subscribers.Values.OrderByDescending(static subscriber => subscriber.Number).Select(static subscriber => subscriber.ProfileId).Distinct(ProfileIds.Comparer)];
			}
		}
	}

	/// <summary>A profile runs now. If an editor waits for its values already, it is asked for them at once.</summary>
	/// <param name="profileId">Its id.</param>
	/// <param name="ask">Sends a <see cref="TelemetryWatch"/> line to the profile. It must not block.</param>
	/// <param name="revision">Of the file that its process has read. Null: the current one.</param>
	public RunningProfile Start(string profileId, Action<string> ask, int? revision = null)
	{
		var running = new RunningProfile(this, profileId, revision ?? RevisionOf(profileId), ask);
		lock (_Gate)
		{
			_Running.Add(running);
			Update(profileId);
			_Retried.Remove(profileId);
			if (_Obstacles.Remove(profileId))
			{
				Tell(profileId, null);
			}
		}

		return running;
	}

	/// <summary>
	/// Tells the editors that wait for the values of a profile why there are none, also those that ask later. It holds
	/// until the profile starts.
	/// </summary>
	public void Report(string profileId, WatchObstacle obstacle)
	{
		lock (_Gate)
		{
			if (_Running.Exists(running => ProfileIds.Comparer.Equals(running.ProfileId, profileId))
			    || !_Subscribers.Values.Any(subscriber => ProfileIds.Comparer.Equals(subscriber.ProfileId, profileId)))
			{
				return;
			}

			var isRetried = _Retried.Remove(profileId);
			if (!isRetried && _Obstacles.GetValueOrDefault(profileId) == obstacle)
			{
				return;
			}

			_Obstacles[profileId] = obstacle;
			Tell(profileId, obstacle, isRetried);
		}
	}

	/// <summary>Nothing is applied on a branch that doesn't run, so it has no revisions.</summary>
	private int RevisionOf(string key) => WatchKey.Split(key) is (var profileId, null) ? revision(profileId) : 0;

	private void Tell(string profileId, WatchObstacle? obstacle, bool isRetried = false)
	{
		var line = WatchObstacle.ToLine(profileId, obstacle, isRetried);
		foreach (var subscriber in _Subscribers.Values.Where(subscriber => ProfileIds.Comparer.Equals(subscriber.ProfileId, profileId)))
		{
			subscriber.Send(line);
		}
	}

	/// <summary>Nobody waits for the profile anymore, and until somebody does again, the reason may be another one.</summary>
	private void ForgetObstacle(string profileId)
	{
		if (!_Subscribers.Values.Any(subscriber => ProfileIds.Comparer.Equals(subscriber.ProfileId, profileId)))
		{
			_Obstacles.Remove(profileId);
			_Retried.Remove(profileId);
		}
	}

	public void Retry(string profileId)
	{
		lock (_Gate)
		{
			if (!_Obstacles.ContainsKey(profileId))
			{
				return;
			}

			_Retried.Add(profileId);
		}

		RetryWanted?.Invoke(profileId);
	}

	private void Renew(RunningProfile running, Action reload)
	{
		var number = RevisionOf(running.ProfileId);
		lock (_Gate)
		{
			running.Revision = number;
			reload();
			Update(running);
		}
	}

	private void End(RunningProfile running)
	{
		lock (_Gate)
		{
			running.Receivers = [];
			_Running.Remove(running);
		}
	}

	public void Subscribe(object receiver, string profileId, ImmutableArray<string> routes, int maxHz, Action<string> send, TelemetrySink sendLive, bool controls = false, ImmutableArray<string> extensions = default)
	{
		lock (_Gate)
		{
			_Subscribers.Remove(receiver, out var old);
			if (controls || !routes.IsEmpty || !extensions.IsDefaultOrEmpty)
			{
				_Subscribers[receiver] = new(profileId, routes, maxHz, send, sendLive, controls, extensions.OrEmpty(), ++_LastNumber);
			}

			if (old is not null && !ProfileIds.Comparer.Equals(old.ProfileId, profileId))
			{
				Update(old.ProfileId);
				ForgetObstacle(old.ProfileId);
			}

			Update(profileId);
			ForgetObstacle(profileId);
			if (_Obstacles.TryGetValue(profileId, out var obstacle) && _Subscribers.ContainsKey(receiver))
			{
				send(WatchObstacle.ToLine(profileId, obstacle));
			}
		}

		SubscriptionsChanged?.Invoke();
	}

	public void Unsubscribe(object receiver)
	{
		lock (_Gate)
		{
			if (!_Subscribers.Remove(receiver, out var old))
			{
				return;
			}

			Update(old.ProfileId);
			ForgetObstacle(old.ProfileId);
		}

		SubscriptionsChanged?.Invoke();
	}

	/// <summary>Also asks again if nothing seems to have changed: a new page needs the values that don't move.</summary>
	private void Update(string profileId)
	{
		foreach (var running in _Running)
		{
			if (ProfileIds.Comparer.Equals(running.ProfileId, profileId))
			{
				Update(running);
			}
		}
	}

	private void Update(RunningProfile running)
	{
		Subscriber[] subscribers =
		[
			.._Subscribers.Values.Where(subscriber => ProfileIds.Comparer.Equals(subscriber.ProfileId, running.ProfileId)),
		];
		// First the receivers, then the question, so that the answer finds them.
		running.Receivers = [..subscribers.Select(static subscriber => subscriber.SendLive)];
		if (subscribers.Length == 0 && !running.IsWatched)
		{
			return;
		}

		running.IsWatched = subscribers.Length > 0;
		var (profileId, branch) = WatchKey.Split(running.ProfileId);
		running.Ask(new TelemetryWatch
		{
			Number = ++_LastQuestion,
			Profile = profileId,
			Branch = branch,
			Routes = [..subscribers.SelectMany(static subscriber => subscriber.Routes).Distinct(ProfileIds.Comparer)],
			MaxHz = subscribers.Length > 0 ? subscribers.Max(static subscriber => subscriber.MaxHz) : 1,
			Revision = running.Revision,
			Controls = subscribers.Any(static subscriber => subscriber.Controls),
			Extensions = [..subscribers.SelectMany(static subscriber => subscriber.Extensions).Distinct(ProfileIds.Comparer)],
		}.ToLine());
	}
}
