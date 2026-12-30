using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where the settings of an input device come from, and what the user can do about it: the device library, or only this profile.</summary>
public static class LibraryEdits
{
	private const string NotReached = "SharpSticks can’t be reached, so nothing was changed.";

	/// <summary>The devices of the library that the profile follows, or could follow. Null if there is none, or if it can't be read.</summary>
	public static ImmutableSortedDictionary<string, DeviceDto>? Library(Workspace work) =>
		work.Document.DeviceFile is null ? SharedDevices.Current.Find(DeviceLibrary.FileName)?.Devices : work.Document.Followed?.Library;

	/// <summary>Whether whatever the profile doesn't set itself for the device comes from the library.</summary>
	public static bool Follows(ProfileDocument document, string alias) =>
		document.Followed is { } followed && DeviceLibrary.Follows(followed.Library, followed.Own, alias);

	/// <summary>What a device that is only in the profile is in the library. Null if that doesn't have it.</summary>
	public static DevicePair? Twin(Workspace work, string alias) =>
		Library(work) is not { } library ? null
		: work.Document is { DeviceFile: not null, Followed: { } followed } ? DeviceLibrary.Twin(library, followed.Own, alias)
		: DeviceFileJoin.Pair(DeviceLibrary.WithoutIgnored(work.Document.Devices), library).FirstOrDefault(pair => pair.Alias == alias) is { FileAlias: not null } pair ? pair
		: null;

	/// <summary>
	/// "From the library" and "Save to the library". The first one on this PC makes the library. If only the model is the same,
	/// the user says which device of the library it is.
	/// </summary>
	/// <returns>Why it can't be done. Null if it was, or if the user is asked.</returns>
	public static async Task<string?> FollowAsync(Workspace work, HostConnection host, string alias)
	{
		if (work.Document.DeviceFile is null && await MakeLibraryAsync(host) is { } failure)
		{
			return failure;
		}

		if (Library(work) is not { } library || work.Document.Devices?.GetValueOrDefault(alias) is not { } device)
		{
			return null;
		}

		var twin = Twin(work, alias);
		if (twin is not { Kind: DevicePairKind.ToConfirm })
		{
			Attach(work, alias, twin?.FileAlias);
			return null;
		}

		const string added = "+";
		DevicesView.Of(work).Ask(new($"Which device of the library is “{device.Name ?? alias}”?", null,
			() =>
			[
				..twin.Candidates.Where(other => Library(work)?.ContainsKey(other) == true).Select(other => new DevicesChoice($"id/{other}", library[other].Name ?? other, Hardware(library[other]))),
				new(added, "None of these", "saved to the library as another device"),
			],
			chosen => Attach(work, alias, chosen == added ? null : chosen["id/".Length..]))
		{
			Gone = "not in the library anymore",
		});
		return null;
	}

	private static string Hardware(DeviceDto device)
	{
		var identity = device.Identities?.Values.FirstOrDefault();
		return $"{identity?.ProductName ?? "no hardware assigned"}{(identity?.InstanceGuid is { } instance ? $", ID {instance.ToString()[..8]}" : null)}";
	}

	/// <param name="twin">Null: it is added to the library.</param>
	private static void Attach(Workspace work, string alias, string? twin)
	{
		var joins = work.Document.DeviceFile is null;
		if (Library(work) is not { } library || twin is not null && !library.ContainsKey(twin))
		{
			return;
		}

		work.EndStep();
		if (joins && twin is null)
		{
			// A step of its own: going back over it leaves the library alone, and the next one takes the device out of it again.
			work.EditStored((profile, known) => (Join(profile, known), known), library: library);
			SharedDevices.Current.Note(work);
		}

		work.EditStored((profile, known) =>
		{
			var stored = profile.DeviceFile is null ? Join(profile, known) : profile;
			var done = DeviceLibrary.Attach(stored, known, alias, twin, work.Kinds);
			alias = done.Alias;
			return (done.Profile, done.Library);
		}, library: library);
		if (joins && twin is not null)
		{
			SharedDevices.Current.Note(work);
		}

		DevicesView.Of(work).Select(PlaceText.DeviceKey(alias));

		ProfileDocument Join(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto> known)
		{
			var (joined, renamed) = DeviceLibrary.JoinApart(profile, DeviceLibrary.FileName, known, work.Kinds);
			alias = renamed.GetValueOrDefault(alias, alias);
			return joined;
		}
	}

	/// <summary>"Only in this profile".</summary>
	public static void OnlyHere(Workspace work, string alias)
	{
		work.EndStep();
		work.EditLibrary((library, own) => new(library, DeviceLibrary.OnlyHere(library, own, alias)));
	}

