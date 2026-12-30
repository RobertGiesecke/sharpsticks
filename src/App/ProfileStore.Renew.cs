using SharpSticks.Profiles;

namespace SharpSticks.App;

// A profile whose file is damaged can become one of its versions again.
internal sealed partial class ProfileStore
{
	/// <summary>
	/// Programs write a file in several steps. Only what is broken for longer than this is damaged. The page waits longer before it
	/// says so, and has the last state to offer then.
	/// </summary>
	private static readonly TimeSpan _HalfWritten = TimeSpan.FromSeconds(2.5);

	/// <summary>
	/// The file is broken. Its last good state is only in the memory of the app then, so it becomes a version, unless it is one
	/// already. Under the gate.
	/// </summary>
	private KnownFile KeepLast(string profileId, KnownFile file)
	{
		var broken = file with { IsReadable = false, BrokenSince = file.BrokenSince ?? Clock.GetTimestamp() };
		if (broken.IsKept || Clock.GetElapsedTime(broken.BrokenSince.Value) < _HalfWritten)
		{
			return broken;
		}

		try
		{
			if (NewestReadable(profileId)?.Text != file.Text)
			{
				var list = ReadBranches(profileId);
				Directory.CreateDirectory(VersionFolder(profileId));
				WriteBranches(profileId, Keep(profileId, list, NewVersion(profileId), list.Open, file.Text, VersionInfo.Automatic));
				Thin(profileId);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// The next look tries it again.
			return broken;
		}
		catch (ProfileException)
		{
			// The list of branches is damaged too.
		}

		return broken with { IsKept = true };
	}

	public string? ReadLast(string profileId)
	{
		try
		{
			lock (_Gate)
			{
				return _Known?.GetValueOrDefault(profileId) is { IsReadable: false } file ? file.Text
					// It was broken before the app was started.
					: Unreadable().Any(file => ProfileIds.Comparer.Equals(file.ProfileId, profileId)) ? NewestReadable(profileId)?.Text : null;
			}
		}
		catch (Exception exception) when (exception is ProfileException or IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public StoredVersion? VersionFor(string profileId)
	{
		try
		{
			lock (_Gate)
			{
				return NewestReadable(profileId)?.Version;
			}
		}
		catch (Exception exception) when (exception is ProfileException or IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	/// <summary>Under the gate.</summary>
	private (StoredVersion Version, string Text)? NewestReadable(string profileId)
	{
		var list = Branches(profileId);
		var open = list.Find(list.Open);
		var names = Names(profileId);
		// What a script gave is only there to compare the next import with it, unless it was applied as it is. A new branch has
		// nothing but the version that it starts from.
		var candidates = names.Where(name => list.BranchOf(name) == list.Open && !list.IsDropped(name) && (list.Versions.GetValueOrDefault(name)?.Import is null || name == open?.State))
			.OrderDescending(StringComparer.Ordinal).Concat(names.Where(name => name == open?.From));
		foreach (var name in candidates)
		{
			var version = StoredVersion.Parse(name)!;
			try
			{
				// Another id can have the same folder, because not every letter can be in its name.
				if (ReadVersion(profileId, version) is { } text && ProfileIds.Comparer.Equals(ProfileJson.Parse(text).Id, profileId))
				{
					return (version, text);
				}
			}
			catch (ProfileException)
			{
				// Damaged as well. An older one may do.
			}
		}

		return null;
	}

	public string AsideFolder(string profileId) => Path.GetRelativePath(catalog.Folder, VersionFolder(profileId));

	private string DamagedPath(string profileId, StoredVersion kept) => Path.Combine(VersionFolder(profileId), $"unreadable-{kept.Version}.json");
	public string? AsideFile(string profileId, StoredVersion kept) => DamagedPath(profileId, kept) is var path && File.Exists(path) ? path : null;

	public StoredVersion? Renew(string profileId, StoredVersion version)
	{
		try
		{
			lock (_Gate)
			{
				if (Unreadable().FirstOrDefault(file => file.Kind == UnreadableKind.Damaged && ProfileIds.Comparer.Equals(file.ProfileId, profileId)) is not { } damaged
				    || NewestReadable(profileId) is not { } newest || newest.Version != version)
				{
					return null;
				}

				// A copy and not a move: there is always a file then, also if the app ends in between. Its name is no time, so it is not listed as a version.
				var kept = StoredVersion.Parse(StoredVersion.NameFor(Clock.GetUtcNow()))!;
				var aside = DamagedPath(profileId, kept);
				File.Copy(damaged.Path, aside);
				if (ProfileCatalog.Entry(damaged.Path, SafeRead.Text(aside)) is not { Unreadable.Kind: UnreadableKind.Damaged })
				{
					// Somebody has repaired it just now.
					File.Delete(aside);
					return null;
				}

				// It may name a device file that isn't used anymore, and nobody would be there to say which device is which.
				var document = ProfileJson.Parse(newest.Text);
				var now = LibraryMove.Now(this, document, ReadBranches(profileId).Versions.GetValueOrDefault(version.Version)?.Devices).Document;
				SafeWrite.Replace(damaged.Path, ReferenceEquals(now, document) ? newest.Text : ProfileJson.Write(now) + "\n");
				return kept;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}
}