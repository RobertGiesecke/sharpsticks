using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>A profile the host knows, for the editor's list.</summary>
public sealed record StoredProfile
{
	public required string Id { get; init; }
	public required string Name { get; init; }

	/// <summary>The file name only, to tell apart two profiles with the same name.</summary>
	public required string File { get; init; }

	public bool IsRunning { get; init; }

	/// <summary>The names of other files with the same id. The profile can't be started until they have another one.</summary>
	public ImmutableArray<string> Twins { get; init; } = [];

	/// <summary>The programs that start it. Empty if it starts by hand.</summary>
	public ImmutableArray<string> Programs { get; init; } = [];

	/// <summary>What it does right now, for the page. A store leaves it out: <see cref="IProfilePrograms"/> knows.</summary>
	public ProfileRunStatus Status { get; init; } = ProfileRunStatus.Stopped;

	/// <summary>The branch that runs. A store leaves this and <see cref="Branches"/> out: it has <see cref="IProfileStore.Branches"/>.</summary>
	public string Open { get; init; } = BranchList.MainId;

	/// <summary>Empty if there is only one.</summary>
	public ImmutableArray<ListedBranch> Branches { get; init; } = [];
}

/// <summary>A branch as the editor lists it.</summary>
/// <param name="StartedAt">Null for the first one.</param>
/// <param name="From">The version it starts from. Null for the first one.</param>
public sealed record ListedBranch(string Id, string Name, DateTime? StartedAt, string? From = null);

/// <summary>A profile as it was at some moment, by which it is named. What else is known of it is in <see cref="VersionInfo"/>.</summary>
public sealed record StoredVersion
{
	private const string Format = "yyyyMMdd-HHmmss-fff";

	/// <summary>The UTC time as text. Also the name of its file, without the extension.</summary>
	public required string Version { get; init; }

	public required DateTimeOffset SavedAt { get; init; }

	public static string NameFor(DateTimeOffset savedAt) => savedAt.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture);

	/// <summary>Null for every name that <see cref="NameFor"/> can't have made, so also for a path.</summary>
	public static StoredVersion? Parse(string name) =>
		DateTimeOffset.TryParseExact(name, Format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var savedAt)
		&& NameFor(savedAt) == name
			? new() { Version = name, SavedAt = savedAt }
			: null;
}

/// <summary>What the editor may reach of the host's files: profiles by id, never a path.</summary>
public interface IProfileStore
{
	ImmutableArray<StoredProfile> List();

	/// <summary>
	/// The files beside those of <see cref="List"/> that seem to be profiles and can't be opened. Each <see cref="UnreadableProfile.Id"/>
	/// is there only once, also among the profiles. Nothing else here knows them, so nobody can write to one.
	/// </summary>
	ImmutableArray<UnreadableProfile> Unreadable() => [];

	/// <summary>
	/// Another <see cref="Refresh"/> is needed soon, although nothing says that a file has changed: somebody else had one of them or the
	/// user had no access, or one was broken just now and nobody knows yet whether it stays like that.
	/// </summary>
	bool HasToLookAgain => false;

	/// <summary>
	/// What a profile was before its file couldn't be read. It is kept as a version too, once it is clear that the file wasn't only
	/// half written. Null if the profile can be read, or if nothing is known of it.
	/// </summary>
	string? ReadLast(string profileId) => null;

	/// <summary>What can take the place of a damaged file: the newest version on the branch that runs. Null if there is none that can be read.</summary>
	/// <param name="profileId">The <see cref="UnreadableProfile.ProfileId"/> of one of <see cref="Unreadable"/>.</param>
	StoredVersion? VersionFor(string profileId) => null;

	/// <summary>Where <see cref="Renew"/> keeps the damaged file, seen from the profile folder.</summary>
	string AsideFolder(string profileId) => string.Empty;

	/// <summary>
	/// A damaged file becomes this version again. The file as it was is kept beside the versions first, and nothing deletes it there. For
	/// the next <see cref="Refresh"/> it is as if somebody had repaired the file by hand.
	/// </summary>
	/// <returns>
	/// Names the damaged file for <see cref="AsideFile"/>. Null if there is no such file anymore, or <see cref="VersionFor"/> is another
	/// version. Nothing is changed then.
	/// </returns>
	/// <exception cref="ProfileException">A file can't be written.</exception>
	StoredVersion? Renew(string profileId, StoredVersion version) => null;

	/// <summary>Where a damaged file is kept that <see cref="Renew"/> has replaced. Null if it isn't there.</summary>
	string? AsideFile(string profileId, StoredVersion kept) => null;

	/// <summary>The text of the profile's file, or null if there is no such profile.</summary>
	string? Read(string profileId);

	/// <summary>A shared device file from the profile folder.</summary>
	/// <exception cref="ProfileException">It can't be read.</exception>
	DeviceFileDocument ReadDeviceFile(string name);

	/// <summary>The names of the shared device files in the profile folder.</summary>
	ImmutableArray<string> DeviceFiles() => [];

	/// <summary>Counts the changes of one device file, so that two editors don't overwrite each other.</summary>
	int DeviceFileRevision(string name) => 1;

	/// <summary>Replaces a device file, or makes one with this name.</summary>
	/// <param name="name">A plain file name. It comes from the browser.</param>
	/// <returns>The new revision.</returns>
	/// <exception cref="ProfileException">The name is no device file's, or the file can't be written.</exception>
	int WriteDeviceFile(string name, string json) => throw new NotSupportedException();

	/// <summary>Adds a device file that is named after the user's text. No other file is touched.</summary>
	/// <returns>Its file name.</returns>
	/// <exception cref="ProfileException">The file can't be written.</exception>
	string CreateDeviceFile(string name, string json) => throw new NotSupportedException();

