using System.Collections.Concurrent;

namespace SharpSticks.Tests;

/// <summary>
/// A stick whose shift states an extension sets and reads through one connection, without any stick. Each test takes a name
/// of its own.
/// </summary>
internal sealed class FakeStick
{
	private static readonly ConcurrentDictionary<string, FakeStick> _Sticks = new();
	private static readonly SharedConnections<string, Port> _Ports = new(static name => new(Named(name)));

	public static FakeStick Named(string name) => _Sticks.GetOrAdd(name, static _ => new());

	private readonly ConcurrentDictionary<int, bool> _On = [];
	private volatile string? _Problem;

	/// <summary>"open", "close", "2 on".</summary>
	public ConcurrentQueue<string> Log { get; } = [];

	/// <summary>What the output says about itself.</summary>
	public string? Problem
	{
		get => _Problem;
		set => _Problem = value;
	}

	/// <summary>Another one than the output has set it, such as a button on the stick.</summary>
	public void SetByHand(int shift, bool isOn) => _On[shift] = isOn;

	private sealed class Port : IDisposable
	{
		private readonly FakeStick _Stick;

		public Port(FakeStick stick)
		{
			_Stick = stick;
			stick.Log.Enqueue("open");
		}

		public bool IsOn(int shift) => _Stick._On.GetValueOrDefault(shift);

		public void Set(int shift, bool isOn)
		{
			_Stick._On[shift] = isOn;
			_Stick.Log.Enqueue($"{shift} {(isOn ? "on" : "off")}");
		}

		public void Dispose() => _Stick.Log.Enqueue("close");
	}

	[DeriveConfig("test.stickShift")]
	internal sealed record Shift : ButtonTarget, INamesOutsideState
	{
		public required string Stick { get; init; }
		public required int Number { get; init; }

		[ConfigIgnore] public string? OutsideState => $"Shift {Number} of {Stick}";

		public override IButtonStateSink CreateRuntimeSink(IButtonSinkContext context) => new Sink(this);

		private sealed class Sink(Shift shift) : IButtonStateSink, IReportsProblem, IDisposable
		{
			private readonly SharedConnection<Port> _Port = _Ports.Open(shift.Stick);

			public string? Problem => Named(shift.Stick).Problem;
			public void SetButtonState(bool pressed) => _Port.Value.Set(shift.Number, pressed);
			public void Dispose() => _Port.Dispose();
		}
	}

	[DeriveConfig("test.stickState")]
	internal sealed record State : IComputedButtonSource, INamesOutsideState
	{
		public required string Stick { get; init; }
		public required int Number { get; init; }

		[ConfigIgnore] public string? OutsideState => $"Shift {Number} of {Stick}";

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Runtime(this, context.OutsideSignal is not null);

		private sealed class Runtime(State state, bool opens) : IRuntimeButtonSource, IOutsideRuntimeSource
		{
			private readonly SharedConnection<Port>? _Port = opens ? _Ports.Open(state.Stick) : null;

			public bool IsAvailable => _Port is not null;
			public bool IsPressed(InputFrame frame) => _Port!.Value.IsOn(state.Number);
			public void Dispose() => _Port?.Dispose();
		}
	}
}
