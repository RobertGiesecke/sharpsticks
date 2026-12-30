using System.ComponentModel;
using System.Net.Sockets;
using System.Text;

namespace Globals.Extensions;

/// <summary>A server that sends lines of text. It is set up once for the PC, and all inputs below share it.</summary>
[DeriveConfig("globals.lineServer")]
[DisplayName("Line server")]
[Description("A program that sends lines of text, on this PC or another one.")]
public sealed record LineServer : Connection<LineClient>
{
	[Description("The name or address of the PC.")]
	public string Host { get; init; } = "localhost";

	public int Port { get; init; } = 4000;

	[Secret]
	[Description("Sent as the first line. Leave it empty if the server wants none.")]
	public string? Password { get; init; }

	public override LineClient CreateRuntimeClient(IConnectionContext context) => new(this);
}

/// <summary>Keeps the last line. There is one for all inputs that use the same server.</summary>
public sealed class LineClient : IReportsProblem, IDisposable
{
	private readonly LineServer _Server;
	private readonly CancellationTokenSource _End = new();
	private readonly Task _Reading;

	/// <param name="Line">Null without a connection.</param>
	/// <param name="Problem">Why there is none, or null.</param>
	private sealed record State(string? Line, string? Problem);

	// A whole new object each time, so nobody sees half of a change.
	private volatile State _State = new(null, null);

	public LineClient(LineServer server)
	{
		_Server = server;
		// It must not wait for the server here.
		_Reading = Task.Run(ReadAgainAndAgainAsync);
	}

	/// <summary>After each new line, and when the connection comes or goes.</summary>
	public event Action? Changed;

	public string? Line => _State.Line;
	public string? Problem => _State.Problem;

	private void Set(State state)
	{
		_State = state;
		Changed?.Invoke();
	}

	private async Task ReadAgainAndAgainAsync()
	{
		while (!_End.IsCancellationRequested)
		{
			try
			{
				using var client = new TcpClient();
				await client.ConnectAsync(_Server.Host, _Server.Port, _End.Token);
				await using var stream = client.GetStream();
				if (_Server.Password is { } password)
				{
					await stream.WriteAsync(Encoding.UTF8.GetBytes(password + "\n"), _End.Token);
				}

				Set(new(string.Empty, null));
				using var reader = new StreamReader(stream);
				while (await reader.ReadLineAsync(_End.Token) is { } line)
				{
					Set(new(line, null));
				}

				Set(new(null, "The server has closed the connection."));
			}
			catch (Exception exception) when (exception is IOException or SocketException)
			{
				Set(new(null, $"{_Server.Host} can't be reached: {exception.Message}"));
			}
			catch (OperationCanceledException)
			{
				return;
			}

			await Task.Delay(TimeSpan.FromSeconds(1), _End.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
		}
	}

	public void Dispose()
	{
		_End.Cancel();
		_Reading.Wait();
		_End.Dispose();
	}
}

/// <summary>A button that is pressed while the last line has a word in it.</summary>
[DeriveConfig("globals.wordFromServer")]
[DisplayName("Word from a server")]
[Description("Pressed while the last line of the server has this word in it.")]
public sealed record WordFromServer : IComputedButtonSource
{
	public required string Word { get; init; }

	// In a profile, this is only the name of the connection, or nothing for the usual one.
	public LineServer Server { get; init; } = new();

	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice => new Runtime(this, context.Open(Server), context.OutsideSignal);

	private sealed class Runtime : IRuntimeButtonSource, IOutsideRuntimeSource
	{
		private readonly string _Word;
		private readonly LineClient? _Client;
		private readonly OutsideSignal? _Signal;

		// The client is null while somebody only tries out the settings.
		public Runtime(WordFromServer settings, LineClient? client, OutsideSignal? signal)
		{
			(_Word, _Client, _Signal) = (settings.Word, client, signal);
			_Client?.Changed += Tell;
		}

		public bool IsAvailable => _Client?.Line is not null;
		public bool IsPressed(InputFrame frame) => _Client?.Line?.Contains(_Word, StringComparison.OrdinalIgnoreCase) == true;

		private void Tell() => _Signal?.Set();

		// The client belongs to the connection, which closes it after the last one that uses it.
		public void Dispose() => _Client?.Changed -= Tell;
	}
}
