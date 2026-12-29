using System.Text.Json;

namespace SharpSticks.Profiles;

// Connected devices and output slots: devices.get (library design, section 7).
public sealed partial class EditorSession
{
	private const string DevicesChanged = "devices.changed";

	private readonly DeviceChanges _DeviceChanges = new();
	private readonly Lock _DevicesGate = new();
	private bool _WatchesDevices;

	/// <summary>The profile that the page asked about last. News of the devices are for this one.</summary>
	private string? _DevicesProfile;

	private string? Devices(string type, JsonElement root, long? id) => type switch
	{
		"devices.get" => GetDevices(root, id),
		"device.assign" => AssignDevice(root, id),
		_ => DeviceFiles(type, root, id),
	};

	/// <summary>
	/// The user has said which of several devices one of the profile is. The page stores that in the profile as any
	/// other assignment. This tells the profile that runs, which binds the device without starting again.
	/// </summary>
	private string AssignDevice(JsonElement root, long? id)
	{
		if (Text(root, "alias") is not { Length: > 0 } alias || !root.TryGetProperty("instanceGuid", out var instance) || !instance.TryGetGuid(out var instanceGuid))
		{
			return Error(id, "request.invalid", "device.assign needs an alias and an instanceGuid.");
		}

		Services.Running?.Assign(ProfileId(root), alias, instanceGuid);
		return Reply(id, static _ => { });
	}

	private void WatchDevices()
	{
		if (_WatchesDevices || Push is null)
		{
			return;
		}

		_WatchesDevices = true;
		if (Services.Devices is { } source)
		{
			source.Changed += OnDevicesChanged;
			OnClose(() => source.Changed -= OnDevicesChanged);
		}

		if (Services.Running is { } running)
		{
			running.Reported += PushReported;
			OnClose(() => running.Reported -= PushReported);
		}
	}

	// A message of the profile that runs: it knows its devices, the page has to know which profile it is.
	private void PushReported(string profileId, string message) =>
		Push!($"{{\"profile\":{JsonSerializer.Serialize(profileId, DeviceListJsonContext.Default.String)},{message.AsSpan(1)}");

	private void OnDevicesChanged() => _ = PushDevicesAsync();

