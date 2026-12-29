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

/// <summary>
/// The shared device files of the profile folder (library design, "Sharing devices between profiles").
/// </summary>
/// <remarks>
/// The app stores a profile that uses one without devices. In this page such a profile has both: the name of the file and
/// the file's devices, so that everything that shows or changes devices works on it as on any other profile. Every
/// document that comes from the app goes through <see cref="Whole"/>, and every one that is sent through <see cref="Text"/>.
/// Devices that were changed here are written to the file before the profile is saved.
/// </remarks>
public sealed class SharedDevices
{
	private static readonly ImmutableSortedDictionary<string, DeviceDto> None = ImmutableSortedDictionary<string, DeviceDto>.Empty;

	private readonly Dictionary<string, SharedDeviceFile> _Files = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>What the devices of each workspace were when they were last the file's: the file's name and its devices then.</summary>
	private readonly ConditionalWeakTable<Workspace, Tuple<string, ImmutableSortedDictionary<string, DeviceDto>?>> _Known = [];

	/// <summary>Every state of a file's devices that the app has given or taken. A workspace that has one of them has not changed its devices itself.</summary>
	private readonly ConditionalWeakTable<ImmutableSortedDictionary<string, DeviceDto>, object> _Served = [];

	/// <summary>The one of this page. A page has one app.</summary>
	public static SharedDevices Current { get; } = new();

	public event Action? Changed;

	/// <summary>Those that exist, by name.</summary>
	public IEnumerable<SharedDeviceFile> Files => _Files.Values.Where(static file => !file.IsGone).OrderBy(static file => file.Name, StringComparer.OrdinalIgnoreCase);

	public SharedDeviceFile? Find(string? name) => name is null ? null : _Files.GetValueOrDefault(name);

