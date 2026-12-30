using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Globals.Extensions.Tests;

public sealed class WordFromServerTests
{
	[Fact]
	public void TwoButtonsShareOneConnection()
	{
		// A server of the test, on a port that is free.
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var server = new LineServer { Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port, Password = "open" };

		using var fakes = new FakeDeviceManager();
		var output = fakes.AddOutputDevice().AddButtons(2).Build();
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "Test",
			ConnectedDevices = fakes.InputDevices,
			Routes =
			[
				new WordFromServer { Word = "gear", Server = server }.RouteTo(output.BindButton(1)),
				new WordFromServer { Word = "landed", Server = server }.RouteTo(output.BindButton(2)),
			],
		});

		using var client = listener.AcceptTcpClient();
		using var reader = new StreamReader(client.GetStream());
		using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true };
		Assert.Equal("open", reader.ReadLine());
		Assert.False(listener.Pending());

		writer.WriteLine("gear down");
		Assert.True(Becomes(true, false));
		writer.WriteLine("landed with the gear down");
		Assert.True(Becomes(true, true));

		// Without a connection, everything is let go.
		client.Close();
		Assert.True(Becomes(false, false));

		bool Becomes(bool first, bool second)
		{
			var time = Stopwatch.StartNew();
			while (time.Elapsed < TimeSpan.FromSeconds(10))
			{
				runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
				if ((output.GetButtonState(1), output.GetButtonState(2)) == (first, second))
				{
					return true;
				}

				Thread.Sleep(10);
			}

			return false;
		}
	}
}
