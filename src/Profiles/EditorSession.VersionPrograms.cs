using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>A program with one state of a profile in it, which also runs without the app.</summary>
public sealed record VersionProgram
{
	/// <summary>Names it, together with the profile.</summary>
	public required string Key { get; init; }

	/// <summary>The versions of the profile that say what is in it.</summary>
	public ImmutableArray<string> Versions { get; init; } = [];

	public DateTimeOffset BuiltAt { get; init; }

	/// <summary>Compiled ahead of time. The others need the .NET runtime.</summary>
	public bool IsNative { get; init; }

	/// <summary>The user wanted it, so it doesn't count for the limit.</summary>
	public bool IsAsked { get; init; }

	/// <summary>The profile runs in it right now.</summary>
	public bool IsRunning { get; init; }

	/// <summary>When the profile last ran in it.</summary>
	public DateTimeOffset? WorkedAt { get; init; }

	/// <summary>It didn't start, so it isn't used.</summary>
	public bool IsBroken { get; init; }

	/// <summary>In bytes, with the copy of the source.</summary>
	public long Size { get; init; }

	/// <summary>The path of the program.</summary>
	public required string Path { get; init; }
}

/// <param name="HasSdk">The .NET SDK, without which nothing can be built.</param>
/// <param name="HasNative">The C++ build tools, for programs that need no .NET runtime.</param>
/// <param name="Native">What has to be installed for <paramref name="HasNative"/>.</param>
public sealed record ProgramTools(bool HasSdk, bool HasNative, string Native);

/// <summary>The programs with a version of a profile in them (app design, "One exe per profile version").</summary>
public interface IVersionPrograms
{
	/// <summary>How many stay for each profile. Setting it deletes those beyond.</summary>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	int Keep { get; set; }

	/// <summary>The newest version first.</summary>
	ImmutableArray<VersionProgram> Of(string profileId);

	/// <summary>One is being built for this profile, or waits for that.</summary>
	bool IsMaking(string profileId);

	Task<ProgramTools> ToolsAsync(CancellationToken cancellation);

	/// <summary>Makes one because the user wants it, or finds it. Such a one stays as long as its version.</summary>
	/// <exception cref="ProfileException">There is no such version, or it can't be built.</exception>
	Task<VersionProgram> MakeAsync(string profileId, string version, CancellationToken cancellation);

	/// <exception cref="ProfileException">It is in use or gone.</exception>
	void Remove(string profileId, string key);

	/// <summary>Shows the program in the file manager.</summary>
	/// <exception cref="ProfileException">It is gone, or there is no file manager.</exception>
	void Show(string profileId, string key);

	/// <summary>The programs of this profile are others now. Raised on any thread.</summary>
	event Action<string>? Changed;
}

// The page names a program by its profile and its key, never by a path.
public sealed partial class EditorSession
{
	private bool _WatchesVersionPrograms;

	private string? VersionPrograms(string type, JsonElement root, long? id)
	{
		if (!type.StartsWith("versionPrograms.", StringComparison.Ordinal))
		{
			return null;
		}

		if (Services.VersionPrograms is not { } programs)
		{
			return Error(id, "versionPrograms.unavailable", "Programs of versions can’t be made from here.");
		}

		return type switch
		{
			"versionPrograms.list" => ListPrograms(programs, root, id),
			"versionPrograms.make" => MakeProgram(programs, root, id),
			"versionPrograms.delete" => DeleteProgram(programs, root, id),
			"versionPrograms.show" => ShowProgram(programs, root, id),
			"versionPrograms.keep" => KeepPrograms(programs, root, id),
			_ => null,
		};
	}

