using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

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
				IsImport = version.TryGetProperty("import", out _),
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
		return new(SharedDevices.Parse(reply.GetProperty("base").GetRawText()), SharedDevices.Parse(reply.GetProperty("theirs").GetRawText()), reply.GetProperty("serial").GetInt64())
		{
			Common = reply.TryGetProperty("common", out var common) ? common.GetString() : null,
			Applied = reply.TryGetProperty("applied", out var applied) ? SharedDevices.Parse(applied.GetRawText()) : null,
		};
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

		if (reply.TryGetProperty("library", out var library))
		{
			SharedDevices.Current.NoteLibrary(document, library.GetString()!);
		}

		return document;
	}

	/// <inheritdoc cref="TimeText.When"/>
	public static string When(DateTime local, DateTime now) => TimeText.When(local, now);
}
