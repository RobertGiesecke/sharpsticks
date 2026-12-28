using System.Globalization;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A line in the list of versions.</summary>
public sealed record ListedVersion
{
	public required StoredVersion Stored { get; init; }

	/// <summary>Given by the user. Null for one that is called by its time.</summary>
	public string? Name { get; init; }

	/// <summary>What was changed since the one before it.</summary>
	public string? About { get; init; }

	/// <summary>The app has kept it by itself. All others were applied.</summary>
	public bool IsAutomatic { get; init; }

	/// <summary>The game runs it now.</summary>
	public bool Runs { get; init; }

	public string Id => Stored.Version;

	/// <summary>"Good one", "Applied 14:02, 3 routes in Combat", or "14:02, 3 routes in Combat".</summary>
	public string Title(DateTime now)
	{
		if (Name is not null)
		{
			return Name;
		}

		var saved = Stored.SavedAt.LocalDateTime;
		var time = saved.Date == now.Date ? saved.ToString("HH:mm", CultureInfo.InvariantCulture) : ProfileVersions.When(saved, now);
		return (IsAutomatic ? time : $"Applied {time}") + (About is null ? string.Empty : $", {About}");
	}
}

/// <summary>The kept versions of a profile, as the app sends them.</summary>
public static class ProfileVersions
{
	/// <summary>The versions of one branch, newest first.</summary>
	/// <exception cref="HostException">The app refused the request.</exception>
	//TODO: all branches as a graph, with where they start (library design, section 6c).
	public static async Task<List<ListedVersion>> ListAsync(HostConnection host, string profileId, string branch)
	{
		var reply = await host.AskAsync("versions.list", json => json.WriteString("profile", profileId));
		return
		[
			..reply.GetProperty("versions").EnumerateArray().Where(IsOfBranch).Select(static version => new ListedVersion
			{
				Stored = new() { Version = version.GetProperty("version").GetString()!, SavedAt = version.GetProperty("savedAt").GetDateTimeOffset() },
				Name = version.TryGetProperty("name", out var name) ? name.GetString() : null,
				About = version.TryGetProperty("about", out var about) ? about.GetString() : null,
				IsAutomatic = version.GetProperty("kind").GetString() == VersionInfo.Automatic,
				Runs = version.TryGetProperty("runs", out _),
			}),
		];

		// One whose branch was removed says nothing about it.
		bool IsOfBranch(JsonElement version) => version.GetProperty("kind").GetString() != VersionInfo.BranchPoint
			&& (!version.TryGetProperty("branch", out var of) || of.GetString() == branch);
	}

	/// <summary>Keeps the branch as it is now.</summary>
	/// <returns>The new version, or the newest one if it was the same.</returns>
	/// <exception cref="HostException">The app refused the request.</exception>
	public static async Task<string> KeepAsync(HostConnection host, string profileId, string branch, string name)
	{
		var reply = await host.AskAsync("versions.keep", json =>
		{
			json.WriteString("profile", profileId);
			json.WriteString("branch", branch);
			json.WriteString("name", name);
		});
		return reply.GetProperty("version").GetString()!;
	}

	/// <param name="name">Empty to take the name away.</param>
	/// <exception cref="HostException">The app refused the request.</exception>
	public static Task NameAsync(HostConnection host, string profileId, string version, string name) => host.AskAsync("versions.name", json =>
	{
		json.WriteString("profile", profileId);
		json.WriteString("version", version);
		json.WriteString("name", name);
	});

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
