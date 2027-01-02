using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SharpSticks.Tests;

/// <summary>
/// A message bus (D-Bus) in this process, with just enough for a tray icon and the desktop that shows it: names, calls from one to the
/// other with their answers, and signals, which everybody gets. Real clients connect to it, on any system.
/// </summary>
internal sealed class FakeBus : IDisposable
{
	private const string BusName = "org.freedesktop.DBus";
	private const byte MethodReturn = 2;
	private const byte Error = 3;
	private const byte Signal = 4;

	private readonly TcpListener _Listener = new(IPAddress.Loopback, 0);
	private readonly ConcurrentDictionary<string, Client> _Clients = new();
	private readonly ConcurrentDictionary<string, Client> _Names = new();
	private int _Last;

	private sealed record Client(string Name, NetworkStream Stream)
	{
		public Lock Gate { get; } = new();
		public uint Serial { get; set; }
	}

	public FakeBus()
	{
		_Listener.Start();
		_ = AcceptAsync();
	}

	public string Address => $"tcp:host=127.0.0.1,port={((IPEndPoint)_Listener.LocalEndpoint).Port}";

	public void Dispose()
	{
		_Listener.Dispose();
		foreach (var client in _Clients.Values)
		{
			client.Stream.Dispose();
		}
	}

	private async Task AcceptAsync()
	{
		try
		{
			while (true)
			{
				var socket = await _Listener.AcceptTcpClientAsync().ConfigureAwait(false);
				_ = ServeAsync(new($":1.{Interlocked.Increment(ref _Last)}", socket.GetStream()));
			}
		}
		catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
		{
			// The test is over.
		}
	}

	private async Task ServeAsync(Client client)
	{
		try
		{
			// A zero byte comes first, and then lines until BEGIN.
			await client.Stream.ReadExactlyAsync(new byte[1]).ConfigureAwait(false);
			while (await LineAsync(client.Stream).ConfigureAwait(false) is var line && line != "BEGIN")
			{
				var answer = line.StartsWith("AUTH ", StringComparison.Ordinal) ? "OK 0123456789abcdef0123456789abcdef" : "ERROR";
				await client.Stream.WriteAsync(Encoding.ASCII.GetBytes($"{answer}\r\n")).ConfigureAwait(false);
			}

			_Clients[client.Name] = client;
			while (true)
			{
				Handle(client, await ReadAsync(client.Stream).ConfigureAwait(false));
			}
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException)
		{
			// It has left.
		}

		_Clients.TryRemove(client.Name, out _);
		foreach (var (name, _) in _Names.Where(pair => pair.Value == client).ToArray())
		{
			_Names.TryRemove(name, out _);
			OwnerChanged(name, client.Name, string.Empty);
		}
	}

	private static async Task<string> LineAsync(Stream stream)
	{
		var line = new StringBuilder();
		var one = new byte[1];
		while (true)
		{
			await stream.ReadExactlyAsync(one).ConfigureAwait(false);
			if (one[0] == '\n')
			{
				return line.ToString().TrimEnd('\r');
			}

			line.Append((char)one[0]);
		}
	}

	/// <param name="Type">Call, answer, error or signal.</param>
	/// <param name="Fields">By their number in the specification: 1 path, 2 interface, 3 member, 4 error, 5 the call it answers, 6 to whom, 7 from whom, 8 signature.</param>
	private sealed record Packet(byte Type, byte Flags, uint Serial, SortedDictionary<byte, object> Fields, byte[] Body)
	{
		public string? Text(byte field) => Fields.GetValueOrDefault(field) as string;
	}

	private static async Task<Packet> ReadAsync(Stream stream)
	{
		var start = new byte[16];
		await stream.ReadExactlyAsync(start).ConfigureAwait(false);
		var (bodyLength, serial, fieldsLength) = (BinaryPrimitives.ReadInt32LittleEndian(start.AsSpan(4)), BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(8)),
			BinaryPrimitives.ReadInt32LittleEndian(start.AsSpan(12)));
		Assert.Equal((byte)'l', start[0]);
		var rest = new byte[Align(fieldsLength, 8) + bodyLength];
		await stream.ReadExactlyAsync(rest).ConfigureAwait(false);
		var fields = new SortedDictionary<byte, object>();
		// The fields begin at 16, which is a multiple of 8, so places in here are aligned as in the whole message.
		for (var at = 0; at < fieldsLength;)
		{
			at = Align(at, 8);
			var (field, type) = (rest[at], (char)rest[at + 2]);
			at += 4;
			if (type == 'g')
			{
				fields[field] = Encoding.UTF8.GetString(rest, at + 1, rest[at]);
				at += rest[at] + 2;
			}
			else if (type == 'u')
			{
				fields[field] = BinaryPrimitives.ReadUInt32LittleEndian(rest.AsSpan(at));
				at += 4;
			}
			else
			{
				var length = BinaryPrimitives.ReadInt32LittleEndian(rest.AsSpan(at));
				fields[field] = Encoding.UTF8.GetString(rest, at + 4, length);
				at += length + 5;
			}
		}

