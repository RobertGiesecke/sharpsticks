namespace SharpSticks.Profiles;

/// <summary>
/// Where the devices of a profile come from while it is edited: the library, and what the profile has itself. Only the editor
/// has this. <see cref="ProfileDocument.Devices"/> are the devices in effect then, so that everything else works on them as on
/// those of any other profile.
/// </summary>
/// <remarks>
/// Each state of a profile has its own, so undo brings both back. The text of a profile (<see cref="ProfileJson"/>) and the
/// comparison of two states (<see cref="ProfileDiff"/>) are always about what is stored, without the library.
/// A profile without a library has this only if it ignores devices: those are stored with its own and aren't in effect.
/// </remarks>
internal sealed record FollowedDevices
{
	/// <summary>The devices of the library in this state. Null if its file is missing or can't be read.</summary>
	public required ImmutableSortedDictionary<string, DeviceDto>? Library { get; init; }

	/// <summary>What the profile stores as its devices. Null only while there is no library: all devices of the file.</summary>
	public required ImmutableSortedDictionary<string, DeviceDto>? Own { get; init; }

	/// <summary>The profile names no library. It has all devices itself.</summary>
	public bool IsAlone { get; init; }

	/// <summary>The devices in effect. The document has others if somebody has just changed them.</summary>
	public ImmutableSortedDictionary<string, DeviceDto>? Whole { get; init; }

	/// <summary>A profile as the editor works with it. One that names no library stays as it is.</summary>
	/// <param name="document">In either form.</param>
	/// <param name="library">Null if it can't be read. There are no devices then.</param>
	public static ProfileDocument Of(ProfileDocument document, ImmutableSortedDictionary<string, DeviceDto>? library)
	{
		var stored = Stored(document);
		if (stored.DeviceFile is null)
		{
			return stored.Devices?.Values.Any(static device => device.Ignored) == true && DeviceLibrary.WithoutIgnored(stored.Devices) is var used
				? stored with { Devices = used, Followed = new() { Library = null, Own = stored.Devices, IsAlone = true, Whole = used } }
				: stored;
		}

		if (library is null)
		{
			return stored with { Devices = null, Followed = new() { Library = null, Own = stored.Devices } };
		}

		var own = DeviceLibrary.WithEntries(stored, library).Devices;
		var whole = DeviceLibrary.Whole(library, own);
		return stored with { Devices = whole, Followed = new() { Library = library, Own = own, Whole = whole } };
	}

	/// <summary>The other way round: the profile as its file has it.</summary>
	public static ProfileDocument Stored(ProfileDocument document)
	{
		if (document.Followed is not { } followed)
		{
			return document;
		}

		if (followed.IsAlone == document.DeviceFile is null && ReferenceEquals(document.Devices, followed.Whole))
		{
			return document with { Devices = followed.Own, Followed = null };
		}

		// Somebody has changed the devices in effect. That says nothing about the ignored ones.
		var devices = followed.IsAlone ? DeviceLibrary.WithIgnoredOf(document.Devices, followed.Own) : document.Devices;
		return document with { Devices = devices, Followed = null };
	}

	/// <summary>A profile after a change of what it stores as its devices, such as one that is ignored or added from the library.</summary>
	/// <param name="document">As the editor has it.</param>
	/// <param name="change">Gets the devices of the library, or null without one, and what the profile has itself.</param>
	/// <returns>The same one if nothing changed, or if its library can't be read.</returns>
	public static ProfileDocument Change(ProfileDocument document,
		Func<ImmutableSortedDictionary<string, DeviceDto>?, ImmutableSortedDictionary<string, DeviceDto>?, ImmutableSortedDictionary<string, DeviceDto>?> change)
	{
		var library = document.Followed?.Library;
		if (document.DeviceFile is not null && library is null)
		{
			return document;
		}

		var stored = Stored(document);
		var own = change(library, stored.Devices);
		return ReferenceEquals(own, stored.Devices) ? document : Of(stored with { Devices = own }, library);
	}

	/// <summary>Whether both follow the same library.</summary>
	public static bool IsSameFile(ProfileDocument one, ProfileDocument other) =>
		one.DeviceFile is { } name && string.Equals(name, other.DeviceFile, StringComparison.OrdinalIgnoreCase);
}