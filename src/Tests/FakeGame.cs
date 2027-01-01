using System.Collections.Concurrent;

namespace SharpSticks.Tests;

/// <summary>
/// A game that extensions could read, without one: a test says what it reports. Each test takes a name of its own, because
/// a profile can only name the game.
/// </summary>
internal sealed class FakeGame
{
	private static readonly ConcurrentDictionary<string, FakeGame> _Games = new();

	public static FakeGame Named(string name) => _Games.GetOrAdd(name, static _ => new());

	private readonly Lock _Gate = new();
	private readonly List<OutsideSignal> _Listeners = [];
	private volatile bool _HasData = true;
	private volatile string? _Problem;
	private double _Lever;

	/// <summary>Everything that happened to the connections, in order: "open 1", "close 1".</summary>
	public List<string> Log { get; } = [];

	/// <summary>How many runtime objects are connected now.</summary>
	public int Open { get; private set; }

	/// <summary>How often a connection was made.</summary>
	public int Opened { get; private set; }

	/// <summary>How often a frame asked for a value.</summary>
	public int Reads;

	/// <summary>Null, or what asking for the text ends with.</summary>
	public Exception? ProblemFails { get; set; }

	private volatile bool _IsGearDown;

	public bool IsGearDown
	{
		get => _IsGearDown;
		set => Change(() => _IsGearDown = value);
	}

	/// <summary>From -1 to 1.</summary>
	public double Lever
	{
		get => Volatile.Read(ref _Lever);
		set => Change(() => Volatile.Write(ref _Lever, value));
	}

	public bool HasData
	{
		get => _HasData;
		set => Change(() => _HasData = value);
	}

	public string? Problem
	{
		get => ProblemFails is { } failure ? throw failure : _Problem;
		set => _Problem = value;
	}

	private void Change(Action change)
	{
		change();
		Signal();
	}

	/// <summary>As a thread of a source does it, which may be late: also to those that are closed.</summary>
	public void Signal()
	{
		OutsideSignal[] listeners;
		lock (_Gate)
		{
			listeners = [.._Listeners];
		}

		foreach (var listener in listeners)
		{
			listener.Set();
		}
	}

	private Connection Connect(OutsideSignal? signal)
	{
		if (signal is null)
		{
			return new(null, 0);
		}

		lock (_Gate)
		{
			_Listeners.Add(signal);
			Open++;
			var connection = new Connection(this, ++Opened);
			Log.Add($"open {Opened}");
			return connection;
		}
	}

	/// <param name="game">Null in a preview.</param>
	private abstract class Reader(FakeGame game, OutsideSignal? signal) : IOutsideRuntimeSource
	{
		private readonly Connection _Connection = game.Connect(signal);

		// Says what the game says also in a preview, so that a test sees that the runtime doesn't ask for it.
		public bool IsAvailable => game.HasData;
		public string? Problem => game.Problem;
		public void Dispose() => _Connection.Dispose();
	}

	private sealed class Connection(FakeGame? game, int number) : IDisposable
	{
		public void Dispose()
		{
			if (game is null)
			{
				return;
			}

			lock (game._Gate)
			{
				game.Open--;
				game.Log.Add($"close {number}");
			}
		}
	}

	/// <summary>Pressed while the gear is down.</summary>
	[DeriveConfig("test.gameButton")]
	internal sealed record Button : IComputedButtonSource
	{
		public required string Game { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Runtime(Named(Game), context.OutsideSignal);

		private sealed class Runtime(FakeGame game, OutsideSignal? signal) : Reader(game, signal), IRuntimeButtonSource
		{
			private readonly FakeGame _Game = game;

			public bool IsPressed(InputFrame frame)
			{
				Interlocked.Increment(ref _Game.Reads);
				return _Game.IsGearDown;
			}
		}
	}

	/// <summary>The same as <see cref="Button"/>, of a game that must not press anything.</summary>
	[DeriveConfig("test.gameState")]
	[ChoosesOnly]
	internal sealed record State : IComputedButtonSource
	{
		public required string Game { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Button { Game = Game }.CreateRuntimeSource(context);
	}

	/// <summary>The same, and it says why.</summary>
	[DeriveConfig("test.gameRule")]
	[ChoosesOnly("The game doesn't allow that.")]
	internal sealed record Rule : IComputedButtonSource
	{
		public required string Game { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Button { Game = Game }.CreateRuntimeSource(context);
	}

	/// <summary>The lever of the game.</summary>
	[DeriveConfig("test.gameAxis")]
	internal sealed record GameAxis : IComputedAxisSource
	{
		public required string Game { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Runtime(Named(Game), context.OutsideSignal);

		private sealed class Runtime(FakeGame game, OutsideSignal? signal) : Reader(game, signal), IRuntimeAxisSource
		{
			private readonly FakeGame _Game = game;

			public double GetValue(InputFrame frame) => _Game.Lever;
		}
	}
}
