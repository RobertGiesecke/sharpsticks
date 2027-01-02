using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where the settings of an input device come from, and what the user can do about it: the device library, or only this profile.</summary>
public static class LibraryEdits
{
	public const string NotReached = "SharpSticks can’t be reached, so nothing was changed.";

	/// <summary>The devices of the library that the profile follows, or could follow. Null if there is none, or if it can't be read.</summary>
	public static ImmutableSortedDictionary<string, DeviceDto>? Library(Workspace work) =>
		work.Document.DeviceFile is null ? SharedDevices.Current.Library?.Devices : work.Document.Followed?.Library;

	/// <summary>Whether whatever the profile doesn't set itself for the device comes from the library.</summary>
	public static bool Follows(ProfileDocument document, string alias) =>
		document.Followed is { } followed && DeviceLibrary.Follows(followed.Library, followed.Own, alias);

	/// <summary>Whether any device of the profile comes from the library.</summary>
	public static bool Follows(ProfileDocument document) => document.Devices?.Keys.Any(alias => Follows(document, alias)) == true;

	/// <summary>Whether the profile has devices, and all of them itself. Not if its library is gone or can't be read: nobody knows then what it follows.</summary>
	public static bool HasOnlyOwn(ProfileDocument document) =>
		document is { Devices.IsEmpty: false } && (document.DeviceFile is null || document.Followed?.Library is not null) && !Follows(document);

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

		var (stored, before) = (FollowedDevices.Stored(work.Document), work.Document.Devices![alias]);
		var (next, changed, id) = DeviceLibrary.Attach(stored.DeviceFile is null ? Join(stored, library) : stored, library, alias, twin, work.Kinds);

		// Where an axis rests can have come from the library, and that changes what routes do. The device may have another id now.
		alias = id;
		var after = FollowedDevices.Of(next, changed);
		var text = RouteReading.DescribeFollowing(after, DeviceLibrary.NoDevices.SetItem(id, before), out var asks);

		work.EditStored((_, _) => (next, changed), (_, _) => text, asks, library, canUndo: true);
		if (joins && twin is not null)
		{
			SharedDevices.Current.Note(work);
		}

		DevicesView.Of(work).Select(PlaceText.DeviceKey(alias));