		return new(start[1], start[2], serial, fields, rest[Align(fieldsLength, 8)..]);
	}

	private static int Align(int at, int to) => (at + to - 1) / to * to;

	private static void Write(Client client, Packet packet)
	{
		var fields = new MemoryStream();
		foreach (var (field, value) in packet.Fields)
		{
			Pad(fields, 8);
			fields.Write([field, 1, (byte)(field switch { 1 => 'o', 5 => 'u', 8 => 'g', _ => 's' }), 0]);
			if (value is uint number)
			{
				fields.Write(BitConverter.GetBytes(number));
			}
			else
			{
				var text = Encoding.UTF8.GetBytes((string)value);
				fields.Write(field == 8 ? [(byte)text.Length] : BitConverter.GetBytes(text.Length));
				fields.Write([..text, 0]);
			}
		}

		var message = new MemoryStream();
		message.Write([(byte)'l', packet.Type, packet.Flags, 1, ..BitConverter.GetBytes(packet.Body.Length), ..BitConverter.GetBytes(packet.Serial), ..BitConverter.GetBytes((int)fields.Length)]);
		message.Write(fields.ToArray());
		Pad(message, 8);
		message.Write(packet.Body);
		try
		{
			lock (client.Gate)
			{
				client.Stream.Write(message.ToArray());
			}
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException)
		{
			// It has left.
		}
	}

	private static void Pad(MemoryStream stream, int to)
	{
		while (stream.Length % to != 0)
		{
			stream.WriteByte(0);
		}
	}

	private void Handle(Client from, Packet packet)
	{
		packet.Fields[7] = from.Name;
		var to = packet.Text(6);
		if (to == BusName)
		{
			Answer(from, packet);
		}
		else if (packet.Type == Signal)
		{
			// A client that hasn't asked for a signal ignores it.
			foreach (var client in _Clients.Values)
			{
				Write(client, packet);
			}
		}
		else if (to is not null && (_Names.GetValueOrDefault(to) ?? _Clients.GetValueOrDefault(to)) is { } receiver)
		{
			Write(receiver, packet);
		}
		else if (packet.Type == 1)
		{
			Reply(from, packet, Error, "s", Text($"Nobody has the name {to}."), "org.freedesktop.DBus.Error.ServiceUnknown");
		}
	}

	private void Answer(Client from, Packet call)
	{
		var name = call.Body.Length > 4 ? Encoding.UTF8.GetString(call.Body, 4, BinaryPrimitives.ReadInt32LittleEndian(call.Body)) : string.Empty;
		switch (call.Text(3))
		{
			case "Hello":
				Reply(from, call, MethodReturn, "s", Text(from.Name));
				break;
			case "RequestName":
				var isNew = _Names.TryAdd(name, from);
				// 1: it is the owner now. 3: somebody else is.
				Reply(from, call, MethodReturn, "u", BitConverter.GetBytes(isNew ? 1 : 3));
				if (isNew)
				{
					OwnerChanged(name, string.Empty, from.Name);
				}

				break;
			case "ReleaseName":
				_Names.TryRemove(name, out _);
				Reply(from, call, MethodReturn, "u", BitConverter.GetBytes(1));
				OwnerChanged(name, from.Name, string.Empty);
				break;
			case "GetNameOwner" when _Names.TryGetValue(name, out var owner):
				Reply(from, call, MethodReturn, "s", Text(owner.Name));
				break;
			case "GetNameOwner":
				Reply(from, call, Error, "s", Text("Nobody has it."), "org.freedesktop.DBus.Error.NameHasNoOwner");
				break;
			case "NameHasOwner":
				Reply(from, call, MethodReturn, "b", BitConverter.GetBytes(_Names.ContainsKey(name) ? 1 : 0));
				break;
			case "AddMatch" or "RemoveMatch":
				Reply(from, call, MethodReturn, null, []);
				break;
			default:
				Reply(from, call, Error, "s", Text($"This bus has no {call.Text(3)}."), "org.freedesktop.DBus.Error.UnknownMethod");
				break;
		}
	}

	private static void Reply(Client to, Packet call, byte type, string? signature, byte[] body, string? error = null)
	{
		const byte noReplyExpected = 1;
		if ((call.Flags & noReplyExpected) != 0)
		{
			return;
		}

		var fields = new SortedDictionary<byte, object> { [5] = call.Serial, [6] = to.Name, [7] = BusName };
		if (error is not null)
		{
			fields[4] = error;
		}

		if (signature is not null)
		{
			fields[8] = signature;
		}

		Write(to, new(type, noReplyExpected, NextSerial(to), fields, body));
	}

	private static uint NextSerial(Client to)
	{
		lock (to.Gate)
		{
			return ++to.Serial;
		}
	}

	private void OwnerChanged(string name, string old, string now)
	{
		var body = new MemoryStream();
		foreach (var text in (string[])[name, old, now])
		{
			Pad(body, 4);
			body.Write(Text(text));
		}

		foreach (var client in _Clients.Values)
		{
			Write(client, new(Signal, 1, NextSerial(client), new() { [1] = "/org/freedesktop/DBus", [2] = BusName, [3] = "NameOwnerChanged", [7] = BusName, [8] = "sss" }, body.ToArray()));
		}
	}

	private static byte[] Text(string text)
	{
		var bytes = Encoding.UTF8.GetBytes(text);
		return [..BitConverter.GetBytes(bytes.Length), ..bytes, 0];
	}
}
