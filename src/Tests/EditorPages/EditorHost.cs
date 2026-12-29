using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The app behind the editor page: the real protocol and the real files in a folder of its own, but no network in between.</summary>
internal sealed class EditorHost : IDisposable
{
	public const string Token = "secret";

	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks page").FullName;
	private readonly List<EditorSession> _Sessions = [];
	private readonly SimulatedBuilds? _Builds;
	private readonly string _First;

	/// <param name="profiles">The first one is opened.</param>
	public EditorHost(params ProfileDocument[] profiles) : this(null, profiles)
	{
	}

	/// <param name="kinds">The types of made-up custom code, as in the answer to <c>kinds.get</c>. Null for no custom code.</param>
	/// <param name="profiles">The first one is opened.</param>
	public EditorHost(string? kinds, params ProfileDocument[] profiles)
	{
		if (kinds is not null)
		{
			var file = Path.Combine(_Home, "kinds.json");
			File.WriteAllText(file, $$"""{ "state": "ok", "errors": [], "packagesToAgree": [], "kinds": [{{kinds}}] }""");
			_Builds = new(file, new CustomCode(Path.Combine(_Home, "custom"), "1.0.0", static () => [], static (_, _) => { }));
		}

		Folder = Path.Combine(_Home, "profiles");
		Directory.CreateDirectory(Folder);
		Store = new(new(Folder), () => Control is RunningProfile { Id: { } running } ? Store!.Find(running) : null) { GlobalsOf = _Builds is null ? null : _Builds.GlobalsOf };
		foreach (var profile in profiles)
		{
			Store.Create(profile.Name!, ProfileJson.Write(profile));
		}

		_First = profiles[0].Id;
		// The page opens the one it was at last.
		Store.KeepPlace(new(profiles[0].Id, $"profile={profiles[0].Id}"));
		Services = new() { Custom = _Builds?.Code, Builds = _Builds, Feed = _Builds };
	}

	/// <summary>Where the profiles are.</summary>
	public string Folder { get; }

	public ProfileStore Store { get; }

	/// <summary>What the app offers beyond the files. Nothing is connected and nothing runs, unless a test adds it.</summary>
	public EditorServices Services { get; set; }

	/// <summary>Starts and stops profiles. Without it, the page can't.</summary>
	public IProfileControl? Control { get; init; }

	/// <summary>Whether the first profile runs, so that its changes wait for Apply. The page can then start and stop profiles too.</summary>
	public bool IsRunning
	{
		get => Control is RunningProfile { Id: not null };
		init
		{
			var running = value ? new RunningProfile { Id = _First } : null;
			(Control, Services) = (running, Services with { Status = running });
		}
	}

	/// <summary>Only says which one runs. There is no process.</summary>
	private sealed class RunningProfile : IProfileControl, IProfileStatus
	{
		public event Action? Changed;
		public string? Id { get; set; }
		public bool RestartIfRunning(string profileId) => ProfileIds.Comparer.Equals(profileId, Id);
		public void Run(string profileId) => Set(profileId);
		public void Stop() => Set(null);

		private void Set(string? id)
		{
			Id = id;
			Changed?.Invoke();
		}
	}

	/// <summary>These are connected.</summary>
	public EditorHost With(DeviceList devices)
	{
		Services = Services with { Devices = new Connected(devices) };
		return this;
	}

	private sealed class Connected(DeviceList list) : IDeviceSource
	{
		public Task<DeviceList> ReadAsync() => Task.FromResult(list);
	}

	/// <summary>Adds a version that was applied at a time, such as "20201220-100000-000". For before the page is opened.</summary>
	public EditorHost WithVersion(string time, ProfileDocument version)
	{
		var folder = Path.Combine(Folder, "versions", version.Id);
		Directory.CreateDirectory(folder);
		File.WriteAllText(Path.Combine(folder, $"{time}.json"), ProfileJson.Write(version));
		return this;
	}

	/// <summary>The device library has these devices. For before the page is opened.</summary>
	public EditorHost WithLibrary(ImmutableSortedDictionary<string, DeviceDto> devices)
	{
		Store.CreateDeviceFile("library", ProfileJson.Write(new DeviceFileDocument { FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = devices }));
		return this;
	}

