using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>A profile the host knows, for the editor's list.</summary>
public sealed record StoredProfile
{
	public required string Id { get; init; }
	public required string Name { get; init; }

	/// <summary>The file name only, to tell apart two profiles with the same name.</summary>
	public required string File { get; init; }

	public bool IsRunning { get; init; }
}

/// <summary>What one Apply made of a profile. Its name is the moment of that Apply.</summary>
public sealed record StoredVersion
{
	private const string Format = "yyyyMMdd-HHmmss-fff";

	/// <summary>The UTC time as text. Also the name of its file, without the extension.</summary>
	public required string Version { get; init; }

	public required DateTimeOffset SavedAt { get; init; }

	public static string NameFor(DateTimeOffset savedAt) => savedAt.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture);

	/// <summary>Null for every name that <see cref="NameFor"/> can't have made, so also for a path.</summary>
	public static StoredVersion? Parse(string name) =>
		DateTimeOffset.TryParseExact(name, Format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var savedAt)
		&& NameFor(savedAt) == name
			? new() { Version = name, SavedAt = savedAt }
			: null;
}

/// <summary>What the editor may reach of the host's files: profiles by id, never a path.</summary>
public interface IProfileStore
{
	ImmutableArray<StoredProfile> List();

	/// <summary>The text of the profile's file, or null if there is no such profile.</summary>
	string? Read(string profileId);

	/// <summary>A shared device file from the profile folder.</summary>
	/// <exception cref="ProfileException">It can't be read.</exception>
	DeviceFileDocument ReadDeviceFile(string name);

	/// <summary>Counts the changes of one profile, so that two editors don't overwrite each other.</summary>
	int Revision(string profileId);

	/// <summary>
	/// Replaces the profile's file and keeps the new content as a version. The old content is kept
	/// too, if the newest version isn't the same.
	/// </summary>
	/// <returns>The new revision.</returns>
	/// <exception cref="ProfileException">The file can't be written.</exception>
	int Write(string profileId, string json);

	/// <summary>Adds a profile. Its file is named after it, and no other file is touched.</summary>
	/// <param name="name">Free text of the user.</param>
	/// <param name="json">The profile, with an id that no other one has.</param>
	/// <exception cref="ProfileException">The file can't be written.</exception>
	void Create(string name, string json);

	/// <summary>The text that <see cref="WriteDraft"/> kept, or null if there is none.</summary>
	/// <exception cref="ProfileException">It can't be read.</exception>
	string? ReadDraft(string profileId);

	/// <summary>Keeps the changes that aren't applied, in place of the last ones. The profile's file and its versions stay as they are.</summary>
	/// <exception cref="ProfileException">The file can't be written.</exception>
	void WriteDraft(string profileId, string text);

	/// <summary>Does nothing if there is no draft.</summary>
	/// <exception cref="ProfileException">The file can't be deleted.</exception>
	void DeleteDraft(string profileId);

	/// <summary>The kept versions of a profile, in any order. Empty if there are none.</summary>
	/// <exception cref="ProfileException">They can't be read.</exception>
	ImmutableArray<StoredVersion> Versions(string profileId);

	/// <summary>The text of a kept version, or null if there is no such version.</summary>
	/// <exception cref="ProfileException">It can't be read.</exception>
	string? ReadVersion(string profileId, StoredVersion version);
}

/// <summary>Starting and stopping profiles from the editor. The work itself may finish later.</summary>
public interface IProfileControl
{
	/// <summary>Starts the profile again with its new content, if it is the one running.</summary>
	/// <returns>Whether it was running.</returns>
	bool RestartIfRunning(string profileId);

	void Run(string profileId);
	void Stop();
}

/// <summary>
/// One editor connection: takes a request as JSON text and gives the answer. It knows nothing about
/// sockets, so the same code is tested without one.
/// </summary>
/// <remarks>
/// The requests of one feature are in one file each (EditorSession.Telemetry.cs and so on). Such a file
/// answers its own request types and gives null for all others.
/// </remarks>
public sealed partial class EditorSession(IProfileStore store, string token, IProfileControl? control = null) : IDisposable
{
	public const int ProtocolVersion = 1;

	/// <summary>Longer requests are refused before they are read.</summary>
	public const int MaxRequestBytes = 4 * 1024 * 1024;

	private readonly List<Action> _OnClose = [];
	private bool _SaidHello;

	/// <summary>What the host offers beyond the profile files. Without a part, its requests answer with an error.</summary>
	public EditorServices Services { get; init; } = new();

	/// <summary>
	/// Sends an event to the page: a whole message without an id. Called on any thread, also while a
	/// request is handled. Null where nothing listens, as in tests.
	/// </summary>
	public Action<string>? Push { get; init; }

	/// <summary>Runs when the connection ends, for what a request has started.</summary>
	private void OnClose(Action action) => _OnClose.Add(action);

	public void Dispose()
	{
		foreach (var action in _OnClose)
		{
			action();
		}

		_OnClose.Clear();
	}

