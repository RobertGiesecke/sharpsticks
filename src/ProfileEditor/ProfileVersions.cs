using System.Globalization;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The kept versions of a profile, as the app sends them.</summary>
public static class ProfileVersions
{
	/// <summary>Newest first.</summary>
	/// <exception cref="HostException">The app refused the request.</exception>
	public static async Task<List<StoredVersion>> ListAsync(HostConnection host, string profileId)
	{
		var reply = await host.AskAsync("versions.list", json => json.WriteString("profile", profileId));
		return
		[
			..reply.GetProperty("versions").EnumerateArray().Select(static version => new StoredVersion
			{
				Version = version.GetProperty("version").GetString()!,
				SavedAt = version.GetProperty("savedAt").GetDateTimeOffset(),
			}),
		];
	}

	/// <exception cref="HostException">The app refused the request.</exception>
	/// <exception cref="ProfileException">The version can't be read.</exception>
	public static async Task<ProfileDocument> GetAsync(HostConnection host, string profileId, StoredVersion version)
	{
		var reply = await host.AskAsync("versions.get", json =>
		{
			json.WriteString("profile", profileId);
			json.WriteString("version", version.Version);
		});

		// The id stays the profile's own, whatever the file says: Apply refuses another one.
		return ProfileJson.Parse(reply.GetProperty("document").GetRawText()) with { Id = profileId };
	}

	/// <summary>The name of the profile that runs now, or null.</summary>
	/// <exception cref="HostException">The app refused the request.</exception>
	public static async Task<string?> RunningAsync(HostConnection host)
	{
		var reply = await host.AskAsync("profiles.get");
		foreach (var profile in reply.GetProperty("profiles").EnumerateArray())
		{
			if (profile.GetProperty("state").GetString() == "running")
			{
				return profile.GetProperty("name").GetString();
			}
		}

		return null;
	}

	/// <summary>"Today, 14:20", "20 Dec, 21:40", and the year only if it is another one.</summary>
	public static string When(DateTime local, DateTime now) =>
		local.Date == now.Date
			? local.ToString("'Today', HH:mm", CultureInfo.InvariantCulture)
			: local.ToString(local.Year == now.Year ? "d MMM, HH:mm" : "d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
}
