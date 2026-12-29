using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A line in the list of versions.</summary>
public sealed record ListedVersion
{
	public required StoredVersion Stored { get; init; }

	/// <summary>Given by the user. Null for one that is called by its time.</summary>
	public string? Name { get; init; }

	public string? Note { get; init; }

	/// <summary>What was changed since the one before it.</summary>
	public string? About { get; init; }

	/// <summary>The app has kept it by itself. All others were applied.</summary>
	public bool IsAutomatic { get; init; }

	/// <summary>The game runs it now.</summary>
	public bool Runs { get; init; }

	/// <summary>Null for one whose branch was removed. It then belongs to all.</summary>
	public string? Branch { get; init; }

	/// <summary>The version it was made from, which can be one of another branch. Null for the first one.</summary>
	public string? Parent { get; init; }

	/// <summary>The version of another branch that was merged into this one.</summary>
	public string? MergedFrom { get; init; }

	/// <summary>How many versions it stands for, if neighbors were merged into it. Otherwise 1.</summary>
	public int Merged { get; init; } = 1;

	/// <summary>The ones that were merged into it can still be brought back.</summary>
	public bool CanRestore { get; init; }

	/// <summary>Only the state with which a branch was started. The user has not kept it, so it has no line.</summary>
	public bool IsStart { get; init; }

	public string Id => Stored.Version;

	/// <summary>What it is called if it has no name.</summary>
	public string Kind => IsStart ? "Start of the branch" : IsAutomatic ? "Automatic" : "Applied";

	/// <summary>"Today, 14:05"</summary>
	public string Time(DateTime now) => ProfileVersions.When(Stored.SavedAt.LocalDateTime, now);

	/// <summary>"Good one" or "Applied, Today, 14:02".</summary>
	public string Label(DateTime now) => Name ?? $"{Kind}, {Time(now)}";
}

/// <summary>The kept versions of a profile, as the app sends them.</summary>
public static class ProfileVersions
{
	/// <summary>The versions of all branches, newest first, also those with <see cref="ListedVersion.IsStart"/>.</summary>
	/// <exception cref="HostException">The app refused the request.</exception>
	public static async Task<ImmutableArray<ListedVersion>> ListAsync(HostConnection host, string profileId)
	{
		var reply = await host.AskAsync("versions.list", json => json.WriteString("profile", profileId));
		return
		[
			..reply.GetProperty("versions").EnumerateArray().Select(static version => new ListedVersion
			{
				Parent = version.TryGetProperty("parent", out var parent) ? parent.GetString() : null,
				MergedFrom = version.TryGetProperty("mergedFrom", out var merged) ? merged.GetString() : null,
				IsStart = version.GetProperty("kind").GetString() == VersionInfo.BranchPoint,
				Branch = version.TryGetProperty("branch", out var of) ? of.GetString() : null,
				Stored = new() { Version = version.GetProperty("version").GetString()!, SavedAt = version.GetProperty("savedAt").GetDateTimeOffset() },
				Name = version.TryGetProperty("name", out var name) ? name.GetString() : null,
				Merged = version.TryGetProperty("merged", out var count) ? count.GetInt32() : 1,
				CanRestore = version.TryGetProperty("canRestore", out var can) && can.GetBoolean(),
				Note = version.TryGetProperty("note", out var note) ? note.GetString() : null,
				About = version.TryGetProperty("about", out var about) ? about.GetString() : null,
				IsAutomatic = version.GetProperty("kind").GetString() == VersionInfo.Automatic,
				Runs = version.TryGetProperty("runs", out _),
			}),
		];
	}

	/// <summary>A branch as it is now, and the last state that it had in common with another one.</summary>
	/// <exception cref="HostException">The app refused the request.</exception>
	/// <exception cref="ProfileException">One of the states can't be read.</exception>
	public static async Task<BranchState> CompareAsync(HostConnection host, string profileId, string branch, string with)
	{
		var reply = await host.AskAsync("branch.compare", json =>
		{
			json.WriteString("profile", profileId);
			json.WriteString("branch", branch);
			json.WriteString("with", with);
		});
		return new(SharedDevices.Parse(reply.GetProperty("base").GetRawText()), SharedDevices.Parse(reply.GetProperty("theirs").GetRawText()), reply.GetProperty("serial").GetInt64());
	}

	/// <summary>Keeps the newest of some neighbors, with the latest name, and hides the others.</summary>
	/// <exception cref="HostException">The app refused the request, because a branch starts from one of them.</exception>
	public static Task MergeAsync(HostConnection host, string profileId, string from, string to) => host.AskAsync("versions.squash", json =>
	{
		json.WriteString("profile", profileId);
		json.WriteString("from", from);
		json.WriteString("to", to);
	});

	/// <summary>Brings a deleted version back, or the ones that were merged into it.</summary>
	/// <exception cref="HostException">The app refused the request.</exception>
	public static Task RestoreAsync(HostConnection host, string profileId, string version) => host.AskAsync("versions.restore", json =>
	{
		json.WriteString("profile", profileId);
		json.WriteString("version", version);
	});

	/// <param name="note">Empty to take the note away.</param>
	/// <exception cref="HostException">The app refused the request.</exception>
	public static Task NoteAsync(HostConnection host, string profileId, string version, string note) => host.AskAsync("versions.note", json =>
	{
		json.WriteString("profile", profileId);
		json.WriteString("version", version);
		json.WriteString("note", note);
	});

	/// <exception cref="HostException">The app refused the request, because something needs the version.</exception>
	public static Task DeleteAsync(HostConnection host, string profileId, string version) => host.AskAsync("versions.delete", json =>
	{
		json.WriteString("profile", profileId);
		json.WriteString("version", version);
	});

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
		var document = SharedDevices.Parse(reply.GetProperty("document").GetRawText()) with { Id = profileId };
		if (reply.TryGetProperty("usedDevices", out var used))
		{
			// A shared device file is no part of a version, so the version says which of its devices it used.
			SharedDevices.Current.NoteUsed(document, ProfileJson.ParseDevices(used.GetRawText()).Devices);
		}

		return document;
	}

	/// <summary>"Today, 14:20", "20 Dec, 21:40", and the year only if it is another one.</summary>
	public static string When(DateTime local, DateTime now) =>
		local.Date == now.Date
			? local.ToString("'Today', HH:mm", CultureInfo.InvariantCulture)
			: local.ToString(local.Year == now.Year ? "d MMM, HH:mm" : "d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
}