	/// <summary>The devices of the library as they are stored now.</summary>
	public ImmutableSortedDictionary<string, DeviceDto> Library => Store.ReadDeviceFile(DeviceLibrary.FileName).Devices!;

	/// <summary>Another program changes the file of a profile, and the app notices it.</summary>
	public void ChangeFile(ProfileDocument document)
	{
		// It notices what is different from its last look.
		Services.Sessions.NoticeFiles(Store);
		File.WriteAllText(Store.Find(document.Id)!.Path, ProfileJson.Write(document));
		Services.Sessions.NoticeFiles(Store);
	}

	/// <summary>What is stored now.</summary>
	public ProfileDocument Stored(string profileId) => ProfileJson.Parse(Store.Read(profileId)!);

	/// <summary>How the type of the requests begins whose answers wait until <see cref="LetGo"/>, as "draft.". The app has done them by then.</summary>
	public string? Holds { get; set; }

	private readonly List<Action> _Held = [];

	/// <summary>How many answers wait.</summary>
	public int Held => _Held.Count;

	/// <summary>The answers come now, in their order.</summary>
	/// <param name="holds">What waits from now on. Null for nothing.</param>
	public void LetGo(string? holds = null)
	{
		Holds = holds;
		Action[] held = [.._Held];
		_Held.Clear();
		foreach (var tell in held)
		{
			tell();
		}
	}

	public WebSocket Connect()
	{
		var socket = new HostSocket { Host = this };
		socket.Session = new(Store, Token, Control) { Services = Services, Push = socket.Tell, Answer = socket.Tell };
		_Sessions.Add(socket.Session);
		return socket;
	}

	public void Dispose()
	{
		_Sessions.ForEach(static session => session.Dispose());
		_Builds?.Dispose();
		// A virus scanner or a write that has just ended can still have a file open.
		for (var tries = 1; Directory.Exists(_Home); tries++)
		{
			try
			{
				Directory.Delete(_Home, recursive: true);
			}
			catch (IOException) when (tries < 20)
			{
				Thread.Sleep(20);
			}
		}
	}

	/// <summary>Answers most messages before the call that sends them returns.</summary>
	private sealed class HostSocket : WebSocket
	{
		public EditorSession Session { get; set; } = null!;
		public required EditorHost Host { get; init; }

		private readonly Lock _Gate = new();
		private readonly Queue<byte[]> _Messages = [];
		private TaskCompletionSource? _Waiting;
		private int _Read;
		private WebSocketState _State = WebSocketState.Open;

		public override WebSocketCloseStatus? CloseStatus => null;
		public override string? CloseStatusDescription => null;
		public override WebSocketState State => _State;
		public override string? SubProtocol => null;

		public void Tell(string text)
		{
			TaskCompletionSource? waiting;
			lock (_Gate)
			{
				_Messages.Enqueue(Encoding.UTF8.GetBytes(text));
				(waiting, _Waiting) = (_Waiting, null);
			}

			waiting?.SetResult();
		}

		public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
		{
			var request = Encoding.UTF8.GetString(buffer.Span);
			if (Session.Handle(request) is { Length: > 0 } reply)
			{
				if (Host.Holds is { } type && JsonNode.Parse(request)!["type"]?.GetValue<string>().StartsWith(type, StringComparison.Ordinal) == true)
				{
					Host._Held.Add(() => Tell(reply));
				}
				else
				{
					Tell(reply);
				}
			}

			return ValueTask.CompletedTask;
		}

		public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
		{
			while (true)
			{
				TaskCompletionSource waiting;
				lock (_Gate)
				{
					if (_Messages.TryPeek(out var message))
					{
						var length = Math.Min(message.Length - _Read, buffer.Length);
						message.AsSpan(_Read, length).CopyTo(buffer.Span);
						_Read += length;
						var isEnd = _Read == message.Length;
						if (isEnd)
						{
							_Messages.Dequeue();
							_Read = 0;
						}

						return new(length, WebSocketMessageType.Text, isEnd);
					}

					waiting = _Waiting = new();
				}

				await waiting.Task.WaitAsync(cancellationToken);
			}
		}

		public override void Abort() => _State = WebSocketState.Aborted;
		public override void Dispose() => _State = WebSocketState.Closed;
		public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => throw new NotSupportedException();
		public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => throw new NotSupportedException();
		public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) => throw new NotSupportedException();
		public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => throw new NotSupportedException();
	}
}