	/// <summary>
	/// The device file that is the library of this PC. There is one for all profiles, and it is <see cref="DeviceLibrary.FileName"/>
	/// unless the profiles follow another one from before. It doesn't have to exist.
	/// </summary>
	string LibraryFile() => DeviceLibrary.FileName;

	/// <summary>
	/// Device files that were joined to the library. They are still in the folder, because versions name them, but nothing offers or
	/// follows them anymore: whatever names one follows the library, see <see cref="LibraryMove"/>.
	/// </summary>
	ImmutableArray<string> JoinedLibraries() => [];

	/// <summary>From now on this device file is the library, and these were joined to it.</summary>
	/// <exception cref="ProfileException">That can't be kept.</exception>
	void SetLibrary(string file, ImmutableArray<string> joined) => throw new NotSupportedException();

	/// <summary>The newest copy of the device library that can be read. The store makes them by itself. Null if there is none.</summary>
	StoredVersion? LibraryCopy() => null;

	/// <summary>The text of a copy. Null if it is gone or can't be read.</summary>
	string? ReadLibraryCopy(StoredVersion copy) => null;

	/// <summary>Makes the device library, where there is none or one that can't be read. That one is kept under another name.</summary>
	/// <param name="kept">Names the one that couldn't be read, for <see cref="TakeBackLibrary"/>. Null if there was none.</param>
	/// <returns>False if there is a library that can be read.</returns>
	/// <exception cref="ProfileException">The file can't be written.</exception>
	bool RenewLibrary(string json, out StoredVersion? kept) => throw new NotSupportedException();

	/// <summary>Takes back what <see cref="RenewLibrary"/> did, so that the library is gone or can't be read, as before.</summary>
	/// <returns>False if the library is another one since.</returns>
	/// <exception cref="ProfileException">The file can't be written.</exception>
	bool TakeBackLibrary(string json, StoredVersion? kept) => throw new NotSupportedException();

	/// <summary>
	/// Whether the profile runs with other devices than its shared device file has now. The file is written at once,
	/// and the process that runs has read it when it started.
	/// </summary>
	bool RunsWithOlderDevices(string profileId) => false;

	/// <summary>Counts the changes of one profile, so that two editors don't overwrite each other.</summary>
	int Revision(string profileId);

	/// <summary>
	/// Replaces the profile's file and keeps the new content as a version. The old content is kept
	/// too, if the newest version isn't the same.
	/// </summary>
	/// <returns>The new revision.</returns>
	/// <exception cref="ProfileException">The file can't be written.</exception>
	int Write(string profileId, string json);

	/// <summary>Replaces the profile's file, as <see cref="Write"/> does, but keeps no version.</summary>
	/// <returns>The new revision.</returns>
	/// <exception cref="ProfileException">The file can't be written.</exception>
	int Save(string profileId, string json) => Write(profileId, json);

	/// <summary>When the profile's file was written last. Null if that isn't known.</summary>
	DateTime? SavedAt(string profileId) => null;

	/// <summary>Adds a profile. Its file is named after it, and no other file is touched.</summary>
	/// <param name="name">Free text of the user.</param>
	/// <param name="json">The profile, with an id that no other one has.</param>
	/// <exception cref="ProfileException">The file can't be written.</exception>
	void Create(string name, string json);

	/// <summary>Makes one of several files with the same id a profile of its own. Its versions stay with the others.</summary>
	/// <param name="file">As in <see cref="StoredProfile.File"/> or <see cref="StoredProfile.Twins"/>.</param>
	/// <param name="newId">An id that no other one has.</param>
	/// <exception cref="ProfileException">The file can't be written, or no other one has its id.</exception>
	void GiveNewId(string file, string newId) => throw new NotSupportedException();

	/// <summary>
	/// Finds out what other programs have done to the files since the last call, or since the first one.
	/// What the store has written itself is no change.
	/// </summary>
	FolderChanges Refresh() => FolderChanges.None;

	/// <summary>The text that <see cref="WriteDraft"/> kept, or null if there is none.</summary>
	/// <exception cref="ProfileException">It can't be read.</exception>
	string? ReadDraft(string profileId, string branch);

	/// <summary>Keeps the changes that aren't applied, in place of the last ones. The profile's file and its versions stay as they are.</summary>
	/// <exception cref="ProfileException">The file can't be written.</exception>
	void WriteDraft(string profileId, string branch, string text);

	/// <summary>Does nothing if there is no draft.</summary>
	/// <exception cref="ProfileException">The file can't be deleted.</exception>
	void DeleteDraft(string profileId, string branch);

	/// <summary>The branches of a profile. Without a second one, that is <see cref="BranchList.Default"/>.</summary>
	BranchList Branches(string profileId) => BranchList.Default;

	/// <summary>The same for a list of the versions: each says what it changed since the one that is listed before it, see <see cref="VersionInfo.About"/>.</summary>
	BranchList DescribedBranches(string profileId) => Branches(profileId);

	/// <summary>What is stored on a branch, without its draft. Null if there is no such branch.</summary>
	/// <exception cref="ProfileException">It can't be read.</exception>
	string? ReadBranch(string profileId, string branch) => branch == BranchList.MainId ? Read(profileId) : null;

	/// <summary>As <see cref="Write"/>, but on this branch, which is the one that runs from then on.</summary>
	/// <exception cref="ProfileException">The files can't be written, or there is no such branch.</exception>
	int WriteBranch(string profileId, string? branch, string json) => Write(profileId, json);

	/// <summary>Adds a branch that nothing was applied on yet.</summary>
	/// <param name="source">The branch it comes from.</param>
	/// <param name="name">Gets a number if another branch has it.</param>
	/// <param name="start">The state it begins with. It is kept as a version, unless it is what is stored on the source.</param>
	/// <returns>Its id.</returns>
	/// <exception cref="ProfileException">The files can't be written, or there is no such source.</exception>
	string CreateBranch(string profileId, string source, string name, string start, string? id = null) => throw new NotSupportedException();