	/// <summary>Set after a wrong token: the connection has to be closed.</summary>
	public bool IsRefused { get; private set; }

	public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

	public string Handle(string request)
	{
		JsonDocument document;
		try
		{
			document = JsonDocument.Parse(request);
		}
		catch (JsonException exception)
		{
			return Error(null, "request.invalid", exception.Message);
		}

		using (document)
		{
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object
			    || !root.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
			{
				return Error(null, "request.invalid", "A request is an object with a type.");
			}

			long? id = root.TryGetProperty("id", out var idElement) && idElement.TryGetInt64(out var number) ? number : null;
			var type = typeElement.GetString()!;
			if (type == "hello")
			{
				return Hello(root, id);
			}

			if (!_SaidHello)
			{
				IsRefused = true;
				return Error(id, "hello.missing", "The first request has to be hello.");
			}

			try
			{
				return type switch
				{
					"profiles.get" => Reply(id, WriteProfiles),
					"profile.get" => GetProfile(root, id),
					"profile.validate" => Validate(root, id),
					"profile.apply" => Apply(root, id),
					"profile.run" => Run(root, id),
					//TODO: names, branches, merging and automatic versions (library design, section 6c).
					"versions.list" => GetVersions(root, id),
					"versions.get" => GetVersion(root, id),
					_ => Telemetry(type, root, id) ?? Devices(type, root, id) ?? Profiles(type, root, id)
					     ?? Error(id, "request.unknown", $"There is no request '{type}'."),
				};
			}
			catch (ProfileException exception)
			{
				return Error(id, exception.Problems is [var first, ..] ? first.Code : "profile.invalid", exception.Message,
					exception.Problems);
			}
		}
	}