	/// <summary>What only the profile has of a device that follows the library. The device's name comes first, and button 2 before button 10.</summary>
	public static ImmutableArray<DeviceDifference> Differences(ProfileDocument document, string alias) => document.Followed is not { Library: not null } followed ? [] :
	[
		..DeviceLibrary.Differences(followed.Library, followed.Own, alias)
			.OrderBy(static difference => difference.Thing != DeviceThings.Name).ThenBy(static difference => difference.Thing.Split('.')[0], StringComparer.Ordinal)
			.ThenBy(static difference => DeviceThings.InputOf(difference.Thing)?.Button),
	];

	/// <summary>Whether it is a name that something in the profile needs and the library doesn't have, so that it can't be dropped.</summary>
	public static bool IsNeeded(ProfileDocument document, DeviceDifference difference) =>
		DeviceLibrary.IsNameNeeded(document, document.Followed?.Library, difference.Device, difference.Thing);

	/// <summary>"To the library" and "All to the library".</summary>
	/// <param name="thing">Null for all of the device.</param>
	public static void SaveOwn(Workspace work, string alias, string? thing = null)
	{
		work.EndStep();
		work.EditLibrary((library, own) => DeviceLibrary.Save(library, own, alias, thing));
	}

	/// <summary>"Drop" and "Drop all". What the profile needs stays.</summary>
	/// <param name="thing">Null for all of the device.</param>
	public static void Drop(Workspace work, string alias, string? thing = null)
	{
		if (work.Document.Followed is not { Library: { } library, Own: { } own })
		{
			return;
		}

		ImmutableArray<DeviceDifference> dropped =
			[..Differences(work.Document, alias).Where(difference => (thing is null || difference.Thing == thing) && !IsNeeded(work.Document, difference))];
		var left = dropped.Aggregate(own, (now, difference) => DeviceLibrary.Drop(library, now, alias, difference.Thing)!);

		// An axis that rests elsewhere then changes what routes do.
		var after = FollowedDevices.Of(FollowedDevices.Stored(work.Document) with { Devices = left }, library);
		var text = RouteReading.Describe(work.Document, after, alias,
			[..dropped.Where(static difference => !DeviceThings.IsInputName(difference.Thing)).Select(static difference => DeviceThings.InputOf(difference.Thing)?.Axis).OfType<Axis>()], out var asks);
		work.EndStep();
		work.EditLibrary((_, _) => new(library, left), (_, _) => text, asks);
	}

	/// <summary>"Add to profile" for a device that the library has. It brings everything that the library knows of it.</summary>
	public static ProfileDocument AddKnown(ProfileDocument document, string alias) =>
		FollowedDevices.Change(document, (library, own) => library is null ? own : DeviceLibrary.Add(library, own, alias));

	/// <summary>"Ignore" for a connected device that isn't in the profile.</summary>
	/// <param name="known">Its id in the library. Null if that doesn't have it, and without a library.</param>
	public static ProfileDocument Ignore(ProfileDocument document, string system, ConnectedDevice hardware, string? known) =>
		FollowedDevices.Change(document, (library, own) => known is not null
			? DeviceLibrary.Ignore(library, own, known)
			: DeviceLibrary.Ignore(library, own, DevicesEdits.NewInputId(document, hardware.ProductName),
				ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(system, hardware.ToIdentity(DateTimeOffset.UtcNow)), hardware.ProductName));

	/// <summary>"Stop ignoring", also when an ignored device comes into the profile.</summary>
	/// <param name="ignored">The id of the entry that says it. Null: nothing to do.</param>
	public static ProfileDocument StopIgnoring(ProfileDocument document, string? ignored) =>
		ignored is null ? document : FollowedDevices.Change(document, (library, own) => DeviceLibrary.StopIgnoring(library, own, ignored));

	/// <summary>Takes a device out of the profile that the library doesn't have (<see cref="DevicesRow.IsLost"/>).</summary>
	public static ProfileDocument RemoveLost(ProfileDocument document, string alias) =>
		FollowedDevices.Change(document, (library, own) => DeviceLibrary.Remove(library, own, alias));

	/// <summary>Such a device becomes one of the library, or connected hardware that the library doesn't know. Its routes follow.</summary>
	/// <returns>The id that it has now.</returns>
	public static string AssignLost(Workspace work, string alias, string? twin, string system, ConnectedDevice? hardware)
	{
		work.EndStep();
		work.EditStored((profile, library) =>
		{
			(profile, alias) = DeviceLibrary.Assign(profile, library, alias, twin, system, hardware?.ToIdentity(DateTimeOffset.UtcNow), work.Kinds);
			return (profile, library);
		});
		return alias;
	}