	/// <summary>As the other one, but it begins with a kept version, of whatever branch.</summary>
	/// <exception cref="ProfileException">The file can't be written, or there is no such version.</exception>
	string CreateBranch(string profileId, StoredVersion from, string name, string? id = null) => throw new NotSupportedException();

	/// <exception cref="ProfileException">The file can't be written, or there is no such branch.</exception>
	void RenameBranch(string profileId, string branch, string name) => throw new NotSupportedException();

	/// <summary>Removes a branch with its draft and its versions.</summary>
	/// <exception cref="ProfileException">It is the one that runs, another branch starts from it, or a file can't be changed.</exception>
	void DeleteBranch(string profileId, string branch) => throw new NotSupportedException();

	/// <summary>The kept versions of a profile, in any order. Empty if there are none.</summary>
	/// <exception cref="ProfileException">They can't be read.</exception>
	ImmutableArray<StoredVersion> Versions(string profileId);

	/// <summary>The text of a kept version, or null if there is no such version.</summary>
	/// <exception cref="ProfileException">It can't be read.</exception>
	string? ReadVersion(string profileId, StoredVersion version);

	/// <summary>Keeps a state of a branch that wasn't applied. What is stored on the branch stays as it is.</summary>
	/// <param name="name">Null for one that the app makes by itself.</param>
	/// <returns>Null if this store has no such versions.</returns>
	/// <exception cref="ProfileException">The files can't be written, or there is no such branch.</exception>
	StoredVersion? KeepVersion(string profileId, string branch, string json, string? name) => null;

	/// <summary>
	/// Keeps what a script gave, to compare the next import with it. On a branch that doesn't run, it is the branch's state
	/// from then on, and the next import of the script goes there too.
	/// </summary>
	/// <param name="script">The file name of the script.</param>
	/// <param name="name">What the version is called.</param>
	/// <returns>Null if the store keeps no versions.</returns>
	/// <exception cref="ProfileException">The file can't be written, or there is no such branch.</exception>
	StoredVersion? KeepImport(string profileId, string branch, string json, string script, string name) => null;

	/// <param name="name">Null takes the name away.</param>
	/// <exception cref="ProfileException">The file can't be written, or there is no such version.</exception>
	void NameVersion(string profileId, StoredVersion version, string? name) => throw new NotSupportedException();

	/// <param name="note">Null takes the note away.</param>
	/// <exception cref="ProfileException">The file can't be written, or there is no such version.</exception>
	void NoteVersion(string profileId, StoredVersion version, string? note) => throw new NotSupportedException();

	/// <summary>Remembers that a version has dealt with all of another one, see <see cref="VersionInfo.MergedFrom"/>.</summary>
	/// <exception cref="ProfileException">The file can't be written, or one of them is gone.</exception>
	void NoteMerge(string profileId, StoredVersion into, StoredVersion from) => throw new NotSupportedException();

	/// <summary>It isn't listed anymore, see <see cref="VersionInfo.DroppedAt"/>.</summary>
	/// <exception cref="ProfileException">A branch needs it, or there is no such version, or the file can't be changed.</exception>
	void DeleteVersion(string profileId, StoredVersion version) => throw new NotSupportedException();

	/// <summary>Makes one version of the two and all between them, see <see cref="BranchList.Squash"/>.</summary>
	/// <returns>The one that stays.</returns>
	/// <exception cref="ProfileException">They can't become one, or one of them is gone, or the file can't be changed.</exception>
	StoredVersion SquashVersions(string profileId, StoredVersion one, StoredVersion other) => throw new NotSupportedException();

	/// <summary>Brings back a deleted version, or what was merged into this one last.</summary>
	/// <exception cref="ProfileException">There is nothing to bring back, or the file can't be changed.</exception>
	void RestoreVersion(string profileId, StoredVersion version) => throw new NotSupportedException();

	/// <summary>The profile runs from now on with what is in its file, which is kept as a version if it isn't one yet.</summary>
	/// <exception cref="ProfileException">The files can't be written.</exception>
	void NoteStart(string profileId)
	{
	}

	/// <summary>Where the user was in each profile, the newest first. Also of profiles that are gone.</summary>
	ImmutableArray<LastPlace> LastPlaces() => [];

	/// <summary>Remembers where the user is now. If that fails, only the memory is missing, so nobody is told.</summary>
	void KeepPlace(LastPlace place)
	{
	}
}

/// <summary>Starting and stopping profiles from the editor. The work itself may finish later.</summary>
public interface IProfileControl
{
	/// <summary>Starts the profile again with its new content, if it is the one running.</summary>
	/// <returns>Whether it was running.</returns>
	bool RestartIfRunning(string profileId);

	/// <summary>
	/// Like <see cref="RestartIfRunning"/>, and says how the running profile gets its new content: whether its outputs
	/// stay as they are or are opened again, which a game sees.
	/// </summary>
	ProfileApplied ApplyIfRunning(string profileId) =>
		RestartIfRunning(profileId) ? ProfileApplied.Restarted : ProfileApplied.NotRunning;

	/// <summary>
	/// Gives a curve of the profile other numbers while it runs. Nothing is stored: the next Apply or start runs
	/// what the profile says.
	/// </summary>
	/// <param name="profileId">The profile.</param>
	/// <param name="curve">The curve's name, see <see cref="CurveTunes"/>.</param>
	/// <param name="values">The numbers that change, by the names they have in a profile.</param>
	/// <returns>Whether the profile runs and was told.</returns>
	bool Tune(string profileId, string curve, IReadOnlyDictionary<string, double> values) => false;

