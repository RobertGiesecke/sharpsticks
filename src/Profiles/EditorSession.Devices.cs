using System.Text.Json;

namespace SharpSticks.Profiles;

// Connected devices and output slots: devices.get (library design, section 7).
public sealed partial class EditorSession
{
	private const string DevicesChanged = "devices.changed";

	private string? Devices(string type, JsonElement root, long? id) => type == "devices.get" ? GetDevices(root, id) : DeviceFiles(type, root, id);

	/// <summary>
	/// Answers at once. Finding out what is connected takes a moment, so unless it was just done, the
	/// answer has the state "reading" and the list follows as the event devices.changed.
	/// </summary>
	//TODO: refresh the stored details and "last seen" of the devices that were found, on Apply. Now only assigning a device stores them.
	//TODO: devices.changed when a device is plugged in or out. It needs a watcher (library design, section 6b).
	private string GetDevices(JsonElement root, long? id)
	{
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

		var devices = document?.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;
		if (document?.DeviceFile is { } name)
		{
			devices = WriteDeviceFile(json, document, name);
		}

		json.WritePropertyName("devices");
		JsonSerializer.Serialize(json, DeviceMatch.Find(devices, list), DeviceListJsonContext.Default.ImmutableArrayDeviceMatch);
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

	/// <summary>The shared file with what is in it, because the page has no other way to get it.</summary>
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
				Devices = devices,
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