	/// <summary>
	/// A new profile with the devices of the open one. It follows the library if there is one, also if the open one doesn't: then
	/// it has those that are the same there from it, and a copy of the others.
	/// </summary>
	public static ProfileDocument WithDevicesForNew(Workspace work, ProfileDocument profile)
	{
		if (work.Document is { DeviceFile: not null, Followed: { } followed })
		{
			return profile with { DeviceFile = work.Document.DeviceFile, Devices = DeviceLibrary.ForNewProfile(followed.Own) };
		}

		profile = profile with { Devices = work.Document.Devices };
		if (Library(work) is not { } library)
		{
			return profile;
		}

		var pairs = DeviceFileJoin.Pair(DeviceLibrary.WithoutIgnored(profile.Devices), library).Select(static pair => pair.Kind == DevicePairKind.Certain ? pair : pair with { FileAlias = null });
		var joined = DeviceLibrary.Join(profile, DeviceLibrary.FileName, library, [..pairs]).Profile;
		return joined with { Devices = DeviceLibrary.ForNewProfile(joined.Devices) };
	}

	/// <summary>Makes the library of this PC anew where it is gone or can't be read. The app keeps the file that can't be read.</summary>
	/// <param name="copy">What it becomes. Null for an empty one.</param>
	/// <returns>Why that didn't work, or what takes it back, which says itself why it doesn't work. Neither if another window was faster.</returns>
	public static async Task<(string? Failure, Func<Task<string?>>? TakeBack)> RenewLibraryAsync(HostConnection host, StoredVersion? copy)
	{
		try
		{
			var reply = await host.AskAsync("library.renew", json => WriteCopy(json, copy));
			SharedDevices.Current.Take(reply);
			var kept = reply.TryGetProperty("kept", out var name) ? name.GetString() : null;
			return (null, () => TakeBackAsync(host, copy, kept));
		}
		catch (HostException exception) when (exception.Code != "deviceFile.exists")
		{
			return ($"{(copy is null ? "The device library can’t be made" : "The copy can’t be used")}: {exception.Message}", null);
		}
		catch (HostException)
		{
			// Another window was faster.
			return (await LoadAsync(host), null);
		}
		catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			return (NotReached, null);
		}
	}

	private static void WriteCopy(Utf8JsonWriter json, StoredVersion? copy)
	{
		if (copy is not null)
		{
			json.WriteString("copy", copy.Version);
		}
	}

	private static async Task<string?> TakeBackAsync(HostConnection host, StoredVersion? copy, string? kept)
	{
		try
		{
			SharedDevices.Current.Take(await host.AskAsync("library.takeBack", json =>
			{
				WriteCopy(json, copy);
				if (kept is not null)
				{
					json.WriteString("kept", kept);
				}
			}));
			return null;
		}
		catch (HostException exception)
		{
			return $"This can’t be undone: {exception.Message}";
		}
		catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			return NotReached;
		}
	}

	/// <summary>Makes the library of this PC if there is none.</summary>
	/// <returns>Why there is none now.</returns>
	private static async Task<string?> MakeLibraryAsync(HostConnection host)
	{
		var shared = SharedDevices.Current;
		if (shared.Find(DeviceLibrary.FileName) is { IsGone: false } there)
		{
			return there.Failure is { } text ? $"The device library can’t be read: {text}" : null;
		}

		var document = new DeviceFileDocument
		{
			FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = ImmutableSortedDictionary<string, DeviceDto>.Empty,
		};
		try
		{
			var reply = await host.AskAsync("deviceFile.create", json =>
			{
				json.WriteString("name", "library");
				json.WriteBoolean("library", true);
				json.WritePropertyName("document");
				json.WriteRawValue(ProfileJson.Write(document));
			});
			shared.Saved(reply.GetProperty("name").GetString()!, reply.GetProperty("revision").GetInt32(), document);
			return null;
		}
		catch (HostException exception) when (exception.Code != "deviceFile.exists")
		{
			return $"The device library can’t be made: {exception.Message}";
		}
		catch (HostException)
		{
			// Another window was faster.
		}
		catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			return NotReached;
		}

		return await LoadAsync(host);
	}

	private static async Task<string?> LoadAsync(HostConnection host)
	{
		try
		{
			SharedDevices.Current.Load(await host.AskAsync("deviceFiles.get"));
			return null;
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			return NotReached;
		}
	}
}