	private string Hello(JsonElement root, long? id)
	{
		var given = root.TryGetProperty("token", out var element) && element.ValueKind == JsonValueKind.String
			? element.GetString()!
			: string.Empty;

		// Compared in constant time: another local program could measure answers.
		if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token)))
		{
			IsRefused = true;
			return Error(id, "hello.token", "The token is wrong. Open the editor from the SharpSticks icon again.");
		}

		if (!root.TryGetProperty("protocol", out var protocol) || !protocol.TryGetInt32(out var version)
		    || version != ProtocolVersion)
		{
			IsRefused = true;
			return Error(id, "hello.protocol",
				$"This page speaks another protocol than SharpSticks ({ProtocolVersion}). Reload the page.");
		}

		_SaidHello = true;
		WatchStatus();
		return Reply(id, json =>
		{
			json.WriteNumber("protocol", ProtocolVersion);
			WriteProfiles(json);
		});
	}

	private void WriteProfiles(Utf8JsonWriter json)
	{
		json.WriteStartArray("profiles");
		foreach (var profile in store.List())
		{
			json.WriteStartObject();
			json.WriteString("profile", profile.Id);
			json.WriteString("name", profile.Name);
			json.WriteString("file", profile.File);
			// The other states of the design (waiting, paused, queued, blocked) come with program triggers.
			json.WriteString("state", profile.IsRunning ? "running" : "stopped");
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	private string GetProfile(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (store.Read(profileId) is not { } text)
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		// Read and written again, so that the page only ever gets what this version understands.
		var document = ProfileJson.Parse(text);
		var revision = store.Revision(profileId);
		RememberGiven(profileId, revision, text);
		return Reply(id, json =>
		{
			json.WriteString("profile", profileId);
			json.WriteNumber("revision", revision);
			json.WritePropertyName("document");
			json.WriteRawValue(ProfileJson.Write(document));
			WriteProblems(json, Check(document));
			WriteDraft(json, profileId, revision, text);
		});
	}

	private string Validate(JsonElement root, long? id)
	{
		if (!root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object)
		{
			return Error(id, "request.invalid", "profile.validate needs a document.");
		}

		ImmutableArray<ProfileProblem> problems;
		try
		{
			problems = Check(ProfileJson.Parse(element.GetRawText()));
		}
		catch (ProfileException exception)
		{
			// An unreadable document is an answer to the question, not a failed request.
			problems = exception.Problems;
		}

		return Reply(id, json => WriteProblems(json, problems));
	}

	private string Apply(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (store.Read(profileId) is null)
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		if (!root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object)
		{
			return Error(id, "request.invalid", "profile.apply needs a document.");
		}

		// Another tab has applied in between. Its changes would be lost without a word.
		if (!root.TryGetProperty("baseRevision", out var baseRevision) || !baseRevision.TryGetInt32(out var based)
		    || based != store.Revision(profileId))
		{
			return Error(id, "revision.stale", "The profile was changed elsewhere since this page loaded it. Reload it first.");
		}

		var document = ProfileJson.Parse(element.GetRawText());
		if (!ProfileIds.Comparer.Equals(document.Id, profileId))
		{
			return Error(id, "profile.id", "The document is another profile than the one named.");
		}

		var problems = Check(document);
		if (problems.Any(static problem => problem.Severity == ProblemSeverity.Error))
		{
			return Error(id, "profile.invalid", "The profile has problems that have to be fixed first.", problems);
		}

		var text = ProfileJson.Write(document) + "\n";
		var revision = store.Write(profileId, text);
		RememberGiven(profileId, revision, text);
		try
		{
			store.DeleteDraft(profileId);
		}
		catch (ProfileException)
		{
			// The profile is applied, which counts. What is left is a draft of an older state, and the page says so.
		}

		//TODO: hand over to the new process without the outputs jumping (library design, section 6).
		var restarted = control?.RestartIfRunning(profileId) ?? false;
		return Reply(id, json =>
		{
			json.WriteString("profile", profileId);
			json.WriteNumber("revision", revision);
			json.WriteBoolean("restarted", restarted);
			WriteProblems(json, problems);
		});
	}

	private string Run(JsonElement root, long? id)
	{
		if (control is null)
		{
			return Error(id, "run.unavailable", "Profiles can only be started from the SharpSticks icon here.");
		}

		var mode = root.TryGetProperty("mode", out var element) ? element.GetString() : null;
		switch (mode)
		{
			case "stop":
				control.Stop();
				break;
			case "manual":
				var profileId = ProfileId(root);
				if (store.Read(profileId) is not { } stored)
				{
					return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
				}

				// An imported profile is stored with its errors. Told here, the page can say so; later, only the tray could.
				var problems = Check(ProfileJson.Parse(stored));
				if (problems.Any(static problem => problem.Severity == ProblemSeverity.Error))
				{
					return Error(id, "profile.invalid", "The profile as it was last applied has problems. Fix them and apply it first.", problems);
				}

				control.Run(profileId);
				break;
			default:
				//TODO: "automatic", once programs can start profiles.
				return Error(id, "request.invalid", "The mode is manual or stop.");
		}

		return Reply(id, static _ => { });
	}

	private string GetVersions(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		if (store.Read(profileId) is null)
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		var versions = store.Versions(profileId);
		return Reply(id, json =>
		{
			json.WriteString("profile", profileId);
			json.WriteStartArray("versions");
			foreach (var version in versions.OrderByDescending(static version => version.SavedAt))
			{
				json.WriteStartObject();
				json.WriteString("version", version.Version);
				json.WriteString("savedAt", version.SavedAt.UtcDateTime);
				json.WriteEndObject();
			}

			json.WriteEndArray();
		});
	}

	private string GetVersion(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);

		// The name becomes part of a path, so nothing but the names the host makes itself gets through.
		if (!root.TryGetProperty("version", out var element) || element.ValueKind != JsonValueKind.String
		    || StoredVersion.Parse(element.GetString()!) is not { } version)
		{
			return Error(id, "request.invalid", "The request needs the name of a version, as versions.list gives it.");
		}

		if (store.Read(profileId) is null)
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		if (store.ReadVersion(profileId, version) is not { } text)
		{
			return Error(id, "version.unknown", $"There is no version '{version.Version}' of this profile.");
		}

		var document = ProfileJson.Parse(text);
		return Reply(id, json =>
		{
			json.WriteString("profile", profileId);
			json.WriteString("version", version.Version);
			json.WritePropertyName("document");
			json.WriteRawValue(ProfileJson.Write(document));
			WriteProblems(json, Check(document));
		});
	}

	private ImmutableArray<ProfileProblem> Check(ProfileDocument document)
	{
		try
		{
			return ProfileValidator.Validate(LoadedProfile.FromDocument(document, store.ReadDeviceFile));
		}
		catch (ProfileException exception)
		{
			return exception.Problems;
		}
	}

	private static string ProfileId(JsonElement root) =>
		root.TryGetProperty("profile", out var element) && element.ValueKind == JsonValueKind.String
			? element.GetString()!
			: throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error,
				Code = "request.invalid",
				Path = "profile",
				Message = "The request needs the id of a profile.",
			});

	private static void WriteProblems(Utf8JsonWriter json, ImmutableArray<ProfileProblem> problems)
	{
		json.WriteStartArray("problems");
		foreach (var problem in problems)
		{
			json.WriteStartObject();
			json.WriteString("severity", problem.Severity == ProblemSeverity.Error ? "error" : "warning");
			json.WriteString("code", problem.Code);
			json.WriteString("path", problem.Path);
			json.WriteString("message", problem.Message);
			json.WriteStartArray("ids");
			foreach (var id in problem.Ids.IsDefault ? [] : problem.Ids)
			{
				json.WriteStringValue(id);
			}

			json.WriteEndArray();
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	private static string Reply(long? id, Action<Utf8JsonWriter> write) => Message("reply", id, write);

	private static string Error(long? id, string code, string message, ImmutableArray<ProfileProblem> problems = default) =>
		Message("error", id, json =>
		{
			json.WriteString("code", code);
			json.WriteString("message", message);
			WriteProblems(json, problems.IsDefault ? [] : problems);
		});

	private static string Message(string type, long? id, Action<Utf8JsonWriter> write)
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			json.WriteString("type", type);
			if (id is { } number)
			{
				json.WriteNumber("id", number);
			}

			write(json);
			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}
}
