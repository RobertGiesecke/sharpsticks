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
	public EditorHost(string? kinds, params ProfileDocument[] profiles) : this(kinds, string.Empty, profiles)
	{
	}

	/// <param name="kinds">The types of made-up custom code, as in the answer to <c>kinds.get</c>. Null for no custom code.</param>
	/// <param name="extensions">The made-up extensions, as <see cref="SimulatedBuilds"/> reads them.</param>
	/// <param name="profiles">The first one is opened.</param>
	/// <param name="more">What else the file of the made-up build has, each with a comma before it.</param>
	/// <param name="state">See <see cref="SetBuild"/>. The app starts with it, so it knows nothing from before.</param>
	public EditorHost(string? kinds, string extensions, ProfileDocument[] profiles, string more = "", string state = "ok")
	{
		if (kinds is not null)
		{
			(_Kinds, _Extensions) = (kinds, extensions);
			SetBuild(state, more: more);
			_Builds = new(BuildFile, new CustomCode(Path.Combine(_Home, "custom"), "1.0.0", static () => [], static (_, _) => { }));
		}

		Folder = Path.Combine(_Home, "profiles");
		Directory.CreateDirectory(Folder);
		Store = new(new(Folder), () => (Control is RunningProfile running ? running.Id : RunningId?.Invoke()) is { } id ? Store!.Find(id) : null) { GlobalsOf = _Builds is null ? null : _Builds.GlobalsOf, Paused = () => [..Open.Select(id => Store!.Find(id)!)], Clock = Clock };
		foreach (var profile in profiles)
		{
			Store.Create(profile.Name!, ProfileJson.Write(profile));
		}

		_First = profiles[0].Id;
		// The page opens the one it was at last.
		Store.KeepPlace(new(profiles[0].Id, $"profile={profiles[0].Id}"));
		Pictures = new(Folder);
		Packages = new(Path.Combine(_Home, "sent"));
		Sounds = new(Folder);
		Permissions = new(Path.Combine(_Home, "allowed-programs.json"));
		Services = new() { Custom = _Builds?.Code, Builds = _Builds, Feed = _Builds, News = _Builds is null ? null : new(_Builds) { IsOn = () => Store.Settings.Current.LooksForNewer, Clock = Clock }, Catalog = _Builds is null ? null : new(_Builds) { IsOn = () => Store.Settings.Current.LooksForNewer, Clock = Clock }, PackageFolder = _Builds is null ? null : _Builds.FolderOf, ShowFolder = ShownFolders.Add, ShowFile = ShownFiles.Add, PictureSize = Pictures.SizeOf, SentPackages = Packages, Sounds = Sounds, Voices = () => Voices, Permissions = Permissions };
	}

	/// <summary>The pictures of the devices, as the app keeps them.</summary>
	public PictureFiles Pictures { get; }

	/// <summary>The package files that the page has sent, as the app keeps them.</summary>
	public SentPackages Packages { get; }

	/// <summary>The sounds of macros, as the app keeps them. Nothing ever plays one.</summary>
	public SoundFiles Sounds { get; }

	/// <summary>The voices of the made-up PC.</summary>
	public List<string> Voices { get; } = ["Anna", "George"];

	/// <summary>Which programs the user has allowed or refused. Nothing ever starts one.</summary>
	public ProgramPermissionStore Permissions { get; }

	/// <summary>The folders that the page has opened for the user.</summary>
	public List<string> ShownFolders { get; } = [];

	/// <summary>The files that the page has shown in their folder.</summary>
	public List<string> ShownFiles { get; } = [];

	private readonly string? _Kinds;
	private readonly string? _Extensions;
	private string BuildFile => Path.Combine(_Home, "kinds.json");

	/// <summary>How the build of the custom code is doing. The page hears of it a moment later.</summary>
	/// <param name="state">One of <see cref="CustomBuildStatus"/>, in small letters.</param>
	/// <param name="errors">As JSON.</param>
	/// <param name="packages">Those to allow, as JSON.</param>
	/// <param name="more">Further properties, each with a comma before it.</param>
	public void SetBuild(string state = "ok", string errors = "", string packages = "", string more = "") =>
		// The made-up build can be reading it at any moment.
		SafeWrite.Replace(BuildFile, $$"""{ "state": "{{state}}", "errors": [{{errors}}], "packagesToAgree": [{{packages}}], "kinds": [{{_Kinds}}], "extensions": { {{_Extensions}} }{{more}} }""");

	/// <summary>The same, and waits until the app knows it and has told the page.</summary>
	public async Task ChangeBuildAsync(string state = "ok", string errors = "", string packages = "", string more = "")
	{
		var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		_Builds!.Changed += Tell;
		SetBuild(state, errors, packages, more);
		await told.Task.WaitAsync(Patience.Limit);
		_Builds.Changed -= Tell;

		void Tell(CustomBuildReport report) => told.TrySetResult();
	}

	/// <summary>Where the profiles are.</summary>
	public string Folder { get; }

	/// <summary>The clock of the store. The page has another one, see <see cref="EditorPage.PassAsync"/>.</summary>
	public LaterClock Clock { get; } = new();

	/// <summary>Goes as the real one does, but a test can make it later.</summary>
	public sealed class LaterClock : TimeProvider
	{
		public TimeSpan Later { get; set; }
		public override long GetTimestamp() => base.GetTimestamp() + (long)(Later.TotalSeconds * TimestampFrequency);
		public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Later;
	}

	public ProfileStore Store { get; }

	/// <summary>What the app offers beyond the files. Nothing is connected and nothing runs, unless a test adds it.</summary>
	public EditorServices Services { get; set; }

	/// <summary>Starts and stops profiles. Without it, the page can't.</summary>
	public IProfileControl? Control { get; init; }

	/// <summary>The profiles that have a process besides the one of <see cref="IsRunning"/>, running or paused, see <see cref="MadeUpRuns"/>.</summary>
	public ImmutableArray<string> Open { get; set; } = [];

	/// <summary>The app sends a message to every page.</summary>
	public void Tell(string message)
	{
		foreach (var socket in _Sockets)
		{
			socket.Tell(message);
		}
	}

	/// <summary>Which profile runs, for a test with its own <see cref="Control"/>.</summary>
	public Func<string?>? RunningId { get; init; }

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
		public bool Test(string profileId, OutputTest? test) => ProfileIds.Comparer.Equals(profileId, Id);
		public bool Send(string profileId, OutputSend? send) => ProfileIds.Comparer.Equals(profileId, Id);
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

	/// <summary>What the page has saved last, also while that waits as a draft.</summary>
	public ProfileDocument Edited(string profileId) => Store.ReadDraft(profileId, BranchList.MainId) is { } draft ? ProfileJson.Parse(JsonNode.Parse(draft)!["document"]!.ToJsonString()) : Stored(profileId);

	/// <summary>
	/// The first request that didn't come from the page's own thread. A browser has only that one. Here such a request can
	/// get the number of another one, and then each takes the other's answer.
	/// </summary>
	public string? Stray { get; private set; }

	/// <summary>How the type of the requests begins whose answers wait until <see cref="LetGo"/>, as "draft.". The app has done them by then.</summary>
	public string? Holds { get; set; }

	/// <summary>Answers a request in place of the app, which it asks itself if it wants to. Null for no answer at all.</summary>
	/// <remarks>It gets the request, and what the app does with it.</remarks>
	public Func<JsonNode, Func<string>, string?>? Instead { get; set; }

	/// <summary>How often a page has asked something that is made and kept open, such as a modifier for a step or its curve.</summary>
	public int PartsAsked { get; private set; }

	/// <summary>Another window changes a profile, with its draft, or the devices of the library.</summary>
	public void EditElsewhere(string profileId, Func<ProfileDocument, ProfileDocument> change)
	{
		using var other = OpenElsewhere();
		var known = Ask(other, $$"""{ "type": "profile.get", "id": 1, "profile": "{{profileId}}" }""");
		var document = ProfileJson.Parse((known["draft"]?["document"] ?? known["document"])!.ToJsonString());
		Ask(other, $$"""{ "type": "draft.save", "id": 2, "profile": "{{profileId}}", "baseRevision": {{known["revision"]}}, "serial": {{known["serial"]}}, "document": {{ProfileJson.Write(change(document))}} }""");
	}

	/// <inheritdoc cref="EditElsewhere(string,Func{ProfileDocument,ProfileDocument})"/>
	public void EditElsewhere(Func<ImmutableSortedDictionary<string, DeviceDto>, ImmutableSortedDictionary<string, DeviceDto>> change)
	{
		using var other = OpenElsewhere();
		var text = ProfileJson.Write(new DeviceFileDocument { FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = change(Library) });
		Ask(other, $$"""{ "type": "deviceFile.save", "id": 1, "name": "{{DeviceLibrary.FileName}}", "baseRevision": {{Store.DeviceFileRevision(DeviceLibrary.FileName)}}, "document": {{text}} }""");
	}

	private EditorSession OpenElsewhere()
	{
		var other = new EditorSession(Store, Token) { Services = Services };
		other.Handle($$"""{ "type": "hello", "token": "{{Token}}", "protocol": {{EditorSession.ProtocolVersion}} }""");
		return other;
	}

	private static JsonNode Ask(EditorSession session, string request)
	{
		var reply = JsonNode.Parse(session.Handle(request)!)!;
		return reply["type"]!.GetValue<string>() != "error" ? reply : throw new InvalidOperationException(reply.ToJsonString());
	}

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

	/// <summary>The app ends and is started again. It knows nothing of its pages then, and they connect again by themselves.</summary>
	/// <param name="build">Another one if the app was replaced meanwhile.</param>
	public void Restart(string? build = null)
	{
		var old = Services;
		Services = new() { Build = build ?? old.Build, Custom = old.Custom, Builds = old.Builds, Feed = old.Feed, News = old.News, Catalog = old.Catalog, Devices = old.Devices, Status = old.Status };
		Lose();
	}

	/// <summary>The connection breaks, and the pages connect again by themselves. Answers that wait never come.</summary>
	public void Lose()
	{
		_Held.Clear();
		HostSocket[] open = [.._Sockets];
		_Sockets.Clear();
		foreach (var socket in open)
		{
			socket.Session.Dispose();
			_Sessions.Remove(socket.Session);
			socket.Break();
		}
	}

	private readonly List<HostSocket> _Sockets = [];

	/// <summary>A page is connected.</summary>
	public bool HasPage => _Sockets.Count > 0;

	public WebSocket Connect()
	{
		var socket = new HostSocket { Host = this };
		socket.Session = new(Store, Token, Control) { Services = Services, Push = socket.Tell, PushLive = socket.Tell, Answer = socket.Tell, Parts = socket };
		_Sessions.Add(socket.Session);
		_Sockets.Add(socket);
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
	private sealed class HostSocket : WebSocket, IPartAsker
	{
		public EditorSession Session { get; set; } = null!;
		public required EditorHost Host { get; init; }

		private readonly Lock _Gate = new();
		private readonly Queue<(byte[] Bytes, WebSocketMessageType Type)> _Messages = [];
		private TaskCompletionSource? _Waiting;
		private int _Read;
		private WebSocketState _State = WebSocketState.Open;

		public override WebSocketCloseStatus? CloseStatus => null;
		public override string? CloseStatusDescription => null;
		public override WebSocketState State => _State;
		public override string? SubProtocol => null;

		/// <summary>The other side is gone.</summary>
		public void Break()
		{
			TaskCompletionSource? waiting;
			lock (_Gate)
			{
				_State = WebSocketState.Aborted;
				(waiting, _Waiting) = (_Waiting, null);
			}

			waiting?.SetException(new WebSocketException(WebSocketError.ConnectionClosedPrematurely));
		}

		public void Tell(string text) => Tell(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text);
		public void Tell(ReadOnlySpan<byte> message) => Tell(message.ToArray(), WebSocketMessageType.Binary);

		public void Answered(ReadOnlySpan<byte> answer, uint instance, uint question)
		{
			var message = answer.ToArray();
			PartHeader.Renumber(message, instance, question);
			Tell(message, WebSocketMessageType.Binary);
		}

		public void Refused(uint question, Exception reason) => Tell(EditorSession.Refusal(question, reason));

		private void Tell(byte[] message, WebSocketMessageType type)
		{
			TaskCompletionSource? waiting;
			lock (_Gate)
			{
				_Messages.Enqueue((message, type));
				(waiting, _Waiting) = (_Waiting, null);
			}

			waiting?.SetResult();
		}

		public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
		{
			if (messageType == WebSocketMessageType.Binary)
			{
				Host.Stray ??= SynchronizationContext.Current is null ? $"A step was not asked on the page's thread. {Environment.StackTrace}" : null;
				Host.PartsAsked++;
				Assert.True(Session.HandlePart(buffer.Span));
				return ValueTask.CompletedTask;
			}

			var request = Encoding.UTF8.GetString(buffer.Span);
			if (SynchronizationContext.Current is null)
			{
				Host.Stray ??= $"{JsonNode.Parse(request)!["type"]} was not asked on the page's thread. {Environment.StackTrace}";
			}

			var reply = Host.Instead is { } instead ? instead(JsonNode.Parse(request)!, () => Session.Handle(request) ?? string.Empty) : Session.Handle(request);
			if (reply is { Length: > 0 })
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
						var length = Math.Min(message.Bytes.Length - _Read, buffer.Length);
						message.Bytes.AsSpan(_Read, length).CopyTo(buffer.Span);
						_Read += length;
						var isEnd = _Read == message.Bytes.Length;
						if (isEnd)
						{
							_Messages.Dequeue();
							_Read = 0;
						}

						return new(length, message.Type, isEnd);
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