	/// <summary>
	/// Shows a value at an output of the running profile, whatever its rules say. It ends by itself a second after this was called last, so that
	/// nothing stays on when a page is gone.
	/// </summary>
	/// <param name="profileId">The profile.</param>
	/// <param name="test">Null ends it at once.</param>
	/// <returns>Whether the profile runs and was told.</returns>
	bool Test(string profileId, OutputTest? test) => false;

	/// <summary>Uses an output of the running profile in three seconds as if somebody pressed it, so that a game can be told what it is for.</summary>
	/// <param name="profileId">The profile.</param>
	/// <param name="send">Null ends it at once.</param>
	/// <returns>Whether the profile runs and was told.</returns>
	bool Send(string profileId, OutputSend? send) => false;

	void Run(string profileId);
	void Stop();

	/// <summary>Stops one profile, also if it is only paused while another one runs.</summary>
	void Stop(string profileId) => Stop();
}

/// <summary>What an Apply did to the profile that runs.</summary>
public enum ProfileApplied
{
	NotRunning,

	/// <summary>The running process took the new state. No output was let go that the new state still holds.</summary>
	TakenOver,

	/// <summary>The process was started again: every output was released and opened again.</summary>
	Restarted,
}

/// <summary>
/// One editor connection: takes a request as JSON text and gives the answer. It knows nothing about
/// sockets, so the same code is tested without one.
/// </summary>
/// <remarks>
/// The requests of one feature are in one file each (EditorSession.Telemetry.cs and so on). Such a file
/// answers its own request types and gives null for all others.
/// </remarks>
public sealed partial class EditorSession(IProfileStore store, Func<string> token, IProfileControl? control = null) : IDisposable
{
	public EditorSession(IProfileStore store, string token, IProfileControl? control = null) : this(store, () => token, control)
	{
	}

	/// <summary>5: a step of a macro can say what keeps it from working. 4: the values of a route also say where a smoothed output is. 3: a message with live values can say what keeps a part of the profile from working, see <see cref="LiveProblemsReader"/>.</summary>
	public const int ProtocolVersion = 5;

	/// <summary>Longer requests are refused before they are read.</summary>
	public const int MaxRequestBytes = 4 * 1024 * 1024;

	/// <summary>
	/// The same for whatever comes before a valid hello, which has less than 200. Everybody on this PC can send that, and
	/// must not be able to fill the memory with it.
	/// </summary>
	public const int MaxHelloBytes = 4 * 1024;

	private readonly List<Action> _OnClose = [];
	private bool _SaidHello;

	/// <summary>What the host offers beyond the profile files. Without a part, its requests answer with an error.</summary>
	public EditorServices Services { get; init; } = new();

	/// <summary>
	/// Sends an event to the page: a whole message without an id. Called on any thread, also while a
	/// request is handled. Null where nothing listens, as in tests.
	/// </summary>
	public Action<string>? Push { get; init; }

	/// <summary>Sends a message with live values to the page. Like <see cref="Push"/>, but there are many of them each second.</summary>
	public TelemetrySink? PushLive { get; init; }

	/// <summary>Runs when the connection ends, for what a request has started.</summary>
	private void OnClose(Action action) => _OnClose.Add(action);

	public void Dispose()
	{
		_Closed.Cancel();
		foreach (var action in _OnClose)
		{
			action();
		}

		_OnClose.Clear();
	}

	/// <summary>The page has said a valid hello.</summary>
	public bool IsOpen => _SaidHello;

	/// <summary>Set after a wrong token, or when there is a new one: the connection has to be closed.</summary>
	public bool IsRefused { get; private set; }

	public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

	/// <returns>The answer, or an empty text if it comes later through <see cref="Answer"/>.</returns>
	public string Handle(string request)
	{
		string reply;
		Task<string>? late;
		lock (_Handling)
		{
			reply = HandleNow(request);
			(late, _Late) = (_Late, null);
		}

		return late is null ? reply : late.GetAwaiter().GetResult();
	}

