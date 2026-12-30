using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A shared device file as the app has it.</summary>
/// <param name="Revision">Which state that is. The app refuses to replace a later one.</param>
/// <param name="Document">Null if it is gone or can't be read.</param>
/// <param name="Failure">Why there is no document.</param>
/// <param name="UsedBy">The profiles whose file names it, by id, with their names.</param>
public sealed record SharedDeviceFile(string Name, int Revision, DeviceFileDocument? Document, string? Failure, ImmutableArray<(string Id, string Name)> UsedBy)
{
	public ImmutableSortedDictionary<string, DeviceDto>? Devices => Document is null ? null : Document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;

	/// <summary>As the lists show it.</summary>
	public bool IsGone => Document is null && Failure is null;
}

/// <summary>What has become of the library that a workspace follows.</summary>
public sealed record LibraryNews
{
	/// <summary>The library as the workspace has it from now on.</summary>
	public required ImmutableSortedDictionary<string, DeviceDto> Library { get; init; }

	/// <summary>As the file is. <see cref="Library"/> is something else if there are changes of this page that aren't saved yet.</summary>
	public required ImmutableSortedDictionary<string, DeviceDto> Stored { get; init; }

	/// <summary>Changes made here are on top, so they still have to be saved.</summary>
	public required bool IsMerged { get; init; }
}

/// <summary>
/// The device library, and the shared device files of before, which are the library of the profiles that name them.
/// </summary>
/// <remarks>
/// The app stores a profile that follows a library with only what it has itself. In this page such a profile has the devices
/// that are in effect, so that everything that shows or changes devices works on it as on any other profile, and beside them
/// where they come from (<see cref="FollowedDevices"/>). Every document that comes from the app goes through
/// <see cref="Whole"/>. A change of a device goes to the library or to the profile, see <see cref="GoesToLibrary"/>, and the
/// library's file is written before the profile is saved.
/// </remarks>
public sealed class SharedDevices
{
	private static readonly ImmutableSortedDictionary<string, DeviceDto> None = ImmutableSortedDictionary<string, DeviceDto>.Empty;

	private readonly Dictionary<string, SharedDeviceFile> _Files = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>What the library of each workspace was when it was last the file's: the file's name and its devices then.</summary>
	private readonly ConditionalWeakTable<Workspace, Tuple<string, ImmutableSortedDictionary<string, DeviceDto>?>> _Known = [];

	/// <summary>Every state of a file's devices that the app has given or taken. A workspace that has one of them has not changed the library itself.</summary>
	private readonly ConditionalWeakTable<ImmutableSortedDictionary<string, DeviceDto>, object> _Served = [];

	private static readonly SharedDevices _OfPage = new();
	private static readonly AsyncLocal<SharedDevices?> _OfTest = new();

	/// <summary>The one of this page. A page has one app.</summary>
	public static SharedDevices Current => _OfTest.Value ?? _OfPage;

	/// <summary>For tests, which have several pages at the same time: whatever this call leads to has its own.</summary>
	internal static void Use(SharedDevices devices) => _OfTest.Value = devices;

	/// <summary>
	/// "Changes go to": a change of a device that follows the library is one of the library, for all profiles. Otherwise it
	/// stays in the profile and wins over the library. One choice for the whole editor.
	/// </summary>
	public bool GoesToLibrary
	{
		get;
		set
		{
			if (field != value)
			{
				field = value;
				Changed?.Invoke();
			}
		}
	} = true;

	public event Action? Changed;

	/// <summary>Those that exist, by name.</summary>
	public IEnumerable<SharedDeviceFile> Files => _Files.Values.Where(static file => !file.IsGone).OrderBy(static file => file.Name, StringComparer.OrdinalIgnoreCase);

	public SharedDeviceFile? Find(string? name) => name is null ? null : _Files.GetValueOrDefault(name);

	/// <summary>The copy that can take the place of the device library. Null while that can be read, and without a copy.</summary>
	public StoredVersion? LibraryCopy { get; private set; }

	/// <summary>The file that is the device library of this PC, as the app says. It doesn't have to exist.</summary>
	public string LibraryFile { get; private set; } = DeviceLibrary.FileName;

	/// <summary>See <see cref="JoinedLibraries.Number"/>. Null if no joining of libraries can be taken back anymore.</summary>
	public int? Joined { get; private set; }

	/// <summary>Null if there is none.</summary>
	public SharedDeviceFile? Library => Find(LibraryFile);

	public bool IsLibrary(string? name) => string.Equals(name, LibraryFile, StringComparison.OrdinalIgnoreCase);

	/// <summary>Profiles follow two device files, or this one follows another than the library, so the user has to see which is which.</summary>
	/// <param name="followed">What the open profile follows. Null for none.</param>
	public bool HasSeveral(string? followed) => followed is not null && !IsLibrary(followed) || Files.Any(file => !IsLibrary(file.Name) && !file.UsedBy.IsEmpty);

