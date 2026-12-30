using System.Text.Json;

namespace SharpSticks.Profiles;

// The files in the profile folder that can't be opened. They come with every list of profiles, and the page can only have them
// shown in the file manager, or replaced by a version of the profile. When one can be read again, the folder's watcher finds
// that, and it is a profile like the others.
public sealed partial class EditorSession
{
	private static void WriteUnreadable(Utf8JsonWriter json, IProfileStore store)
	{
		json.WriteStartArray("unreadable");
		foreach (var file in store.Unreadable())
		{
			json.WriteStartObject();
			json.WriteString("profile", file.Id);
			json.WriteString("name", file.Name);
			json.WriteString("file", file.File);
			json.WriteString("path", file.Path);
			json.WriteString("why", JsonNamingPolicy.CamelCase.ConvertName(file.Kind.ToString()));
			if (file.Reason is not null)
			{
				json.WriteString("reason", file.Reason);
			}

			if (file.Detail is not null)
			{
				json.WriteString("detail", file.Detail);
			}

			if (file is { Kind: UnreadableKind.Damaged, ProfileId: { } profileId } && store.VersionFor(profileId) is { } version)
			{
				json.WriteString("version", version.Version);
				json.WriteString("aside", store.AsideFolder(profileId));
			}

			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	private string GetProfiles(long? id)
	{
		// The page asks for a file that was broken a moment ago. Nothing else may have looked since.
		Sessions.NoticeFiles(store);
		return Reply(id, json =>
		{
			WriteProfiles(json);
			WriteLastPlaces(json, store, store.List());
		});
	}

	/// <summary>The page has to name the version that the list offers. So it can't be another one than the user has read there.</summary>
	private string RenewProfile(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (Text(root, "version") is not { } text || StoredVersion.Parse(text) is not { } version)
		{
			return Error(id, "request.invalid", "The request needs the name of a version, as the list of profiles gives it.");
		}

		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (store.Renew(profileId, version) is not { } kept)
			{
				return Error(id, "profile.changed", "The file or its versions have changed just now, so nothing was replaced.");
			}

			// Every page hears of it, this one too, as if the file had been repaired by hand.
			Sessions.NoticeFiles(store);
			var name = NameOf(profileId);
			return Reply(id, json =>
			{
				json.WriteString("name", name);
				json.WriteString("kept", kept.Version);
			});
		}
	}

	/// <summary>
	/// The page names the file as the list does, or as <c>kept</c> in the answer to <c>profile.renew</c>, and never says where it is.
	/// </summary>
	private string ShowFile(JsonElement root, long? id)
	{
		if (Services.ShowFile is not { } show)
		{
			return Error(id, "file.show", "Folders can’t be opened from here.");
		}

		var profileId = ProfileId(root);
		var path = Text(root, "kept") is { } text ? StoredVersion.Parse(text) is { } kept ? store.AsideFile(profileId, kept) : null
			: store.Unreadable().FirstOrDefault(file => ProfileIds.Comparer.Equals(file.Id, profileId))?.Path;
		if (path is null || !File.Exists(path))
		{
			return Error(id, "file.missing", "This file is gone.");
		}

		try
		{
			show(path);
			return Reply(id, static _ => { });
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
		{
			return Error(id, "file.show", $"The folder can’t be opened: {exception.Message}");
		}
	}
}