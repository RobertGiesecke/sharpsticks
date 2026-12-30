using System.Text.Json;

namespace SharpSticks.Profiles;

// The device library, and shared device files, which are the library of the profiles that name them: deviceFiles.get,
// deviceFile.save, deviceFile.create and deviceFile.uses, and the event deviceFile.changed. A file has no branches, no
// drafts and no versions: what a page saves is the file at once, for every profile that uses it. What a profile has
// otherwise is part of the profile and comes with that. What to send for "To the library", "Drop" and the others is
// worked out by DeviceLibrary, in the page. The store keeps copies of the library. library.renew takes one of them, or makes
// an empty one, where the library is gone or can't be read, and library.takeBack undoes that.
public sealed partial class EditorSession
{
	private const string DeviceFileChanged = "deviceFile.changed";

	private string? DeviceFiles(string type, JsonElement root, long? id) => type switch
	{
		"deviceFiles.get" => GetDeviceFiles(id),
		"deviceFile.save" => SaveDeviceFile(root, id),
		"deviceFile.create" => CreateDeviceFile(root, id),
		"deviceFile.uses" => GetDeviceFileUses(root, id),
		"library.renew" => RenewLibrary(root, id),
		"library.takeBack" => TakeBackLibrary(root, id),
		"library.join" => JoinLibraries(root, id),
		"library.unjoin" => UnjoinLibraries(root, id),
		_ => null,
	};