	private void ReadLibrary(JsonElement message)
	{
		LibraryCopy = message.TryGetProperty("libraryCopy", out var copy) ? StoredVersion.Parse(copy.GetString()!) : null;
		LibraryFile = message.TryGetProperty("library", out var name) ? name.GetString()! : LibraryFile;
		Joined = message.TryGetProperty("joined", out var joined) ? joined.GetInt32() : null;
	}

	/// <param name="reply">The answer to deviceFiles.get.</param>
	public void Load(JsonElement reply)
	{
		ReadLibrary(reply);
		var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var file in reply.GetProperty("files").EnumerateArray())
		{
			listed.Add(Read(file).Name);
		}

		foreach (var gone in _Files.Keys.Where(name => !listed.Contains(name)).ToList())
		{
			_Files.Remove(gone);
		}

		Changed?.Invoke();
	}

	/// <param name="message">The event deviceFile.changed, or the answer to library.renew or library.takeBack.</param>
	public SharedDeviceFile Take(JsonElement message)
	{
		ReadLibrary(message);
		var file = Read(message);
		Changed?.Invoke();
		return file;
	}

	/// <summary>This page has written the file.</summary>
	public SharedDeviceFile Saved(string name, int revision, DeviceFileDocument document)
	{
		var file = new SharedDeviceFile(name, revision, document, null, Find(name)?.UsedBy ?? []);
		Keep(file);
		Changed?.Invoke();
		return file;
	}

	/// <summary>This page has made the device library.</summary>
	public void Made(string name, int revision, DeviceFileDocument document)
	{
		LibraryFile = name;
		Saved(name, revision, document);
	}

	private SharedDeviceFile Read(JsonElement json)
	{
		var name = json.GetProperty("name").GetString()!;
		DeviceFileDocument? document = null;
		var failure = json.TryGetProperty("message", out var message) ? message.GetString() : null;
		if (json.TryGetProperty("document", out var element))
		{
			try
			{
				document = ProfileJson.ParseDevices(element.GetRawText());
			}
			catch (ProfileException exception)
			{
				failure = exception.Reason;
			}
		}

		var file = new SharedDeviceFile(name, json.GetProperty("revision").GetInt32(), document, failure,
			[..json.GetProperty("usedBy").EnumerateArray().Select(static user => (user.GetProperty("profile").GetString()!, user.GetProperty("name").GetString()!))]);
		Keep(file);
		return file;
	}

	private void Keep(SharedDeviceFile file)
	{
		// The same devices stay the same object, so that a document with them is not another one.
		if (Find(file.Name) is { Document: { } old } before && file.Document is { } now && IsSame(before.Devices, file.Devices))
		{
			file = file with { Document = now with { Devices = old.Devices } };
		}

		_Files[file.Name] = file;
		if (file.Devices is { } devices)
		{
			_Served.AddOrUpdate(devices, this);
		}
	}

	// ---- Documents -------------------------------------------------------------------------------

	/// <summary>A document of the app as this page works with it: with the devices in effect, if it follows a library that can be read, and without those that it ignores.</summary>
	public ProfileDocument Whole(ProfileDocument document) =>
		FollowedDevices.Of(document, Find(document.DeviceFile)?.Devices);

	/// <inheritdoc cref="Whole"/>
	public static ProfileDocument Parse(string json) => Current.Whole(ProfileJson.Parse(json));

	/// <summary>The text of a document for the app.</summary>
	public static string Text(ProfileDocument document) => ProfileJson.Write(document);

	/// <summary>
	/// Whether two states are the same, also in the library that they follow. That is not in their text, and may have changes
	/// that aren't in its file yet.
	/// </summary>
	public static bool IsSame(ProfileDocument one, ProfileDocument other) =>
		ReferenceEquals(one, other) || ProfileJson.Write(one) == ProfileJson.Write(other) && IsSame(one.Followed?.Library, other.Followed?.Library);

	/// <summary>The profile with its devices, wherever they are, for checks.</summary>
	/// <exception cref="ProfileException">It names a device file that isn't there.</exception>
	public static LoadedProfile Load(ProfileDocument document) => document is { Followed: { Library: { } library } followed, Devices: { } devices }
		? new()
		{
			Document = FollowedDevices.Stored(document),
			Devices = devices,
			Ignored = DeviceLibrary.Ignored(library, followed.Own),
			Offered = DeviceLibrary.Offered(library, followed.Own),
			Missing = DeviceLibrary.Missing(library, followed.Own),
		}
		: LoadedProfile.FromDocument(FollowedDevices.Stored(document));

	/// <summary>
	/// A state that somebody has made from another one, with everything in its place: a change of the devices goes to the
	/// library or to the profile, and a state from elsewhere, such as an older version, follows the library as it is now.
	/// </summary>
	/// <param name="goesToLibrary">Null for the user's choice.</param>
	internal ProfileDocument Settle(ProfileDocument before, ProfileDocument next, bool? goesToLibrary = null)
	{
		if (next.DeviceFile is not { } name)
		{
			return next.Followed is { IsAlone: true } alone && ReferenceEquals(alone.Whole, next.Devices) ? next : FollowedDevices.Of(next, null);
		}

		if (next is { Followed: { Library: { } from } followed, Devices: { } devices } && !ReferenceEquals(devices, followed.Whole))
		{
			var (library, own) = goesToLibrary ?? GoesToLibrary
				? DeviceLibrary.Change(from, followed.Own, devices)
				: new(from, DeviceLibrary.Own(from, followed.Own, devices));
			next = next with { Followed = new() { Library = library, Own = own, Whole = devices } };
			if (ReferenceEquals(from, before.Followed?.Library))
			{
				return next;
			}
		}

		var now = FollowedDevices.IsSameFile(before, next) && before.Followed is { Library: { } known } ? known : Find(name)?.Devices;
		return next.Followed is { } follows && ReferenceEquals(follows.Library, now) && ReferenceEquals(follows.Whole, next.Devices) ? next : FollowedDevices.Of(next, now);
	}

	/// <summary>Whether two states of the devices are the same.</summary>
	public static bool IsSame(ImmutableSortedDictionary<string, DeviceDto>? one, ImmutableSortedDictionary<string, DeviceDto>? other) =>
		ReferenceEquals(one, other) || one is not null && other is not null && TextOf(one) == TextOf(other);

	private static string TextOf(ImmutableSortedDictionary<string, DeviceDto> devices) =>
		ProfileJson.Write(new DeviceFileDocument { FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = devices });

	// ---- Versions --------------------------------------------------------------------------------

	private readonly ConditionalWeakTable<ProfileDocument, ImmutableSortedDictionary<string, DeviceDto>> _Used = [];

	/// <summary>A version of a profile has used these devices of its file, as the app has noted then: names and hardware only.</summary>
	public void NoteUsed(ProfileDocument version, ImmutableSortedDictionary<string, DeviceDto>? devices)
	{
		if (devices is not null)
		{
			_Used.AddOrUpdate(version, devices);
		}
	}

	private readonly ConditionalWeakTable<ProfileDocument, string> _Stamps = [];
	private Tuple<ProfileDocument, ImmutableSortedDictionary<string, DeviceDto>, bool>? _Compared;

	/// <summary>What a version had from its library then, see <see cref="DeviceLibrary.Stamp"/>.</summary>
	public void NoteLibrary(ProfileDocument version, string stamp) => _Stamps.AddOrUpdate(version, stamp);

	/// <summary>Whether the library has other things for a version now than it had then. Null if nobody knows.</summary>
	public bool? HasLibraryChanged(ProfileDocument version)
	{
		if (version.DeviceFile is not { } name || Find(name)?.Devices is not { } now || !_Stamps.TryGetValue(version, out var stamp))
		{
			return null;
		}

		if (_Compared is not var (known, devices, _) || !ReferenceEquals(known, version) || !ReferenceEquals(devices, now))
		{
			_Compared = new(version, now, DeviceLibrary.Stamp(FollowedDevices.Stored(version), now) != stamp);
		}

		return _Compared.Item3;
	}

	/// <summary>The version with the library as another state has it. What it used stays known.</summary>
	public ProfileDocument WithLibraryOf(ProfileDocument version, ProfileDocument now)
	{
		var result = FollowedDevices.Of(version, now.Followed?.Library);
		if (_Used.TryGetValue(version, out var used))
		{
			_Used.AddOrUpdate(result, used);
		}

		if (_Stamps.TryGetValue(version, out var stamp))
		{
			_Stamps.AddOrUpdate(result, stamp);
		}

		return result;
	}

	/// <summary>
	/// A state of another branch as it is with the libraries of now, to take something over from it. If its file is gone while
	/// there is a library, it follows that: nothing may get the name of a file that nobody has.
	/// </summary>
	/// <param name="ours">What gets it. What both follow is the same, whatever has become of the file.</param>
	public ProfileDocument OfNow(ProfileDocument state, ProfileDocument ours)
	{
		if (state.DeviceFile is null)
		{
			return state;
		}

		if (FollowedDevices.IsSameFile(state, ours))
		{
			return ReferenceEquals(state.Followed?.Library, ours.Followed?.Library) ? state : WithLibraryOf(state, ours);
		}

		var file = Find(state.DeviceFile);
		if (file is null or { IsGone: true } && Library is { Document: not null })
		{
			return Whole(FollowedDevices.Stored(state) with { DeviceFile = LibraryFile });
		}

		return ReferenceEquals(state.Followed?.Library, file?.Devices) ? state : Whole(state);
	}

	/// <summary>The devices that a version used and that its file doesn't have anymore, so that they can be added again.</summary>
	public ImmutableSortedDictionary<string, DeviceDto> Lost(ProfileDocument version) =>
		version.DeviceFile is { } name && Find(name)?.Devices is { } now && _Used.TryGetValue(version, out var used)
			? used.RemoveRange(now.Keys.Where(key => used.Keys.Contains(key, ProfileIds.Comparer)).SelectMany(key => used.Keys.Where(other => ProfileIds.Comparer.Equals(other, key))))
			: None;

	// ---- Workspaces ------------------------------------------------------------------------------

	/// <summary>The library of the workspace is the file's as it is now: it was just loaded, or just saved.</summary>
	public void Note(Workspace work)
	{
		_Unanswered.Remove(work);
		_Known.Remove(work);
		if (work.Document.DeviceFile is { } name)
		{
			_Known.Add(work, new(name, Find(name)?.Devices));
		}
	}

	/// <summary>What the file was sent from a workspace without an answer, so that nobody knows whether it has that.</summary>
	private readonly ConditionalWeakTable<Workspace, Tuple<string, ImmutableSortedDictionary<string, DeviceDto>>> _Unanswered = [];

	public bool HasUnanswered(Workspace work) => _Unanswered.TryGetValue(work, out _);
	public void NoteUnanswered(Workspace work, string name, ImmutableSortedDictionary<string, DeviceDto> sent) => _Unanswered.AddOrUpdate(work, new(name, sent));

	/// <summary>The file was asked for since, and followed.</summary>
	public void ForgetUnanswered(Workspace work) => _Unanswered.Remove(work);

	/// <summary>
	/// The workspace still has the library of a file that is gone or can't be read anymore. It must not go on as if
	/// it were there: the profile can't start. Not while it was changed here, which would lose that.
	/// </summary>
	public bool IsLost(Workspace work) =>
		work.Document is { DeviceFile: { } name, Followed.Library: { } mine } && Find(name) is not { Document: not null }
		&& (!_Known.TryGetValue(work, out var noted) || noted.Item2 is null || IsSame(mine, noted.Item2));

	/// <summary>What the workspace has to take over, because the file is another one than it knows. Null if there is nothing new.</summary>
	public LibraryNews? Newer(Workspace work)
	{
		if (work.Document is not { DeviceFile: { } name, Followed: { } followed } || Find(name)?.Devices is not { } theirs)
		{
			return null;
		}

		var mine = followed.Library;
		var known = _Known.TryGetValue(work, out var noted) && string.Equals(noted.Item1, name, StringComparison.OrdinalIgnoreCase) ? noted.Item2 : null;
		if (known is not null && mine is not null && IsSame(known, theirs))
		{
			return null;
		}

		_Known.Remove(work);
		_Known.Add(work, new(name, theirs));
		if (_Unanswered.TryGetValue(work, out var sent))
		{
			// What the file has of it is this page's own, and not something that somebody else has changed.
			_Unanswered.Remove(work);
			if (known is not null && string.Equals(sent.Item1, name, StringComparison.OrdinalIgnoreCase))
			{
				known = DeviceLibrary.Taken(theirs, known, sent.Item2);
			}
		}

		if (known is null && mine is not null && !_Served.TryGetValue(mine, out _))
		{
			// Changed here before anybody noted what it was. It is written to the file as it is.
			return null;
		}

		// Not known otherwise: the profile came to this file by undo or from somewhere else, and the file wins.
		var isUnchanged = mine is null || known is null || IsSame(mine, known);
		var library = isUnchanged ? theirs : DeviceLibrary.Combine(theirs, known!, mine!);
		return IsSame(library, mine) ? null : new() { Library = library, Stored = theirs, IsMerged = !isUnchanged && !IsSame(library, theirs) };
	}

	/// <summary>The file with the library as the workspace has it, if it was changed here and so has to be written. Null if not.</summary>
	public (SharedDeviceFile File, DeviceFileDocument Document)? ToSave(Workspace work)
	{
		if (work.Document is not { DeviceFile: { } name, Followed.Library: { } mine } || Find(name) is not { Document: { } document } file || IsSame(mine, file.Devices))
		{
			return null;
		}

		// As it was when the file was another one: the newer file is taken over first, see Newer.
		var known = _Known.TryGetValue(work, out var noted) && string.Equals(noted.Item1, name, StringComparison.OrdinalIgnoreCase) ? noted.Item2 : null;
		return (known is null ? _Served.TryGetValue(mine, out _) : IsSame(mine, known)) ? null : (file, document with { Devices = mine });
	}
}