		ProfileDocument Join(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto> known)
		{
			var (joined, renamed) = DeviceLibrary.JoinApart(profile, SharedDevices.Current.LibraryFile, known, work.Kinds);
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

	/// <summary>
	/// "To the library" and "All to the library". What this profile has removed is then removed from the library, and other profiles
	/// lose it too, so a notice says that, with whom it reaches.
	/// </summary>
	/// <param name="host">Knows the other profiles. Null: the notice doesn't name them.</param>
	/// <param name="thing">Null for all of the device.</param>
	/// <param name="beforeEdit">Called right before the change. The app may have to be asked first.</param>
	public static async Task SaveOwnAsync(Workspace work, HostConnection? host, string alias, string? thing = null, Action? beforeEdit = null)
	{
		var text = LibraryText.RemovedFromLibrary(work.Document, Removed());
		if (text is not null && host is not null && work.Document is { DeviceFile: { } file, Followed: { Library: { } library, Own: var own } })
		{
			var (others, routes) = await ReachedAsync(host, work, file, alias, DeviceLibrary.Save(library, own, alias, thing).Library);

			// It may be another state by now.
			text = LibraryText.RemovedFromLibrary(work.Document, Removed(), others);
			text = text is null || routes is null ? text : $"{text} {routes}";
		}

		beforeEdit?.Invoke();
		work.EndStep();
		work.EditLibrary((library, own) => DeviceLibrary.Save(library, own, alias, thing), (_, _) => text, canUndo: true);

		List<DeviceDifference> Removed() =>
			[..Differences(work.Document, alias).Where(difference => (thing is null || difference.Thing == thing) && difference is { Own: null, Library: not null })];
	}

	/// <summary>The other profiles that follow the library for a device, and what becomes of routes in others if this is the library. Nothing if the app doesn't say it soon.</summary>
	private static async Task<(ImmutableArray<string> Others, string? Routes)> ReachedAsync(HostConnection host, Workspace work, string file, string alias,
		ImmutableSortedDictionary<string, DeviceDto> library)
	{
		var others = ImmutableArray<string>.Empty;
		try
		{
			var reply = await AskAsync("deviceFile.uses", json =>
			{
				json.WriteString("name", file);
				json.WriteString("device", alias);
			});
			others = OthersIn(reply, work);
			return (others, SharedDevices.Current.Find(file) is { Document: { } document, Devices: { } before }
				? await ChangedRoutesAsync(AskAsync, work, file, before, document with { Devices = library })
				: null);
		}
		catch (Exception exception) when (exception is HostException or TimeoutException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			return (others, null);
		}

		Task<JsonElement> AskAsync(string type, Action<Utf8JsonWriter> write) => host.AskAsync(type, write).WaitAsync(TimeSpan.FromSeconds(2));
	}

	/// <summary>The names in an answer to deviceFile.uses, without the profile that is open here.</summary>
	public static ImmutableArray<string> OthersIn(JsonElement reply, Workspace work) =>
	[
		..reply.GetProperty("follows").EnumerateArray()
			.Where(profile => !ProfileIds.Comparer.Equals(profile.GetProperty("profile").GetString()!, work.ProfileId)).Select(static profile => profile.GetProperty("name").GetString()!),
	];

	/// <summary>"2 routes in Training now behave differently": what a change of the library does to other profiles. The open one shows it itself.</summary>
	/// <param name="before">The library as its file has it.</param>
	/// <param name="document">What the file becomes.</param>
	/// <returns>Null if it does nothing to them.</returns>
	/// <exception cref="HostException">The app doesn't say it.</exception>
	public static async Task<string?> ChangedRoutesAsync(Func<string, Action<Utf8JsonWriter>, Task<JsonElement>> ask, Workspace work, string file,
		ImmutableSortedDictionary<string, DeviceDto> before, DeviceFileDocument document)
	{
		if (DeviceLibrary.AxesThatRestElsewhere(before, document.Devices!).Count == 0)
		{
			return null;
		}

		var reply = await ask("deviceFile.uses", json =>
		{
			json.WriteString("name", file);
			json.WritePropertyName("document");
			json.WriteRawValue(ProfileJson.Write(document));
		});
		var others = reply.GetProperty("profiles").EnumerateArray()
			.Where(profile => !ProfileIds.Comparer.Equals(profile.GetProperty("profile").GetString(), work.ProfileId))
			.Select(static profile => (Name: profile.GetProperty("name").GetString()!, Routes: profile.GetProperty("routes").GetInt32())).ToList();
		return others.Count == 0 ? null : LibraryText.ChangedRoutes(others);
	}

	/// <summary>"Drop" and "Drop all". What the profile needs stays.</summary>
	/// <param name="thing">Null for all of the device.</param>
	/// <param name="onlyRemoved">"Drop all removed": what the profile has itself stays.</param>
	public static void Drop(Workspace work, string alias, string? thing = null, bool onlyRemoved = false)
	{
		if (work.Document.Followed is not { Library: { } library, Own: { } own })
		{
			return;
		}

		ImmutableArray<DeviceDifference> dropped =
			[..Differences(work.Document, alias).Where(difference => (thing is null || difference.Thing == thing) && (!onlyRemoved || difference.Own is null) && !IsNeeded(work.Document, difference))];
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
		if (work.Document is { DeviceFile: { } file, Followed: { } followed })
		{
			// There is only one for new profiles, whatever the open one follows.
			if (!SharedDevices.Current.IsLibrary(file) && SharedDevices.Current.Library is { Devices: { } one })
			{
				return LibraryMove.To(SharedDevices.Current.LibraryFile, one, followed.Library)
					.Apply(profile with { DeviceFile = file, Devices = DeviceLibrary.ForNewProfile(followed.Own) }, work.Kinds).Document;
			}

			return profile with { DeviceFile = work.Document.DeviceFile, Devices = DeviceLibrary.ForNewProfile(followed.Own) };
		}

		profile = profile with { Devices = work.Document.Devices };
		if (Library(work) is not { } library)
		{
			return profile;
		}

		var pairs = DeviceFileJoin.Pair(DeviceLibrary.WithoutIgnored(profile.Devices), library).Select(static pair => pair.Kind == DevicePairKind.Certain ? pair : pair with { FileAlias = null });
		var joined = DeviceLibrary.Join(profile, SharedDevices.Current.LibraryFile, library, [..pairs]).Profile;
		return joined with { Devices = DeviceLibrary.ForNewProfile(joined.Devices) };
	}

	/// <summary>
	/// The output devices without what a profile says about them: what an axis or a button is called there is what this one game does with it,
	/// and so is where an axis stays during a pause.
	/// </summary>
	public static ImmutableSortedDictionary<string, OutputDto>? OutputsForNew(ImmutableSortedDictionary<string, OutputDto>? outputs) =>
		outputs?.ToImmutableSortedDictionary(static output => output.Key,
			static output => new OutputDto { DeviceId = output.Value.DeviceId, Name = output.Value.Name, Axes = output.Value.Axes, ButtonCount = output.Value.ButtonCount, HatCount = output.Value.HatCount },
			outputs.KeyComparer);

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
			return NotUndone(exception);
		}
		catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			return NotReached;
		}
	}

	/// <summary>Where the axes of a library rest, to tell whether that has changed.</summary>
	internal static string Rests(ImmutableSortedDictionary<string, DeviceDto>? devices) => string.Join('\n', (devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
		.SelectMany(static device => (device.Value.Axes ?? ImmutableSortedDictionary<string, DeviceAxisDto>.Empty).Where(static axis => axis.Value.Neutral is not null).Select(axis => $"{device.Key} {axis.Key} {axis.Value.Neutral}")));

	/// <summary>Why the app doesn't take something back. If it was changed since, the app says all of it.</summary>
	internal static string NotUndone(HostException exception) => IsChangedSince(exception) ? exception.Message : $"This can’t be undone: {exception.Message}";

	/// <summary>Whether the app won't take it back later either.</summary>
	internal static bool IsChangedSince(HostException exception) => exception.Code is "library.changed" or "profile.changed";

	/// <summary>Makes the library of this PC if there is none.</summary>
	/// <returns>Why there is none now.</returns>
	private static async Task<string?> MakeLibraryAsync(HostConnection host)
	{
		var shared = SharedDevices.Current;
		if (shared.Library is { IsGone: false })
		{
			return WhyUnreadable();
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
			shared.Made(reply.GetProperty("name").GetString()!, reply.GetProperty("revision").GetInt32(), document);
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

		return await LoadAsync(host) ?? WhyUnreadable();

		string? WhyUnreadable() => shared.Library?.Failure is { } text ? $"The device library can’t be read: {text}" : null;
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