	private string HandleNow(string request)
	{
		JsonDocument document;
		try
		{
			document = JsonDocument.Parse(request);
		}
		catch (JsonException exception)
		{
			return NoRequest(exception.Message);
		}

		using (document)
		{
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object || TextOf(root, "type") is not { } type)
			{
				return NoRequest("A request is an object with a type.");
			}

			var id = NumberOf(root, "id");
			if (_SaidHello && IsRefused)
			{
				return Error(id, "hello.token", LinkIsOld);
			}

			if (type == "hello")
			{
				return Hello(root, id);
			}

			if (!_SaidHello)
			{
				IsRefused = true;
				return Error(id, "hello.missing", "The first request has to be hello.");
			}

			try
			{
				return type switch
				{
					"profiles.get" => GetProfiles(id),
					"profile.get" => GetProfile(root, id),
					"profile.validate" => Validate(root, id),
					"profile.apply" => Apply(root, id),
					"profile.run" => Run(root, id),
					"profile.activation" => SetActivation(root, id),
					"profile.precedence" => SetPrecedence(root, id),
					"profiles.whenNoProgramFits" => SetWhenNoProgramFits(root, id),
					"processes.get" => GetProcesses(id),
					"editor.focus" => EditorFocus(root, id),
					"profile.open" => OpenProfile(root, id),
					"versions.list" => GetVersions(root, id),
					"versions.get" => GetVersion(root, id),
					"versions.keep" => KeepVersion(root, id),
					"versions.name" => NameVersion(root, id),
					"versions.note" => NoteVersion(root, id),
					"versions.delete" => ChangeVersion(root, id, store.DeleteVersion),
					"versions.restore" => ChangeVersion(root, id, store.RestoreVersion),
					"versions.squash" => SquashVersions(root, id),
					_ => Telemetry(type, root, id) ?? Devices(type, root, id) ?? Profiles(type, root, id) ?? Custom(type, root, id)
					     ?? Builds(type, root, id) ?? BranchRequest(type, root, id) ?? Places(type, root, id) ?? Listen(type, root, id)
					     ?? VersionPrograms(type, root, id) ?? Tuning(type, root, id) ?? Testing(type, root, id) ?? Settings(type, root, id) ?? Connections(type, root, id) ?? Defaults(type, root, id) ?? Key(type, root, id) ?? Setup(type, root, id) ?? Macros(type, root, id) ?? Log(type, id) ?? Quit(type, id)
					     ?? Error(id, "request.unknown", $"There is no request '{type}'."),
				};
			}
			catch (ProfileException exception)
			{
				return Failed(id, exception);
			}
		}
	}

	/// <summary>An open page may go on after that. Whoever has not said hello yet may not: answers that nobody reads take memory.</summary>
	private string NoRequest(string message)
	{
		IsRefused |= !_SaidHello;
		return Error(null, "request.invalid", message);
	}

	// Everybody can send what these two read, before any token. JsonElement throws at a value of another kind, and at half of a
	// pair of characters, also in the name of a property.

	/// <returns>Null if there is no such text.</returns>
	private static string? TextOf(JsonElement root, string name)
	{
		try
		{
			return root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;
		}
		catch (InvalidOperationException)
		{
			return null;
		}
	}

	/// <returns>Null if there is no such whole number.</returns>
	private static long? NumberOf(JsonElement root, string name)
	{
		try
		{
			return root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var number) ? number : null;
		}
		catch (InvalidOperationException)
		{
			return null;
		}
	}

	private string Hello(JsonElement root, long? id)
	{
		var given = TextOf(root, "token") ?? string.Empty;

		if (!IsKey(given))
		{
			IsRefused = true;
			return Error(id, "hello.token", LinkIsOld);
		}

		if (NumberOf(root, "protocol") is not { } version || version is < OldestProtocol or > ProtocolVersion)
		{
			IsRefused = true;
			// Such a page was left open while the app was replaced. It shows this text, whatever its version.
			return Error(id, "hello.protocol", Updated);
		}

		_IsOldPage = version < ProtocolVersion;
		WatchStatus();
		WatchBuilds();
		JoinSessions();
		// A new key ends the pages that have joined. If it was made just before that, this page still has the old one.
		if (!IsKey(given))
		{
			IsRefused = true;
			return Error(id, "hello.token", LinkIsOld);
		}

		_SaidHello = true;
		return Reply(id, json =>
		{
			json.WriteNumber("protocol", ProtocolVersion);
			json.WriteString("build", Services.Build);
			json.WriteNumber("session", _Number);
			json.WriteBoolean("canQuit", Services.Quit is not null);
			WriteProfiles(json);
			WriteLastPlaces(json, store, store.List());
		});
	}

	/// <summary>Compared in constant time: another local program could measure answers.</summary>
	private bool IsKey(string given) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token()));

	private void WriteProfiles(Utf8JsonWriter json) => WriteProfiles(json, store, Services.Programs);

	private static void WriteProfiles(Utf8JsonWriter json, IProfileStore store, IProfilePrograms? programs)
	{
		json.WriteStartArray("profiles");
		foreach (var profile in store.List())
		{
			json.WriteStartObject();
			json.WriteString("profile", profile.Id);
			json.WriteString("name", profile.Name);
			json.WriteString("file", profile.File);
			WriteRunState(json, profile, programs);
			if (!profile.Twins.IsEmpty)
			{
				json.WriteStartArray("twins");
				foreach (var file in profile.Twins)
				{
					json.WriteStringValue(file);
				}

				json.WriteEndArray();
			}

			WriteBranches(json, store.Branches(profile.Id));
			json.WriteEndObject();
		}

		json.WriteEndArray();
		WriteUnreadable(json, store);
		WriteAutomation(json, programs);
	}

	private string GetProfile(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (StateOf(store, profileId, Text(root, "branch")) is not { } state)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			if (RefuseOldPage(state, id) is { } refusal)
			{
				return refusal;
			}

			// Read and written again, so that the page only ever gets what this version understands.
			var document = state.Read();
			RememberGiven(state);
			return Reply(id, json =>
			{
				json.WriteString("profile", profileId);
				json.WriteString("branch", state.Branch);
				json.WriteNumber("revision", state.Revision);
				json.WriteNumber("serial", Sessions.Serial(state.Key));
				json.WritePropertyName("document");
				json.WriteRawValue(ProfileJson.Write(document));
				WriteProblems(json, Check(document));
				WriteDraft(json, store, state);
				if (Sessions.Joined is { } joined && joined.Branches.Any(branch => IsAsJoined(branch, state)))
				{
					// For a page that has missed the event.
					json.WriteNumber("join", joined.Number);
				}

				if (document.DeviceFile is not null && store.RunsWithOlderDevices(profileId))
				{
					// Nothing of the profile is different, so the page could not know that Apply has something to do.
					json.WriteBoolean("devicesPending", true);
				}
			});
		}
	}

	private string Validate(JsonElement root, long? id)
	{
		if (!root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object)
		{
			return Error(id, "request.invalid", "profile.validate needs a document.");
		}

		Checked problems;
		try
		{
			var document = ProfileJson.Parse(element.GetRawText());
			problems = Check(document);
			if (problems.Custom == CustomBuildStatus.Ok && WithCustomCode(document) is { } profile)
			{
				// The code can refuse more than its description tells.
				return Later(id, async cancellation =>
				{
					var result = await CheckWithCodeAsync(profile, cancellation).ConfigureAwait(false);
					return Reply(id, json => WriteProblems(json, result));
				});
			}
		}
		catch (ProfileException exception)
		{
			// An unreadable document is an answer to the question, not a failed request.
			problems = new(exception.Problems);
		}

		return Reply(id, json => WriteProblems(json, problems));
	}

	private string Apply(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (!root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object)
		{
			return Error(id, "request.invalid", "profile.apply needs a document.");
		}

		int? based = root.TryGetProperty("baseRevision", out var baseRevision) && baseRevision.TryGetInt32(out var number) ? number : null;
		var makesOpen = root.TryGetProperty("open", out var open) && open.ValueKind == JsonValueKind.True;
		string branch;
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (StateOf(store, profileId, Text(root, "branch")) is not { } state)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			if (WhyNot(id, state, based, makesOpen) is { } refused)
			{
				return refused;
			}

			if (IsBehind(root, state))
			{
				return Behind(id);
			}

			branch = state.Branch;
		}

		var document = ProfileJson.Parse(element.GetRawText());
		if (!ProfileIds.Comparer.Equals(document.Id, profileId))
		{
			return Error(id, "profile.id", "The document is another profile than the one named.");
		}

		var serial = SerialOf(root);
		document = WithOwnStart(document);
		return WithCustomCode(document) is { } custom
			? AfterBuild(id, custom, problems => ApplyChecked(id, profileId, branch, document, problems, based, serial, makesOpen))
			: ApplyChecked(id, profileId, branch, document, Check(document), based, serial, makesOpen);
	}

	/// <summary>Why nothing can be applied on this state, or null.</summary>
	/// <param name="based">The revision that the page knows.</param>
	/// <param name="makesOpen">The user wants the branch to be the one that runs.</param>
	private static string? WhyNot(long? id, BranchState state, int? based, bool makesOpen)
	{
		// Another page can have made another branch the one that runs. This one must not go back to its own unasked.
		if (state.Running is not null && !makesOpen)
		{
			return Error(id, "branch.stale", "Another branch of this profile runs now.");
		}

		// The stored profile is another one by now. Its changes would be lost without a word.
		return based == state.Revision
			? null
			: Error(id, "revision.stale", "The profile was changed elsewhere since this page loaded it. Look at it again, then apply.");
	}

	/// <param name="serial">What the page knew when it asked, or null.</param>
	private string ApplyChecked(long? id, string profileId, string branch, ProfileDocument document, Checked problems, int? based, long? serial, bool makesOpen)
	{
		if (problems.HasErrors)
		{
			return Error(id, "profile.invalid", "The profile has problems that have to be fixed first.", problems.Problems);
		}

		var text = ProfileJson.Write(document) + "\n";
		BranchState applied;
		long now;
		bool hasDraft;
		lock (Sessions.Gate)
		{
			// The build of its code can take a minute.
			Sessions.NoticeFiles(store);
			if (StateOf(store, profileId, branch) is not { } state)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			if (WhyNot(id, state, based, makesOpen) is { } refused)
			{
				return refused;
			}

			// Edits that another page has made during that minute stay a draft, now of what is applied here.
			var later = serial is null || serial == Sessions.Serial(state.Key) ? null : ReadDraft(store, state)?.Document;
			var name = NameOf(profileId);
			var ran = store.Branches(profileId).Open;
			applied = new(profileId, branch, text, store.WriteBranch(profileId, branch, text), null);
			RememberGiven(applied);
			hasDraft = later is not null && ProfileJson.Write(later) + "\n" != text;
			try
			{
				if (hasDraft)
				{
					KeepDraft(applied, later!, DateTime.UtcNow, HashOf(text));
				}
				else
				{
					store.DeleteDraft(profileId, branch);
				}
			}
			catch (ProfileException)
			{
				// The profile is applied, which counts. What is left is a draft of an older state, and the page says so.
			}

			now = TellState(Sessions, store, applied, "applied", this);
			if (ran != branch && StateOf(store, profileId, ran) is { } before)
			{
				// It is as it was, but doesn't run anymore. This page may have it open in the background too.
				TellState(Sessions, store, before, "branch", null);
			}

			if (NameOf(profileId) != name || ran != branch)
			{
				TellList(Sessions, store, this, []);
			}
		}

		// When the profile's program or its declared devices have changed, another process takes the outputs as they are.
		// With other outputs, the process is started again and they are let go. Both count as opened again here.
		var how = control?.ApplyIfRunning(profileId) ?? ProfileApplied.NotRunning;
		if (how != ProfileApplied.NotRunning)
		{
			TellApplied(applied, how == ProfileApplied.Restarted);
		}

		return Reply(id, json =>
		{
			json.WriteString("profile", profileId);
			json.WriteNumber("revision", applied.Revision);
			json.WriteNumber("serial", now);
			json.WriteBoolean("restarted", how != ProfileApplied.NotRunning);
			if (how != ProfileApplied.NotRunning)
			{
				json.WriteBoolean("outputsRecreated", how == ProfileApplied.Restarted);
			}

			WriteProblems(json, problems);
			if (hasDraft)
			{
				WriteDraft(json, store, applied);
			}
		});
	}

	private string? NameOf(string profileId) =>
		store.List().FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, profileId))?.Name;

	private string Run(JsonElement root, long? id)
	{
		if (control is null)
		{
			return Error(id, "run.unavailable", "Profiles can only be started from the SharpSticks icon here.");
		}

		var mode = root.TryGetProperty("mode", out var element) ? element.GetString() : null;
		switch (mode)
		{
			case "stop":
				if (Text(root, "profile") is { } running)
				{
					control.Stop(running);
				}
				else
				{
					control.Stop();
				}

				break;
			case "automatic":
				if (Services.Programs is not { } programs)
				{
					return Error(id, "run.unavailable", "Programs start no profiles here.");
				}

				programs.Automatic();
				break;
			case "manual":
				var profileId = ProfileId(root);
				if (store.Read(profileId) is not { } stored)
				{
					return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
				}

				if (store.List().FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, profileId)) is { Twins: [var twin, ..] } first)
				{
					return Error(id, "profile.twins", $"{first.File} and {twin} have the same id. Give one of them a new one first.");
				}

				// Edits that only wait for their code are what the user wants to run.
				ProfileDocument? waiting;
				lock (Sessions.Gate)
				{
					waiting = Settle(profileId) ? null : Waiting(profileId)?.Document;
					stored = store.Read(profileId) ?? stored;
				}

				if (waiting is not null && WithCustomCode(waiting) is { } edited && !Check(waiting).HasErrors)
				{
					var json = ProfileJson.Write(waiting);
					return AfterBuild(id, edited, problems =>
					{
						lock (Sessions.Gate)
						{
							Settle(profileId, (json, problems));
						}

						return Start(Check(ProfileJson.Parse(store.Read(profileId) ?? stored)));
					});
				}

				// An imported profile is stored with its errors. Told here, the page can say so; later, only the tray could.
				var document = ProfileJson.Parse(stored);
				return WithCustomCode(document) is { } custom ? AfterBuild(id, custom, Start) : Start(Check(document));

				string Start(Checked problems)
				{
					if (problems.HasErrors)
					{
						return Error(id, "profile.invalid", "The profile has problems that have to be fixed first.", problems.Problems);
					}

					// Asked before the start: from then on, every draft is one that waits for Apply.
					var isOlder = Waiting(profileId) is not null;
					control.Run(profileId);
					return Reply(id, json =>
					{
						// It runs, but not as the user sees it.
						if (isOlder && store.SavedAt(profileId) is { } savedAt)
						{
							json.WriteString("startedWith", savedAt);
						}
					});
				}
			default:
				return Error(id, "request.invalid", "The mode is manual, stop or automatic.");
		}

		return Reply(id, static _ => { });
	}

	private string GetVersions(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (store.Read(profileId) is null)
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		var versions = store.Versions(profileId);
		var branches = store.DescribedBranches(profileId);
		string[] names = [..versions.Select(static version => version.Version)];
		var runs = IsRunning(profileId) ? branches.Listed(branches.Find(branches.Open)?.Applied, names) : null;
		return Reply(id, json =>
		{
			json.WriteString("profile", profileId);
			json.WriteStartArray("versions");
			foreach (var version in versions.Where(version => !branches.IsDropped(version.Version)).OrderByDescending(static version => version.SavedAt))
			{
				json.WriteStartObject();
				json.WriteString("version", version.Version);
				json.WriteString("savedAt", version.SavedAt.UtcDateTime);
				var info = branches.Versions.GetValueOrDefault(version.Version);
				// A named version stays when its branch is removed. It then belongs to all.
				if (branches.Find(branches.BranchOf(version.Version)) is { } branch)
				{
					json.WriteString("branch", branch.Id);
				}

				// The version it was made from. It can be one on another branch.
				if (branches.Listed(branches.InfoOf(version.Version, names).Parent, names) is { } parent)
				{
					json.WriteString("parent", parent);
				}

				if (branches.Listed(info?.MergedFrom, names) is { } mergedFrom)
				{
					json.WriteString("mergedFrom", mergedFrom);
				}

				// For how many it stands, with itself.
				if (info?.Merged is { } count)
				{
					json.WriteNumber("merged", count);
				}

				if (info?.Merges is { IsEmpty: false })
				{
					json.WriteBoolean("canRestore", true);
				}

				if (info?.Import is not null)
				{
					json.WriteBoolean("import", true);
				}

				json.WriteString("kind", info?.Kind ?? "applied");
				if (info?.Name is { } name)
				{
					json.WriteString("name", name);
				}

				if (info?.Note is { } note)
				{
					json.WriteString("note", note);
				}

				if (info?.About is { } about)
				{
					json.WriteString("about", about);
				}

				if (version.Version == runs)
				{
					json.WriteBoolean("runs", true);
				}

				json.WriteEndObject();
			}

			json.WriteEndArray();
		});
	}

	/// <summary>The user keeps what the branch is now, with a name.</summary>
	private string KeepVersion(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		var name = VersionName(root) ?? throw Invalid("The version needs a name.");
		lock (Sessions.Gate)
		{
			if (StateOf(store, profileId, Text(root, "branch")) is not { } state)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			// The newest one may be just that state already. One with a name stays what the user has made of it.
			var version = KeepVersion(state, 1, name);
			if (version is null)
			{
				version = NewestVersion(state)!.Value.Version;
				if (store.Branches(profileId).Versions.GetValueOrDefault(version.Version)?.Name is null)
				{
					store.NameVersion(profileId, version, name);
				}
				else
				{
					version = KeepVersion(state, 0, name)!;
				}
			}

			TellVersions(profileId, this);
			return Reply(id, json => json.WriteString("version", version.Version));
		}
	}

	private string NameVersion(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		var name = VersionName(root);
		if (Text(root, "version") is not { } text || StoredVersion.Parse(text) is not { } version)
		{
			return Error(id, "request.invalid", "The request needs the name of a version, as versions.list gives it.");
		}

		lock (Sessions.Gate)
		{
			store.NameVersion(profileId, version, name);
			TellVersions(profileId, this);
			return Reply(id, static _ => { });
		}
	}

	public const int MaxNoteLength = 1000;

	private string NoteVersion(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (Text(root, "version") is not { } text || StoredVersion.Parse(text) is not { } version)
		{
			return Error(id, "request.invalid", "The request needs the name of a version, as versions.list gives it.");
		}

		var note = Text(root, "note")?.Trim() switch
		{
			null or "" => null,
			{ Length: <= MaxNoteLength } typed => typed,
			_ => throw Invalid($"The note of a version has up to {MaxNoteLength} characters."),
		};
		lock (Sessions.Gate)
		{
			store.NoteVersion(profileId, version, note);
			TellVersions(profileId, this);
			return Reply(id, static _ => { });
		}
	}

	/// <summary>Neighboring versions become one. <c>from</c> and <c>to</c> are the ends, in any order.</summary>
	private string SquashVersions(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (Text(root, "from") is not { } from || StoredVersion.Parse(from) is not { } one || Text(root, "to") is not { } to || StoredVersion.Parse(to) is not { } other)
		{
			return Error(id, "request.invalid", "The request needs the names of two versions, as versions.list gives them.");
		}

		lock (Sessions.Gate)
		{
			var stays = store.SquashVersions(profileId, one, other);
			TellVersions(profileId, this);
			return Reply(id, json => json.WriteString("version", stays.Version));
		}
	}

	private string ChangeVersion(JsonElement root, long? id, Action<string, StoredVersion> change)
	{
		var profileId = ProfileId(root);
		if (Text(root, "version") is not { } text || StoredVersion.Parse(text) is not { } version)
		{
			return Error(id, "request.invalid", "The request needs the name of a version, as versions.list gives it.");
		}

		lock (Sessions.Gate)
		{
			change(profileId, version);
			TellVersions(profileId, this);
			return Reply(id, static _ => { });
		}
	}

	/// <summary>Null if it has none, or only spaces.</summary>
	private static string? VersionName(JsonElement root) => Text(root, "name")?.Trim() switch
	{
		null or "" => null,
		{ Length: <= MaxNameLength } name => name,
		_ => throw Invalid($"The name of a version has up to {MaxNameLength} characters."),
	};

	private string GetVersion(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);

		// The name becomes part of a path, so nothing but the names the host makes itself gets through.
		if (!root.TryGetProperty("version", out var element) || element.ValueKind != JsonValueKind.String
		    || StoredVersion.Parse(element.GetString()!) is not { } version)
		{
			return Error(id, "request.invalid", "The request needs the name of a version, as versions.list gives it.");
		}

		if (store.Read(profileId) is null)
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		if (store.ReadVersion(profileId, version) is not { } text)
		{
			return Error(id, "version.unknown", $"There is no version '{version.Version}' of this profile.");
		}

		var kept = ProfileJson.Parse(text);
		var info = store.Branches(profileId).Versions.GetValueOrDefault(version.Version);
		var (now, used) = LibraryMove.Now(store, kept, info?.Devices, KindsOf);
		var document = Restored(profileId, now, info?.Globals);
		return Reply(id, json =>
		{
			json.WriteString("profile", profileId);
			json.WriteString("version", version.Version);
			if (used is { } devices)
			{
				// Of a shared device file, which may have lost them since.
				json.WritePropertyName("usedDevices");
				json.WriteRawValue(ProfileJson.Write(new DeviceFileDocument { FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = devices }));
			}

			// What it had then is about the file that it named.
			if (ReferenceEquals(now, kept) && info?.Library is { } library)
			{
				json.WriteString("library", library);
			}

			json.WritePropertyName("document");
			json.WriteRawValue(ProfileJson.Write(document));
			WriteProblems(json, Check(document));
		});
	}

	/// <summary>Checks with what is known now. If the profile has custom code, this starts its build.</summary>
	private Checked Check(ProfileDocument document)
	{
		try
		{
			if (WithCustomCode(document) is { } custom)
			{
				var state = Services.Builds!.Get(custom);
				return new(ProfileValidator.Validate(custom, state.Kinds), state.Status);
			}

			return new(ProfileValidator.Validate(LoadedProfile.FromDocument(document, store.ReadDeviceFile)));
		}
		catch (ProfileException exception)
		{
			return new(exception.Problems);
		}
	}

	private static string ProfileId(JsonElement root) =>
		root.TryGetProperty("profile", out var element) && element.ValueKind == JsonValueKind.String
			? element.GetString()!
			: throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error,
				Code = "request.invalid",
				Path = "profile",
				Message = "The request needs the id of a profile.",
			});

	private static void WriteProblems(Utf8JsonWriter json, Checked problems)
	{
		if (problems.Custom is { } custom and not CustomBuildStatus.None)
		{
			json.WriteString("custom", Name(custom));
		}

		WriteProblems(json, problems.Problems);
	}

	private static void WriteProblems(Utf8JsonWriter json, ImmutableArray<ProfileProblem> problems)
	{
		json.WriteStartArray("problems");
		foreach (var problem in problems)
		{
			json.WriteStartObject();
			json.WriteString("severity", problem.Severity == ProblemSeverity.Error ? "error" : "warning");
			json.WriteString("code", problem.Code);
			json.WriteString("path", problem.Path);
			json.WriteString("message", problem.Message);
			json.WriteStartArray("ids");
			foreach (var id in problem.Ids.IsDefault ? [] : problem.Ids)
			{
				json.WriteStringValue(id);
			}

			json.WriteEndArray();
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	private static string Reply(long? id, Action<Utf8JsonWriter> write) => Message("reply", id, write);

	private static string Error(long? id, string code, string message, ImmutableArray<ProfileProblem> problems = default) =>
		Message("error", id, json =>
		{
			json.WriteString("code", code);
			json.WriteString("message", message);
			WriteProblems(json, problems.IsDefault ? [] : problems);
		});

	private static string Message(string type, long? id, Action<Utf8JsonWriter> write)
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			json.WriteString("type", type);
			if (id is { } number)
			{
				json.WriteNumber("id", number);
			}

			write(json);
			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}
}
