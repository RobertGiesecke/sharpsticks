using System.Collections.Concurrent;

namespace SharpSticks.Tests;

/// <summary>A server that several inputs and outputs of an extension could share, without one. Each test takes an address of its own.</summary>
internal static class FakeServer
{
	private static readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _Logs = new();
	private static readonly ConcurrentDictionary<string, (string? Text, bool IsFault)> _Problems = new();
	private static readonly ConcurrentDictionary<string, Task> _Closes = new();

	/// <summary>Everything that happened to the clients of an address, in order: "open 1", "close 1".</summary>
	public static string[] Log(string address) => [..Of(address)];

	public static void Say(string address, string? problem, bool isFault = true) => _Problems[address] = (problem, isFault);

	/// <summary>Each client of this address takes as long as this to close.</summary>
	public static void HoldClose(string address, Task until) => _Closes[address] = until;

	private static ConcurrentQueue<string> Of(string address) => _Logs.GetOrAdd(address, static _ => []);

	[DeriveConfig("test.server"), System.ComponentModel.DisplayName("Test server")]
	internal sealed record Server : Connection<Client>
	{
		public string Address { get; init; } = "nowhere";
		public int Port { get; init; } = 80;

		[Secret]
		public string? Passphrase { get; init; }

		public override Client CreateRuntimeClient(IConnectionContext context) =>
			Port < 0 ? throw new InvalidOperationException("There is no such port.") : new(this);
	}

	internal sealed class Client : IReportsProblem, IDisposable
	{
		private static int _Last;
		private readonly int _Number = Interlocked.Increment(ref _Last);

		public Client(Server server)
		{
			Server = server;
			Of(server.Address).Enqueue($"open {server.Port}{(server.Passphrase is { } secret ? $" with {secret}" : null)}");
		}

		public Server Server { get; }
		public int Number => _Number;
		public string? Problem => _Problems.GetValueOrDefault(Server.Address).Text;
		public bool IsFault => _Problems.GetValueOrDefault(Server.Address).IsFault;

		public void Dispose()
		{
			_Closes.GetValueOrDefault(Server.Address)?.Wait();
			Of(Server.Address).Enqueue($"close {Server.Port}");
		}
	}

	[DeriveConfig("test.serverButton")]
	internal sealed record Button : IComputedButtonSource
	{
		public Server Connection { get; init; } = new();
		public string Field { get; init; } = "gear";

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice =>
			new Runtime(context.Open(Connection));

		private sealed class Runtime(Client? client) : IRuntimeButtonSource
		{
			public bool IsPressed(InputFrame frame) => client is not null;
		}
	}

	/// <summary>Has something open of its own, without a connection.</summary>
	[DeriveConfig("test.serverOwn")]
	internal sealed record Own : IComputedButtonSource
	{
		public required string Address { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice =>
			new Runtime(new(new() { Address = Address }));

		private sealed class Runtime(Client client) : IRuntimeButtonSource, IOutsideRuntimeSource
		{
			public bool IsAvailable => true;
			public bool IsPressed(InputFrame frame) => false;
			public void Dispose() => client.Dispose();
		}
	}

	/// <summary>An output that is only on or off.</summary>
	[DeriveConfig("test.serverShift")]
	internal sealed record Shift : ButtonTarget
	{
		public required Server Connection { get; init; }

		public override IButtonStateSink CreateRuntimeSink(IButtonSinkContext context) => new Sink(context.Open(Connection));

		private sealed class Sink(Client client) : IButtonStateSink, IDisposable
		{
			public void SetButtonState(bool pressed) => Of(client.Server.Address).Enqueue(pressed ? "press" : "let go");
			public void Dispose() => Of(client.Server.Address).Enqueue("close shift");
		}
	}

	[DeriveConfig("test.serverLight")]
	internal sealed record Light : OutputTarget<double>
	{
		public required Server Connection { get; init; }

		public override IOutputSink<double> CreateRuntimeSink(IOutputSinkContext context) => new Sink(context.Open(Connection));

		private sealed class Sink(Client client) : IOutputSink<double>, IDisposable
		{
			public void Set(double value) => Of(client.Server.Address).Enqueue($"show {value}");
			public void Release() => Of(client.Server.Address).Enqueue("release");
			public void Dispose() => Of(client.Server.Address).Enqueue("close light");
		}
	}
}