	private async Task PushDevicesAsync()
	{
		if (Services.Devices is not { } source)
		{
			return;
		}

		var reading = source.ReadAsync();
		await ((Task)reading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
		string? profileId;
		lock (_DevicesGate)
		{
			profileId = _DevicesProfile;
		}

		try
		{
			var document = profileId is not null && store.Read(profileId) is { } text ? ProfileJson.Parse(text) : null;
			Push?.Invoke(Message(DevicesChanged, null, json => WriteResult(json, document is null ? null : profileId, document, reading)));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProfileException)
		{
			// The profile can't be read right now. The next change tells again.
		}
	}

	/// <summary>Says what has happened to the profile's devices since the last look, each as an event of its own.</summary>
	private void TellChanges(string profileId, ImmutableArray<DeviceMatch> matches)
	{
		ImmutableArray<DeviceChange> changes;
		lock (_DevicesGate)
		{
			changes = _DeviceChanges.Next(profileId, matches);
		}

		foreach (var change in changes)
		{
			// Only the profile's own process knows when its routes work again, and it says so itself.
			if (change.Kind == DeviceEventKind.Reconnected && Services.Running?.IsRunning(profileId) == true)
			{
				continue;
			}

			Push?.Invoke(Message(change.Kind switch
			{
				DeviceEventKind.Lost => "device.disconnected",
				DeviceEventKind.Reconnected => "device.reconnected",
				_ => "device.needsChoice",
			}, null, json =>
			{
				json.WriteString("profile", profileId);
				if (change.Kind == DeviceEventKind.NeedsChoice)
				{
					json.WriteStartArray("aliases");
					foreach (var alias in change.Aliases)
					{
						json.WriteStringValue(alias);
					}

					json.WriteEndArray();
					json.WritePropertyName("candidates");
					JsonSerializer.Serialize(json, change.Candidates, DeviceListJsonContext.Default.ImmutableArrayConnectedDevice);
				}
				else
				{
					json.WriteString("alias", change.Aliases[0]);
				}

				if (change.Match is { } match)
				{
					json.WriteString("match", match == DeviceMatchKind.Exact ? "exact" : "product");
				}
			}));
		}
	}

	/// <summary>
	/// Answers at once. Finding out what is connected takes a moment, so unless it was just done, the
	/// answer has the state "reading" and the list follows as the event devices.changed.
	/// </summary>
	// The page stores the details of the devices that were found with the next profile it sends: DevicesEdits.Refresh.
	private string GetDevices(JsonElement root, long? id)
	{
		WatchDevices();
		string? profileId = null;
		ProfileDocument? document = null;
		if (root.TryGetProperty("profile", out _))
		{
			profileId = ProfileId(root);
			if (store.Read(profileId) is not { } text)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			document = ProfileJson.Parse(text);
		}

		lock (_DevicesGate)
		{
			_DevicesProfile = profileId;
		}

		if (Services.Devices is not { } source)
		{
			return Reply(id, json => WriteDevices(json, profileId, document, "unavailable"));
		}

		var reading = source.ReadAsync();
		if (reading.IsCompleted)
		{
			return Reply(id, json => WriteResult(json, profileId, document, reading));
		}

		_ = PushWhenReadAsync(reading, profileId, document);
		return Reply(id, json => WriteDevices(json, profileId, document, "reading"));
	}

	private async Task PushWhenReadAsync(Task<DeviceList> reading, string? profileId, ProfileDocument? document)
	{
		await ((Task)reading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
		Push?.Invoke(Message(DevicesChanged, null, json => WriteResult(json, profileId, document, reading)));
	}

	private void WriteResult(Utf8JsonWriter json, string? profileId, ProfileDocument? document, Task<DeviceList> ended)
	{
		if (ended.IsCompletedSuccessfully)
		{
			WriteDevices(json, profileId, document, "ready", ended.Result);
		}
		else
		{
			// Whatever went wrong, the page can still show what the profile knows.
			WriteDevices(json, profileId, document, "failed", message: ended.Exception?.InnerException?.Message ?? "It took too long.");
		}
	}

	private void WriteDevices(Utf8JsonWriter json, string? profileId, ProfileDocument? document, string state,
		DeviceList? list = null, string? message = null)
	{
		if (profileId is not null)
		{
			json.WriteString("profile", profileId);
		}

		// The page runs in the browser and can't tell.
		if ((list?.System ?? DeviceMatching.CurrentPlatform) is { } system)
		{
			json.WriteString("system", system);
		}

		json.WriteString("state", state);
		if (message is not null)
		{
			json.WriteString("message", message);
		}

		var devices = document switch
		{
			null => ImmutableSortedDictionary<string, DeviceDto>.Empty,
			{ DeviceFile: { } name } => WriteDeviceFile(json, document, name),
			_ => LoadedProfile.FromDocument(document).Devices,
		};
		var matches = DeviceMatch.Find(devices, list);
		if (profileId is not null && list is not null)
		{
			// What the page ignores or adds counts at once, also while a profile that runs still has its old devices.
			var edited = Edited(profileId);
			// Before the list goes out, so that the page hears what happened and then sees it.
			TellChanges(profileId, edited is null ? matches : [..matches.Where(match => match.Alias is not { } alias || !edited.Ignored.ContainsKey(alias))]);
			matches = edited is null ? matches : DeviceMatch.Tell(matches, edited, list);
		}

		json.WritePropertyName("devices");
		JsonSerializer.Serialize(json, matches, DeviceListJsonContext.Default.ImmutableArrayDeviceMatch);
		json.WritePropertyName("outputs");
		JsonSerializer.Serialize(json, Slots(document, list), DeviceListJsonContext.Default.ImmutableArrayOutputSlot);
	}

	private static ImmutableArray<OutputSlot> Slots(ProfileDocument? document, DeviceList? list)
	{
		var outputs = document?.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty;
		var slots = (list?.Outputs).OrEmpty();
		// On Linux a device appears when a profile uses it, so none is missing.
		var missing = list?.System == DeviceMatching.Windows
			? outputs.Values.Select(static output => output.DeviceId).Except(slots.Select(static slot => slot.DeviceId))
			: [];
		return
		[
			..slots.Select(slot => slot with { Output = IdOf(slot.DeviceId) }),
			..missing.Select(slot => new OutputSlot { DeviceId = slot, Output = IdOf(slot), Status = OutputSlotStatus.Missing }),
		];

		string? IdOf(uint slot) => outputs.FirstOrDefault(output => output.Value.DeviceId == slot).Key;
	}

	/// <summary>The library with what is in it, without what the profile has otherwise.</summary>
	/// <returns>The devices as they are in effect.</returns>
	private ImmutableSortedDictionary<string, DeviceDto> WriteDeviceFile(Utf8JsonWriter json, ProfileDocument document, string name)
	{
		json.WriteStartObject("deviceFile");
		json.WriteString("name", name);
		json.WriteStartArray("sharedWith");
		foreach (var other in store.List().Where(other => !ProfileIds.Comparer.Equals(other.Id, document.Id) && Uses(other.Id, name)))
		{
			json.WriteStringValue(other.Name);
		}

		json.WriteEndArray();
		var devices = ImmutableSortedDictionary<string, DeviceDto>.Empty;
		try
		{
			// Loading it as a whole also refuses a name that leads out of the folder.
			devices = LoadedProfile.FromDocument(document, store.ReadDeviceFile).Devices;
			json.WritePropertyName("document");
			json.WriteRawValue(ProfileJson.Write(new DeviceFileDocument
			{
				FormatVersion = ProfileDocument.CurrentFormatVersion,
				FileKind = DeviceFileDocument.DevicesFileKind,
				Devices = store.ReadDeviceFile(name).Devices,
			}));
		}
		catch (ProfileException exception)
		{
			json.WriteString("message", exception.Problems is [var first, ..] ? first.Message : exception.Message);
		}

		json.WriteEndObject();
		return devices;
	}

	private bool Uses(string profileId, string deviceFile)
	{
		try
		{
			// File names are compared as Windows does it.
			return store.Read(profileId) is { } text
			       && string.Equals(ProfileJson.Parse(text).DeviceFile, deviceFile, StringComparison.OrdinalIgnoreCase);
		}
		catch (ProfileException)
		{
			return false;
		}
	}
}