	/// <summary>Of one <c>profile</c>, or of all. From then on, the page hears of changes with <c>versionPrograms.changed</c>.</summary>
	private string ListPrograms(IVersionPrograms programs, JsonElement root, long? id)
	{
		string[] profileIds = Text(root, "profile") is not null ? [KnownProfile(root)] : [..store.List().Select(static profile => profile.Id).Distinct(ProfileIds.Comparer)];
		if (!_WatchesVersionPrograms && Push is not null)
		{
			_WatchesVersionPrograms = true;
			programs.Changed += PushVersionPrograms;
			OnClose(() => programs.Changed -= PushVersionPrograms);
		}

		// Looking for the tools starts a program.
		return Later(id, async cancellation =>
		{
			var tools = await programs.ToolsAsync(cancellation).ConfigureAwait(false);
			return Reply(id, json =>
			{
				json.WriteNumber("keep", programs.Keep);
				json.WriteBoolean("sdk", tools.HasSdk);
				json.WriteBoolean("native", tools.HasNative);
				json.WriteString("nativeTools", tools.Native);
				json.WriteStartArray("profiles");
				foreach (var profileId in profileIds)
				{
					var branches = BranchesOf(profileId);
					json.WriteStartObject();
					json.WriteString("profile", profileId);
					json.WriteBoolean("making", programs.IsMaking(profileId));
					if (AppliedOf(branches) is { } applied)
					{
						json.WriteString("applied", applied);
					}

					json.WriteStartArray("programs");
					foreach (var program in programs.Of(profileId))
					{
						Write(json, program, branches);
					}

					json.WriteEndArray();
					json.WriteEndObject();
				}

				json.WriteEndArray();
			});
		});
	}

	private string MakeProgram(IVersionPrograms programs, JsonElement root, long? id)
	{
		var profileId = KnownProfile(root);
		var branches = BranchesOf(profileId);
		var version = Text(root, "version") ?? AppliedOf(branches) ?? throw Refused("version.none", "Apply this profile once. Then there is a version to make a program of.");
		return Later(id, async cancellation =>
		{
			var program = await programs.MakeAsync(profileId, version, cancellation).ConfigureAwait(false);
			return Reply(id, json =>
			{
				json.WritePropertyName("program");
				Write(json, program, branches);
			});
		});
	}

	private string DeleteProgram(IVersionPrograms programs, JsonElement root, long? id)
	{
		programs.Remove(KnownProfile(root), KeyOf(root));
		return Reply(id, static _ => { });
	}

	private string ShowProgram(IVersionPrograms programs, JsonElement root, long? id)
	{
		programs.Show(KnownProfile(root), KeyOf(root));
		return Reply(id, static _ => { });
	}

	private static string KeepPrograms(IVersionPrograms programs, JsonElement root, long? id)
	{
		if (!root.TryGetProperty("keep", out var given) || given.ValueKind != JsonValueKind.Number || !given.TryGetInt32(out var keep) || keep < 1)
		{
			throw Refused("request.invalid", "At least one program stays.");
		}

		programs.Keep = keep;
		return Reply(id, json => json.WriteNumber("keep", programs.Keep));
	}

	private static string KeyOf(JsonElement root) => Text(root, "program") ?? throw Refused("request.invalid", "This request needs a program.");

	private BranchList BranchesOf(string profileId)
	{
		try
		{
			return store.Branches(profileId);
		}
		catch (ProfileException)
		{
			// Only the names of the versions are missing then.
			return BranchList.Default;
		}
	}

	/// <summary>The version that runs, or would.</summary>
	private static string? AppliedOf(BranchList branches) => branches.Find(branches.Open)?.Applied;

	private static void Write(Utf8JsonWriter json, VersionProgram program, BranchList branches)
	{
		json.WriteStartObject();
		json.WriteString("program", program.Key);
		json.WriteStartArray("versions");
		foreach (var version in program.Versions)
		{
			json.WriteStringValue(version);
		}

		json.WriteEndArray();
		if (program.Versions.Select(version => branches.Versions.GetValueOrDefault(version)?.Name).FirstOrDefault(static name => name is not null) is { } named)
		{
			json.WriteString("name", named);
		}

		json.WriteString("builtAt", program.BuiltAt);
		json.WriteBoolean("native", program.IsNative);
		json.WriteBoolean("asked", program.IsAsked);
		json.WriteBoolean("running", program.IsRunning);
		json.WriteBoolean("broken", program.IsBroken);
		if (program.WorkedAt is { } workedAt)
		{
			json.WriteString("workedAt", workedAt);
		}

		json.WriteNumber("size", program.Size);
		json.WriteString("path", program.Path);
		json.WriteEndObject();
	}

	private void PushVersionPrograms(string profileId) => Push!(Message("versionPrograms.changed", null, json => json.WriteString("profile", profileId)));
}
