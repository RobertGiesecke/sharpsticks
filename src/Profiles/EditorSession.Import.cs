using System.Text.Json;

namespace SharpSticks.Profiles;

// Importing a script again into the profile that came from it (library design, "Importing in the app"). Each script has a
// branch of its own. It starts from the first import and gets every further one, so what the user has edited stays, and
// taking over is a merge like any other.
public sealed partial class EditorSession
{
	/// <summary>
	/// <c>update</c> names the profile. If it can't tell which of its devices one of the script's is, it changes nothing and asks
	/// with <c>devices</c>. The next request then has the answers in <c>pairs</c>, by the script's id: that of the profile's
	/// device, or null for one that is new.
	/// </summary>
	private string UpdateFromScript(ProfileDocument import, string profileId, JsonElement root, long? id)
	{
		if (import.Origin?.Script is not { Length: > 0 } script)
		{
			return Error(id, "request.invalid", "This file doesn’t say which script it came from.");
		}

		var answers = Answers(root);
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (StateOf(store, profileId, null) is not { } running)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			var now = ReadDraft(store, running)?.Document ?? running.Read();
			var before = LastImport(profileId, script);
			var last = before ?? KeepNow(running, static _ => true);
			var compared = ProfileJson.Parse(store.ReadVersion(profileId, last)!);

			// The ids of its devices first: they are in everything that is compared after that.
			var devices = LoadedProfile.FromDocument(now, store.ReadDeviceFile).Devices;
			var (pairs, asked) = PairDevices(import, compared, devices, answers);
			if (asked.Count > 0)
			{
				return AskForDevices(id, import, devices, asked);
			}

			var joined = WithDevicesOf(import, now, devices, pairs);
			var based = WithDevicesOf(compared, now, devices, PairDevices(compared, compared, devices, answers).Pairs).Profile;
			// What the script knows about the hardware goes to the library, and what the profile has otherwise stays as it is.
			var changed = now.DeviceFile is { } library ? WithAdditions(LibraryOf(library), now.Devices, joined.Devices) : null;
			if (changed is not null)
			{
				based = based with { Devices = changed.Own };
				joined = joined with { Profile = joined.Profile with { Devices = changed.Own } };
			}

			var aligned = ImportPairing.Align(based, joined.Profile) with { Id = profileId };
			var list = store.Branches(profileId);
			var branch = list.Branches.LastOrDefault(other => other.Id != list.Open && IsSame(other.Import, script)
				&& store.ReadDraft(profileId, other.Id) is null)?.Id;
			if (ProfileDiff.Compare(based, aligned, withOwn: false).All(static change => change.IsAt("origin")))
			{
				return Reply(id, json =>
				{
					json.WriteString("profile", profileId);
					json.WriteBoolean("unchanged", true);
				});
			}

			if (now.DeviceFile is { } file && changed is not null && !joined.Devices.SequenceEqual(devices))
			{
				// It only gets more: a device, or how the other system calls one. So nothing changes for the other profiles that use it.
				store.WriteDeviceFile(file, ProfileJson.Write(store.ReadDeviceFile(file) with { Devices = changed.Library }) + "\n");
				TellDeviceFile(Sessions, store, file, this);
			}

			// One that the user has edited, or that runs, isn't the script's alone anymore. The next one starts from the last import.
			branch ??= store.CreateBranch(profileId, last, $"From {script}");
			store.KeepImport(profileId, branch, ProfileJson.Write(aligned) + "\n", script, before is null ? FirstImportName(script) : "Imported again");
			TellList(Sessions, store, this, []);
			TellState(Sessions, store, StateOf(store, profileId, branch)!, "file", null);
			TellVersions(profileId, null);
			// Whoever watches this branch has to read its new state.
			Sessions.NoteFile(profileId);
			return Reply(id, json =>
			{
				json.WriteString("profile", profileId);
				json.WriteString("branch", branch);
				WriteProfiles(json);
			});
		}
	}

	/// <param name="whole">The devices in effect, with what the script adds to them.</param>
	private static LibraryAndOwn WithAdditions(ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto>? own,
		ImmutableSortedDictionary<string, DeviceDto> whole)
	{
		var known = DeviceLibrary.Whole(library, own);
		var result = DeviceLibrary.Change(library, own, whole);
		foreach (var alias in whole.Keys.Where(alias => !known.ContainsKey(alias)))
		{
			// The library can have another device of this id that isn't in the profile.
			result = library.ContainsKey(alias)
				? result with { Own = DeviceLibrary.OnlyHere(result.Library, result.Own, alias) }
				: DeviceLibrary.Save(result.Library, result.Own, alias);
		}

		// One that only names the file has all of its devices, also the new ones. It gets its entries when the user saves it.
		return own is null ? result with { Own = null } : result;
	}

	/// <summary>The first import, for the next one to be compared with.</summary>
	private void KeepFirstImport(string profileId, ProfileDocument document, string text)
	{
		if (document.Origin?.Script is { Length: > 0 } script)
		{
			store.KeepImport(profileId, store.Branches(profileId).Open, text, script, FirstImportName(script));
		}
	}

	private static string FirstImportName(string script) => $"Imported from {script}";

	private StoredVersion? LastImport(string profileId, string script)
	{
		string[] versions = [..store.Versions(profileId).Select(static version => version.Version)];
		var list = store.Branches(profileId);
		if (list.LastImport(script, versions) is { } last)
		{
			return StoredVersion.Parse(last);
		}

		// Imported before the app noted that. The oldest version is the closest to the import.
		return versions.Where(version => list.BranchOf(version) == BranchList.MainId && !list.IsDropped(version)).Order(StringComparer.Ordinal)
			.Select(StoredVersion.Parse).OfType<StoredVersion>()
			.FirstOrDefault(version => store.ReadVersion(profileId, version) is { } text && IsSame(ProfileJson.Parse(text).Origin?.Script, script));
	}

	private static bool IsSame(string? script, string other) => string.Equals(script, other, StringComparison.OrdinalIgnoreCase);

	private static Dictionary<string, string?> Answers(JsonElement root)
	{
		var answers = new Dictionary<string, string?>(StringComparer.Ordinal);
		if (root.TryGetProperty("pairs", out var pairs) && pairs.ValueKind == JsonValueKind.Object)
		{
			foreach (var pair in pairs.EnumerateObject())
			{
				answers[pair.Name] = pair.Value.ValueKind == JsonValueKind.String ? pair.Value.GetString() : null;
			}
		}

		return answers;
	}

	/// <summary>Which device of the profile each one of the script is, and those that only the user knows, with what they could be.</summary>
	/// <param name="import">What the script gives.</param>
	/// <param name="before">What it gave last time.</param>
	/// <param name="devices">Those of the profile now.</param>
	/// <param name="answers">What the user has said already.</param>
	private static (ImmutableArray<DevicePair> Pairs, List<(string Alias, ImmutableArray<string> Candidates)> Asked) PairDevices(ProfileDocument import,
		ProfileDocument before, ImmutableSortedDictionary<string, DeviceDto> devices, Dictionary<string, string?> answers)
	{
		var pairs = DeviceFileJoin.Pair(import.Devices, devices);
		var sure = pairs.Where(static pair => pair.Kind == DevicePairKind.Certain).Select(static pair => pair.Alias).ToHashSet();
		foreach (var pair in pairs.Where(pair => !sure.Contains(pair.Alias)).ToArray())
		{
			var isFree = devices.ContainsKey(pair.Alias) && !pairs.Any(other => sure.Contains(other.Alias) && other.FileAlias == pair.Alias);
			if (answers.TryGetValue(pair.Alias, out var answer) && (answer is null || devices.ContainsKey(answer)))
			{
				pairs = DeviceFileJoin.Choose(pairs, pair.Alias, answer);
			}
			else if (isFree && before.Devices?.ContainsKey(pair.Alias) == true)
			{
				// The script calls it like last time. That the user has another device there now doesn't make it a new one.
				pairs = DeviceFileJoin.Choose(pairs, pair.Alias, pair.Alias);
			}
			else
			{
				continue;
			}

			sure.Add(pair.Alias);
		}

		var asked = new List<(string, ImmutableArray<string>)>();
		var taken = pairs.Where(pair => sure.Contains(pair.Alias)).Select(static pair => pair.FileAlias).OfType<string>().ToHashSet();
		foreach (var pair in pairs.Where(pair => !sure.Contains(pair.Alias)))
		{
			// Nothing tells that a device is the same one on the other system if that calls it something else.
			var systems = import.Devices![pair.Alias].Identities?.Keys.ToArray() ?? [];
			ImmutableArray<string> candidates =
			[
				..pair.Candidates.IsEmpty
					? devices.Where(device => device.Value.Identities is not { } known || !systems.Any(known.ContainsKey)).Select(static device => device.Key)
					: pair.Candidates,
			];
			candidates = [..candidates.Where(candidate => !taken.Contains(candidate))];
			if (candidates.IsEmpty)
			{
				pairs = DeviceFileJoin.Choose(pairs, pair.Alias, null);
			}
			else
			{
				asked.Add((pair.Alias, candidates));
			}
		}

		return (pairs, asked);
	}

	private string AskForDevices(long? id, ProfileDocument import, ImmutableSortedDictionary<string, DeviceDto> devices,
		List<(string Alias, ImmutableArray<string> Candidates)> asked) => Reply(id, json =>
	{
		json.WriteStartArray("devices");
		foreach (var (alias, candidates) in asked)
		{
			json.WriteStartObject();
			json.WriteString("device", alias);
			json.WriteString("name", NameOf(import.Devices!, alias));
			json.WriteStartArray("candidates");
			foreach (var candidate in candidates)
			{
				json.WriteStartObject();
				json.WriteString("device", candidate);
				json.WriteString("name", NameOf(devices, candidate));
				json.WriteEndObject();
			}

			json.WriteEndArray();
			json.WriteEndObject();
		}

		json.WriteEndArray();

		static string NameOf(ImmutableSortedDictionary<string, DeviceDto> all, string alias) => all[alias] switch
		{
			{ Name: { Length: > 0 } name } => name,
			{ Identities: { IsEmpty: false } identities } => identities.Values.First().ProductName,
			_ => alias,
		};
	});

	/// <summary>With the profile's ids of the devices, and in the same file if it uses one.</summary>
	private JoinedDevices WithDevicesOf(ProfileDocument import, ProfileDocument now, ImmutableSortedDictionary<string, DeviceDto> devices, ImmutableArray<DevicePair> pairs)
	{
		// Imported while the profile used the file already.
		if (import.DeviceFile is not null)
		{
			return new(import, devices, ImmutableSortedDictionary<string, string>.Empty);
		}

		// The settings of custom types name devices too. Without the types nobody knows which.
		var kinds = Services.Builds?.Get(LoadedProfile.FromDocument(import)).Kinds;
		var joined = DeviceFileJoin.Join(import, now.DeviceFile ?? string.Empty, devices, pairs, kinds);
		return now.DeviceFile is null ? joined with { Profile = joined.Profile with { DeviceFile = null, Devices = joined.Devices } } : joined;
	}
}