	/// <param name="reply">The answer to deviceFiles.get.</param>
	public void Load(JsonElement reply)
	{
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

	/// <param name="message">The event deviceFile.changed.</param>
	public SharedDeviceFile Take(JsonElement message)
	{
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
				failure = exception.Message;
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

	/// <summary>A document of the app as this page works with it: with the devices of its file, if it has one that can be read.</summary>
	public ProfileDocument Whole(ProfileDocument document) =>
		document.DeviceFile is { } name ? document with { Devices = Find(name)?.Devices } : document;

	/// <inheritdoc cref="Whole"/>
	public static ProfileDocument Parse(string json) => Current.Whole(ProfileJson.Parse(json));

	/// <summary>The other way round: as the app stores it.</summary>
	public static ProfileDocument Stored(ProfileDocument document) =>
		document is { DeviceFile: not null, Devices: not null } ? document with { Devices = null } : document;

	/// <summary>The text of a document for the app.</summary>
	public static string Text(ProfileDocument document) => ProfileJson.Write(Stored(document));

	/// <summary>The profile with its devices, wherever they are, for checks.</summary>
	/// <exception cref="ProfileException">It names a device file that isn't there.</exception>
	public static LoadedProfile Load(ProfileDocument document) => document is { DeviceFile: not null, Devices: { } devices }
		? LoadedProfile.FromDocument(document with { Devices = null }, _ => new() { FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = devices })
		: LoadedProfile.FromDocument(document);

	public static bool IsSame(ImmutableSortedDictionary<string, DeviceDto>? one, ImmutableSortedDictionary<string, DeviceDto>? other) =>
		ReferenceEquals(one, other) || one is not null && other is not null && TextOf(one) == TextOf(other);

	private static string TextOf(ImmutableSortedDictionary<string, DeviceDto> devices) => ProfileJson.Write(Wrap(devices));

	private static ProfileDocument Wrap(ImmutableSortedDictionary<string, DeviceDto>? devices) =>
		new() { FormatVersion = ProfileDocument.CurrentFormatVersion, Id = "devices", Devices = devices ?? None };

	/// <summary>What somebody else did to the file, with what was changed here since on top. Where both changed the same value, the one here stays.</summary>
	/// <param name="known">What both started from.</param>
	public static ImmutableSortedDictionary<string, DeviceDto> Merge(
		ImmutableSortedDictionary<string, DeviceDto> known,
		ImmutableSortedDictionary<string, DeviceDto> theirs,
		ImmutableSortedDictionary<string, DeviceDto> mine)
	{
		try
		{
			return ProfileMerge.Combine(Wrap(mine), ProfileMerge.Compare(Wrap(known), Wrap(theirs), Wrap(mine))).Devices ?? None;
		}
		catch (ProfileException)
		{
			// The two don't fit together. What the user has just done here is what they see.
			return mine;
		}
	}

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

	/// <summary>The version with other devices of its file. What it used stays known.</summary>
	public ProfileDocument WithDevices(ProfileDocument version, ImmutableSortedDictionary<string, DeviceDto>? devices)
	{
		var result = version with { Devices = devices };
		if (_Used.TryGetValue(version, out var used))
		{
			_Used.AddOrUpdate(result, used);
		}

		return result;
	}

	/// <summary>The devices that a version used and that its file doesn't have anymore, so that they can be added again.</summary>
	public ImmutableSortedDictionary<string, DeviceDto> Lost(ProfileDocument version) =>
		version.DeviceFile is { } name && Find(name)?.Devices is { } now && _Used.TryGetValue(version, out var used)
			? used.RemoveRange(now.Keys.Where(key => used.Keys.Contains(key, ProfileIds.Comparer)).SelectMany(key => used.Keys.Where(other => ProfileIds.Comparer.Equals(other, key))))
			: None;

	// ---- Workspaces ------------------------------------------------------------------------------

	/// <summary>The devices of the workspace are the file's as it is now: it was just loaded, or just saved.</summary>
	public void Note(Workspace work)
	{
		_Known.Remove(work);
		if (work.Document.DeviceFile is { } name)
		{
			_Known.Add(work, new(name, Find(name)?.Devices));
		}
	}

	/// <summary>
	/// The workspace still has the devices of a file that is gone or can't be read anymore. It must not go on as if
	/// they were there: the profile can't start. Not while they were changed here, which would lose that.
	/// </summary>
	public bool IsLost(Workspace work) =>
		work.Document is { DeviceFile: { } name, Devices: { } mine } && Find(name) is not { Document: not null }
		&& (!_Known.TryGetValue(work, out var noted) || noted.Item2 is null || IsSame(mine, noted.Item2));

	/// <summary>The devices that the workspace has to take over, because the file is another one than it knows. Null if there is nothing new.</summary>
	/// <param name="isMerged">Edits made here are on top, so they still have to be saved.</param>
	public ImmutableSortedDictionary<string, DeviceDto>? Newer(Workspace work, out bool isMerged)
	{
		isMerged = false;
		if (work.Document.DeviceFile is not { } name || Find(name)?.Devices is not { } theirs)
		{
			return null;
		}

		var mine = work.Document.Devices;
		var known = _Known.TryGetValue(work, out var noted) && string.Equals(noted.Item1, name, StringComparison.OrdinalIgnoreCase) ? noted.Item2 : null;
		if (known is not null && mine is not null && IsSame(known, theirs))
		{
			return null;
		}

		_Known.Remove(work);
		_Known.Add(work, new(name, theirs));

		if (known is null && mine is not null && !_Served.TryGetValue(mine, out _))
		{
			// Changed here before anybody noted what they were. They are written to the file as they are.
			return null;
		}

		// Not known otherwise: the profile came to this file by undo or from somewhere else, and the file wins.
		if (mine is null || known is null || IsSame(mine, known))
		{
			return IsSame(mine, theirs) ? null : theirs;
		}

		var merged = Merge(known, theirs, mine);
		isMerged = !IsSame(merged, theirs);
		return IsSame(merged, mine) ? null : merged;
	}

	/// <summary>The file with the devices of the workspace, if they were changed here and so have to be written. Null if not.</summary>
	public (SharedDeviceFile File, DeviceFileDocument Document)? ToSave(Workspace work)
	{
		if (work.Document is not { DeviceFile: { } name, Devices: { } mine } || Find(name) is not { Document: { } document } file || IsSame(mine, file.Devices))
		{
			return null;
		}

		// As it was when the file was another one: the newer file is taken over first, see Newer.
		var known = _Known.TryGetValue(work, out var noted) && string.Equals(noted.Item1, name, StringComparison.OrdinalIgnoreCase) ? noted.Item2 : null;
		return (known is null ? _Served.TryGetValue(mine, out _) : IsSame(mine, known)) ? null : (file, document with { Devices = mine });
	}
}