	/// <summary>All of them with what is in them. They are small, and a page needs each one that a profile, a draft or a version names.</summary>
	private string GetDeviceFiles(long? id)
	{
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			var users = Users(store);
			return Reply(id, json =>
			{
				json.WriteStartArray("files");
				foreach (var name in store.DeviceFiles())
				{
					json.WriteStartObject();
					WriteDeviceFile(json, store, name, users);
					json.WriteEndObject();
				}

				json.WriteEndArray();
				WriteLibrary(json, Sessions, store);
			});
		}
	}

	private string SaveDeviceFile(JsonElement root, long? id)
	{
		if (Text(root, "name") is not { } name || !root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object
		    || !root.TryGetProperty("baseRevision", out var baseRevision) || !baseRevision.TryGetInt32(out var based))
		{
			return Error(id, "request.invalid", "deviceFile.save needs a name, a document and the revision it is based on.");
		}

		var text = ProfileJson.Write(ProfileJson.ParseDevices(element.GetRawText())) + "\n";
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (!store.DeviceFiles().Contains(name, StringComparer.OrdinalIgnoreCase))
			{
				return Error(id, "deviceFile.unknown", $"There is no device file '{name}'.");
			}

			if (based != store.DeviceFileRevision(name))
			{
				return Error(id, "deviceFile.stale", "The device file was changed elsewhere just now.");
			}

			if (Normalized(name) != text)
			{
				store.WriteDeviceFile(name, text);
				TellDeviceFile(Sessions, store, name, this);
			}

			return Reply(id, json =>
			{
				json.WriteString("name", name);
				json.WriteNumber("revision", store.DeviceFileRevision(name));
			});
		}
	}

	private string CreateDeviceFile(JsonElement root, long? id)
	{
		if (Text(root, "name") is not { } name || string.IsNullOrWhiteSpace(name)
		    || !root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object)
		{
			return Error(id, "request.invalid", "deviceFile.create needs a name and a document.");
		}

		var text = ProfileJson.Write(ProfileJson.ParseDevices(element.GetRawText())) + "\n";
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			var isLibrary = root.TryGetProperty("library", out var library) && library.ValueKind == JsonValueKind.True;
			var known = store.LibraryFile();
			// One that can't be read is there too. Only library.renew puts another one in its place, when the user says so.
			if (isLibrary && (store.DeviceFiles().Contains(known, StringComparer.OrdinalIgnoreCase) || !store.RenewLibrary(text, out _)))
			{
				return LibraryExists(id);
			}

			var file = isLibrary ? known : store.CreateDeviceFile(name.Trim(), text);
			TellDeviceFile(Sessions, store, file, this);
			return Reply(id, json =>
			{
				json.WriteString("name", file);
				json.WriteNumber("revision", store.DeviceFileRevision(file));
			});
		}
	}

	/// <summary>Another page has made it just now. There is only one.</summary>
	private static string LibraryExists(long? id) => Error(id, "deviceFile.exists", "There is a device library already.");

	private static readonly string _EmptyLibrary = ProfileJson.Write(new DeviceFileDocument
	{
		FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = ImmutableSortedDictionary<string, DeviceDto>.Empty,
	}) + "\n";

	/// <summary>
	/// Makes the library from the <c>copy</c> that the page has offered, or an empty one without it. The answer has the file, and
	/// <c>kept</c> for library.takeBack if there was one that couldn't be read.
	/// </summary>
	private string RenewLibrary(JsonElement root, long? id)
	{
		if (!TryStored(root, "copy", out var copy))
		{
			return Error(id, "request.invalid", "The request needs the name of a copy, as the app gives it, or none.");
		}

		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (LibraryFrom(copy) is not { } text)
			{
				return Error(id, "library.copy", "This copy is gone or can’t be read anymore.");
			}

			return store.RenewLibrary(text, out var kept) ? LibraryChanged(id, kept) : LibraryExists(id);
		}
	}

	private const string LibraryChangedSince = "Can’t be undone, because the device library was changed since.";

	/// <summary>The library is what it was before library.renew: gone or not readable. It needs what that was asked for, and what it has answered.</summary>
	private string TakeBackLibrary(JsonElement root, long? id)
	{
		if (!TryStored(root, "copy", out var copy) || !TryStored(root, "kept", out var kept))
		{
			return Error(id, "request.invalid", "The request needs what library.renew was asked for and what it has answered.");
		}

		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			return LibraryFrom(copy) is { } text && store.TakeBackLibrary(text, kept)
				? LibraryChanged(id)
				: Error(id, "library.changed", LibraryChangedSince);
		}
	}

	private string? LibraryFrom(StoredVersion? copy) => copy is null ? _EmptyLibrary : store.ReadLibraryCopy(copy);

	/// <summary>The name becomes part of a path, so nothing but the names that the app makes itself gets through.</summary>
	/// <returns>False if there is one that isn't such a name.</returns>
	private static bool TryStored(JsonElement root, string property, out StoredVersion? stored)
	{
		stored = Text(root, property) is { } name ? StoredVersion.Parse(name) : null;
		return stored is not null || !root.TryGetProperty(property, out _);
	}

	/// <summary>Tells the other pages what the library is now, and this one in the answer. Under the gate.</summary>
	private string LibraryChanged(long? id, StoredVersion? kept = null)
	{
		var name = store.LibraryFile();
		TellDeviceFile(Sessions, store, name, this);
		var users = Users(store);
		return Reply(id, json =>
		{
			WriteDeviceFile(json, store, name, users);
			WriteLibrary(json, Sessions, store);
			if (kept is not null)
			{
				json.WriteString("kept", kept.Version);
			}
		});
	}

	/// <summary>
	/// <c>library</c>: which file is the library. <c>libraryCopy</c>: which copy can take its place. Only while it is gone or can't be
	/// read, and if there is one. <c>joined</c>: the number of the library.join that has made it the one of all profiles, until that is
	/// taken back.
	/// </summary>
	private static void WriteLibrary(Utf8JsonWriter json, EditorSessions sessions, IProfileStore store)
	{
		var name = store.LibraryFile();
		json.WriteString("library", name);
		if (sessions.Joined is { } joined && IsFile(joined.File, name))
		{
			json.WriteNumber("joined", joined.Number);
		}

		try
		{
			if (store.DeviceFiles().Contains(name, StringComparer.OrdinalIgnoreCase))
			{
				store.ReadDeviceFile(name);
				return;
			}
		}
		catch (ProfileException)
		{
			// As if it were gone.
		}

		if (store.LibraryCopy() is { } copy)
		{
			json.WriteString("libraryCopy", copy.Version);
		}
	}

	/// <summary>
	/// The profiles in the folder that name a device of the file, on any branch or in changes that aren't applied, and
	/// those that follow the file in it. With a <c>document</c>, those that would behave differently with it.
	/// </summary>
	private string GetDeviceFileUses(JsonElement root, long? id)
	{
		var name = Text(root, "name");
		if (name is not null && root.TryGetProperty("document", out var element) && element.ValueKind == JsonValueKind.Object)
		{
			return GetChangedRoutes(name, ProfileJson.ParseDevices(element.GetRawText()), id);
		}

		if (name is null || Text(root, "device") is not { } alias)
		{
			return Error(id, "request.invalid", "deviceFile.uses needs the name of the file, and the id of a device or a document.");
		}

		var thing = Text(root, "thing");
		if (thing is not null && !DeviceThings.IsPath(thing))
		{
			return Error(id, "request.invalid", $"A device has no '{thing}'.");
		}

		lock (Sessions.Gate)
		{
			var library = LibraryOf(name);
			var found = new List<(StoredProfile Profile, int Uses)>();
			var following = new List<StoredProfile>();
			foreach (var profile in store.List())
			{
				var documents = Documents(store, profile.Id).Where(document => string.Equals(document.DeviceFile, name, StringComparison.OrdinalIgnoreCase)).ToList();
				var uses = documents.Select(document => DeviceFileJoin.Uses(document, alias, KindsOf(document), guesses: true)).DefaultIfEmpty(0).Max();
				if (uses > 0)
				{
					found.Add((profile, uses));
				}

				if (documents.Any(document => DeviceLibrary.Follows(library, document.Devices, alias, thing)))
				{
					following.Add(profile);
				}
			}

			return Reply(id, json =>
			{
				json.WriteString("name", name);
				json.WriteString("device", alias);
				json.WriteStartArray("profiles");
				foreach (var (profile, uses) in found)
				{
					json.WriteStartObject();
					json.WriteString("profile", profile.Id);
					json.WriteString("name", profile.Name);
					json.WriteNumber("uses", uses);
					json.WriteEndObject();
				}

				json.WriteEndArray();
				json.WriteStartArray("follows");
				foreach (var profile in following)
				{
					json.WriteStartObject();
					json.WriteString("profile", profile.Id);
					json.WriteString("name", profile.Name);
					json.WriteEndObject();
				}

				json.WriteEndArray();
			});
		}
	}

	/// <summary>The profiles with routes that would read an axis from another resting place, if this were the file.</summary>
	private string GetChangedRoutes(string name, DeviceFileDocument changed, long? id)
	{
		lock (Sessions.Gate)
		{
			var (before, after) = (LibraryOf(name), changed.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty);
			var found = store.List()
				.Select(profile => (Profile: profile, Routes: Documents(store, profile.Id)
					.Where(document => string.Equals(document.DeviceFile, name, StringComparison.OrdinalIgnoreCase))
					.Select(document => DeviceLibrary.RoutesThatBehaveDifferently(document, before, after)).DefaultIfEmpty(0).Max()))
				.Where(static entry => entry.Routes > 0).ToList();
			return Reply(id, json =>
			{
				json.WriteString("name", name);
				json.WriteStartArray("profiles");
				foreach (var (profile, routes) in found)
				{
					json.WriteStartObject();
					json.WriteString("profile", profile.Id);
					json.WriteString("name", profile.Name);
					json.WriteNumber("routes", routes);
					json.WriteEndObject();
				}

				json.WriteEndArray();
			});
		}
	}

	/// <summary>Empty for a file that is gone or can't be read.</summary>
	private ImmutableSortedDictionary<string, DeviceDto> LibraryOf(string name)
	{
		try
		{
			return store.DeviceFiles().Contains(name, StringComparer.OrdinalIgnoreCase) ? store.ReadDeviceFile(name).Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty : ImmutableSortedDictionary<string, DeviceDto>.Empty;
		}
		catch (ProfileException)
		{
			return ImmutableSortedDictionary<string, DeviceDto>.Empty;
		}
	}

	/// <summary>Every editor hears what the file is now, and the values of profiles that don't run follow it. Under the gate.</summary>
	/// <param name="by">Doesn't get the event. Null for a change by another program.</param>
	/// <param name="tellsAll">It does get the event, which names it all the same.</param>
	internal static void TellDeviceFile(EditorSessions sessions, IProfileStore store, string name, EditorSession? by, bool tellsAll = false)
	{
		var users = Users(store);
		var message = Message(DeviceFileChanged, null, json =>
		{
			WriteBy(json, by);
			WriteDeviceFile(json, store, name, users);
			WriteLibrary(json, sessions, store);
		});
		foreach (var session in sessions.Others(tellsAll ? null : by))
		{
			session.Push?.Invoke(message);
		}

		// A profile that runs keeps its devices as they were until it is applied or started again.
		foreach (var (profile, file) in users)
		{
			if (string.Equals(file, name, StringComparison.OrdinalIgnoreCase))
			{
				sessions.NoteFile(profile.Id);
			}
		}
	}

	/// <summary><c>name</c>, <c>revision</c>, <c>usedBy</c> and the <c>document</c>, or a <c>message</c> why there is none. A file that is gone has neither.</summary>
	private static void WriteDeviceFile(Utf8JsonWriter json, IProfileStore store, string name, List<(StoredProfile Profile, string File)> users)
	{
		json.WriteString("name", name);
		json.WriteNumber("revision", store.DeviceFileRevision(name));
		json.WriteStartArray("usedBy");
		foreach (var (profile, file) in users)
		{
			if (string.Equals(file, name, StringComparison.OrdinalIgnoreCase))
			{
				json.WriteStartObject();
				json.WriteString("profile", profile.Id);
				json.WriteString("name", profile.Name);
				json.WriteEndObject();
			}
		}

		json.WriteEndArray();
		if (!store.DeviceFiles().Contains(name, StringComparer.OrdinalIgnoreCase))
		{
			json.WriteBoolean("removed", true);
			return;
		}

		try
		{
			var document = ProfileJson.Write(store.ReadDeviceFile(name));
			json.WritePropertyName("document");
			json.WriteRawValue(document);
		}
		catch (ProfileException exception)
		{
			json.WriteString("message", exception.Reason);
		}
	}

	/// <summary>The profiles whose file names a device file, with that name.</summary>
	private static List<(StoredProfile Profile, string File)> Users(IProfileStore store)
	{
		var users = new List<(StoredProfile, string)>();
		foreach (var profile in store.List())
		{
			try
			{
				if (store.Read(profile.Id) is { } text && ProfileJson.Parse(text).DeviceFile is { } file)
				{
					users.Add((profile, file));
				}
			}
			catch (ProfileException)
			{
				// Broken by hand. It uses nothing until it can be read again.
			}
		}

		return users;
	}

	/// <summary>
	/// The custom types of a profile as far as they are known now, which say which of their settings name a device.
	/// Null without code, and while it isn't built: then <see cref="DeviceFileJoin.Uses"/> guesses.
	/// </summary>
	private CustomKinds? KindsOf(ProfileDocument document)
	{
		try
		{
			return WithCustomCode(document) is { } custom && Services.Builds?.Get(custom) is { Status: CustomBuildStatus.Ok } state ? state.Kinds : null;
		}
		catch (ProfileException)
		{
			return null;
		}
	}

	/// <summary>Every state of a profile that is stored: each branch, and its changes that aren't applied.</summary>
	private static IEnumerable<ProfileDocument> Documents(IProfileStore store, string profileId)
	{
		foreach (var branch in store.Branches(profileId).Branches)
		{
			BranchState? state;
			ProfileDocument? stored = null;
			try
			{
				state = StateOf(store, profileId, branch.Id);
				stored = state?.Read();
			}
			catch (ProfileException)
			{
				continue;
			}

			if (stored is not null)
			{
				yield return stored;
			}

			if (state is not null && ReadDraft(store, state) is { } draft)
			{
				yield return draft.Document;
			}
		}
	}

	private string? Normalized(string deviceFile)
	{
		try
		{
			return ProfileJson.Write(store.ReadDeviceFile(deviceFile)) + "\n";
		}
		catch (ProfileException)
		{
			// Broken by hand. What the page has is the last good state.
			return null;
		}
	}
}
