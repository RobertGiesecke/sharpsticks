using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>Reads the setup of a C# script by building it and running its export.</summary>
public interface IScriptImporter
{
	/// <summary>Runs the script's code, so only after the user has agreed to it.</summary>
	/// <param name="update">The version of a <see cref="ScriptUpdate"/> that the user has agreed to: the script is changed to it first. Null changes nothing.</param>
	/// <param name="progress">Called with <see cref="Building"/> or <see cref="Exporting"/> and, if there is one, a line that the step has just printed. On any thread.</param>
	/// <returns>The profile as JSON text.</returns>
	/// <exception cref="OldScriptException">The script doesn't compile with the library of this app, and names another version.</exception>
	/// <exception cref="ProfileException">It didn't work. The message is for the user.</exception>
	Task<string> ExportAsync(string path, string? update, Action<string, string?> progress, CancellationToken cancellation);

	/// <summary>The text of a script. Null if there is none, or it can't be read.</summary>
	string? ReadScript(string path) => null;

	const string Building = "building";
	const string Exporting = "exporting";
}

/// <summary>How a script gets the version of the library that this app has, so that its author can correct it for that one.</summary>
public sealed record ScriptUpdate
{
	public required string Version { get; init; }
	public required ImmutableArray<ScriptLineChange> Lines { get; init; }
}

/// <summary>A line of a script that becomes a comment.</summary>
public sealed record ScriptLineChange
{
	public required string Old { get; init; }

	/// <summary>What is added after it, mostly one line. Null if another line names the same package already.</summary>
	public string? New { get; init; }
}

public sealed class OldScriptException(ProfileProblem problem, ScriptUpdate update) : ProfileException(problem)
{
	public ScriptUpdate Update { get; } = update;
}

// New profiles: created empty, copied, or imported from a file (library design, "Importing in the app").
public sealed partial class EditorSession
{
	/// <summary>In <see cref="ProfileDocument.Ui"/>: the user has read the summary of the import.</summary>
	public const string ImportDoneKey = "importDone";

	/// <summary>Of a profile or a branch.</summary>
	public const int MaxNameLength = 200;

	private readonly Lock _ScriptGate = new();
	private CancellationTokenSource? _Script;

	private string? Profiles(string type, JsonElement root, long? id) => type switch
	{
		"profile.create" => Create(root, id),
		"profile.import" => Import(root, id),
		"profile.script" => ExportScript(root, id),
		"profile.export" => ExportProfile(root, id),
		"profile.showPackage" => ShowPackage(root, id),
		"profile.showFile" => ShowFile(root, id),
		"profile.renew" => RenewProfile(root, id),
		"profile.newId" => GiveNewId(root, id),
		"draft.save" => SaveDraft(root, id),
		"draft.discard" => DiscardDraft(root, id),
		"script.import" => ImportScript(root, id),
		"script.cancel" => CancelScript(id),
		_ => null,
	};

	/// <summary>
	/// <c>copyOf</c> names the profile to copy. <c>document</c> is what the page shows, if that is not
	/// what is stored: a copy with the changes that aren't applied, or a new profile that starts with
	/// the devices of the open one.
	/// </summary>
	private string Create(JsonElement root, long? id)
	{
		if (Text(root, "name")?.Trim() is not { Length: > 0 and <= MaxNameLength } name)
		{
			return Error(id, "request.invalid", $"A profile needs a name of up to {MaxNameLength} characters.");
		}

		ProfileDocument document;
		if (root.TryGetProperty("document", out var element) && element.ValueKind == JsonValueKind.Object)
		{
			document = ProfileJson.Parse(element.GetRawText());
		}
		else if (Text(root, "copyOf") is { } original)
		{
			if (store.Read(original) is not { } text)
			{
				return Error(id, "profile.unknown", $"There is no profile '{original}'.");
			}

			document = ProfileJson.Parse(text);
		}
		else
		{
			document = new()
			{
				FormatVersion = ProfileDocument.CurrentFormatVersion,
				Id = string.Empty,
				Layers = [new() { Id = LayerDto.MainId }],
			};
		}

		return Store(document, name, id, copyOf: Text(root, "copyOf"));
	}

	/// <summary>
	/// Stores the text of an exported file as a new profile. If a profile came from the same setup, it
	/// stores nothing and names that one, until the request says <c>asNew</c>, or <c>update</c> with the id of that profile.
	/// </summary>
	private string Import(JsonElement root, long? id)
	{
		if (Text(root, "text") is not { } text)
		{
			return Error(id, "request.invalid", "profile.import needs the text of the file.");
		}

		// Some editors put a mark at the start of a file, which is not JSON.
		ProfileDocument document;
		try
		{
			document = ProfileJson.Parse(text.TrimStart('\uFEFF'));
		}
		catch (ProfileException exception) when (exception.Problems is [{ Code: "format.json" } or { Code: "format.version", Path: "" }])
		{
			// In plain words. What the reader said is in the problem, for a tooltip.
			var problem = exception.Problems[0];
			return Error(id, problem.Code, problem.Path.Length > 0
				? $"It has something at {problem.Path} that this version doesn’t understand."
				: "It isn’t a profile, or the file is damaged.", exception.Problems);
		}

		var name = string.IsNullOrWhiteSpace(document.Name) ? "Imported profile" : document.Name.Trim();
		if (name.Length > MaxNameLength)
		{
			name = name[..MaxNameLength];
		}

		if (AskWhich(ref document, text, root, id) is { } which)
		{
			return which;
		}

		// Not before it is clear that something is imported.
		var asNew = root.TryGetProperty("asNew", out var asNewElement) && asNewElement.ValueKind == JsonValueKind.True;
		if (Text(root, "update") is null && !asNew && FromSameSetup(document) is { } existing)
		{
			return Reply(id, json =>
			{
				json.WriteStartObject("existing");
				json.WriteString("profile", existing.Id);
				json.WriteString("name", existing.Name);
				json.WriteEndObject();
			});
		}

		if (Text(root, "update") is null && !asNew && root.TryGetProperty("askWhere", out var asks) && asks.ValueKind == JsonValueKind.True)
		{
			return Reply(id, static json => json.WriteBoolean("where", true));
		}

		if (TakeClasses(ref document, text, root, id) is { } question)
		{
			return question;
		}

		if (Text(root, "update") is { } update)
		{
			return UpdateFromScript(document, update, root, id);
		}

		if (document.Ui is { } ui && ui.ContainsKey(ImportDoneKey))
		{
			ui.Remove(ImportDoneKey);
			document = document with { Ui = ui.Count == 0 ? null : ui };
		}

		// What a script is imported again into has to have the script's devices, and the library gets more of them there.
		if (document.Origin?.Script is null && document.DeviceFile is null)
		{
			var joined = WithLibrary(document);
			return Store(joined.Profile, FreeName(name), id, isImport: true, json =>
			{
				json.WriteStartObject("joined");
				json.WriteNumber("following", joined.Following);
				json.WriteNumber("own", joined.Own);
				json.WriteEndObject();
			});
		}

		return Store(document, FreeName(name), id, isImport: true);
	}

	/// <summary>The <c>document</c>, which is what the page shows or an older version, as a C# script. Nothing is stored.</summary>
	private string ExportScript(JsonElement root, long? id)
	{
		if (!root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object)
		{
			return Error(id, "request.invalid", "profile.script needs a document.");
		}

		var profile = LoadedProfile.FromDocument(ProfileJson.Parse(element.GetRawText()), store.ReadDeviceFile) with { DefaultsOfThisPc = DefaultsOfThisPc() };
		var script = ProfileScript.Export(profile, Services.Builds?.Get(profile).Kinds, folderOf: Services.PackageFolder);
		return Reply(id, json =>
		{
			json.WriteString("file", ProfileScript.FileName(profile));
			json.WriteString("text", script.Text);
			json.WriteStartArray("notes");
			foreach (var note in script.Notes)
			{
				json.WriteStringValue(note);
			}

			json.WriteEndArray();
		});
	}

	private StoredProfile? FromSameSetup(ProfileDocument document)
	{
		if (document.Origin?.Script is not { Length: > 0 } script)
		{
			return null;
		}

		foreach (var profile in store.List())
		{
			try
			{
				if (string.Equals(profile.Name, document.Name, StringComparison.OrdinalIgnoreCase)
				    && store.Read(profile.Id) is { } text
				    && string.Equals(ProfileJson.Parse(text).Origin?.Script, script, StringComparison.OrdinalIgnoreCase))
				{
					return profile;
				}
			}
			catch (ProfileException)
			{
				// It became unreadable just now, so it can't be the one.
			}
		}

		return null;
	}

	private string FreeName(string name)
	{
		var taken = store.List().Select(static profile => profile.Name).Concat(store.Unreadable().Select(static file => file.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var free = name;
		for (var number = 2; taken.Contains(free); number++)
		{
			free = $"{name} {number}";
		}

		return free;
	}

	/// <summary><c>file</c> is one of several with the same id. It becomes a profile of its own.</summary>
	private string GiveNewId(JsonElement root, long? id)
	{
		if (Text(root, "file") is not { Length: > 0 } file)
		{
			return Error(id, "request.invalid", "profile.newId needs the name of a file, as profiles.get gives it.");
		}

		lock (Sessions.Gate)
		{
			var profileId = FreeId();
			store.GiveNewId(file, profileId);
			Sessions.NoticeFiles(store);
			TellList(Sessions, store, this, []);
			return Reply(id, json =>
			{
				json.WriteString("profile", profileId);
				WriteProfiles(json);
			});
		}
	}

	private string FreeId()
	{
		var known = store.List().Select(static profile => profile.Id).Concat(store.Unreadable().Select(static file => file.Id)).ToHashSet(ProfileIds.Comparer);
		string profileId;
		do
		{
			profileId = "p-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
		} while (known.Contains(profileId));

		return profileId;
	}

	private string Store(ProfileDocument document, string name, long? id, bool isImport = false, Action<Utf8JsonWriter>? more = null, string? copyOf = null)
	{
		var profileId = FreeId();

		// It may have errors: it can be opened and repaired, but neither applied nor started before that.
		document = document with { Id = profileId, Name = name };
		lock (Sessions.Gate)
		{
			var text = ProfileJson.Write(document) + "\n";
			store.Create(name, text);
			if (isImport)
			{
				KeepFirstImport(profileId, document, text);
			}

			TellList(Sessions, store, this, []);
		}

		if (copyOf is not null)
		{
			CopyConnections(copyOf, profileId);
		}

		return Reply(id, json =>
		{
			json.WriteString("profile", profileId);
			WriteProblems(json, Check(document));
			WriteProfiles(json);
			more?.Invoke(json);
		});
	}

	/// <summary>
	/// Answers at once, because a build takes a while. The result arrives as the event
	/// <c>script.exported</c> with the text, which the page then sends with profile.import, or as
	/// <c>script.failed</c>. That one has an <c>update</c> if the script doesn't compile with the app's library: the
	/// request with its version as <c>update</c> changes the script and imports it.
	/// </summary>
	private string ImportScript(JsonElement root, long? id)
	{
		if (Services.Scripts is not { } scripts || Push is null)
		{
			return Error(id, "script.unavailable", "Scripts can't be imported here.");
		}

		if (Text(root, "path") is not { Length: > 0 } path)
		{
			return Error(id, "request.invalid", "script.import needs the path of a .cs file.");
		}

		var update = Text(root, "update");
		return BeginImport(id, async (progress, stop) =>
		{
			var text = await scripts.ExportAsync(path, update, progress, stop).ConfigureAwait(false);
			Remember(scripts, path, text);
			return text;
		});
	}

	/// <param name="id">Of the request, which is answered at once.</param>
	/// <param name="read">Gives the text of a profile. Gets where to tell a step, one of <see cref="IScriptImporter"/>, and what it prints.</param>
	private string BeginImport(long? id, Func<Action<string, string?>, CancellationToken, Task<string>> read)
	{
		if (Push is not { } push)
		{
			return Error(id, "script.unavailable", "Nothing can be imported here.");
		}

		var stop = new CancellationTokenSource();
		lock (_ScriptGate)
		{
			if (_Script is not null)
			{
				stop.Dispose();
				return Error(id, "script.busy", "Another file is still being imported.");
			}

			_Script = stop;
		}

		OnClose(StopScript);
		_ = Task.Run(() => RunImportAsync(read, push, stop));
		return Reply(id, static _ => { });
	}

	private async Task RunImportAsync(Func<Action<string, string?>, CancellationToken, Task<string>> read, Action<string> push, CancellationTokenSource stop)
	{
		string result;
		try
		{
			var text = await read(
				(step, detail) => push(Message("script.progress", null, json =>
				{
					json.WriteString("step", step);
					if (detail is not null)
					{
						json.WriteString("detail", detail);
					}
				})), stop.Token).ConfigureAwait(false);
			result = Message("script.exported", null, json => json.WriteString("text", text));
		}
		catch (OperationCanceledException)
		{
			result = Failed("script.cancelled", "The import was cancelled.");
		}
		catch (ProfileException exception)
		{
			result = Failed(exception.Problems is [var first, ..] ? first.Code : "script.failed", exception.Reason, (exception as OldScriptException)?.Update);
		}
		// The page waits for an answer, so there has to be one whatever went wrong.
		catch (Exception exception)
		{
			result = Failed("script.failed", exception.Message);
		}

		lock (_ScriptGate)
		{
			_Script = null;
			stop.Dispose();
		}

		push(result);

		static string Failed(string code, string message, ScriptUpdate? possible = null) => Message("script.failed", null, json =>
		{
			json.WriteString("code", code);
			json.WriteString("message", message);
			if (possible is null)
			{
				return;
			}

			json.WriteStartObject("update");
			json.WriteString("version", possible.Version);
			json.WriteStartArray("lines");
			foreach (var line in possible.Lines)
			{
				json.WriteStartObject();
				json.WriteString("old", line.Old);
				json.WriteString("new", line.New);
				json.WriteEndObject();
			}

			json.WriteEndArray();
			json.WriteEndObject();
		});
	}

	private string CancelScript(long? id)
	{
		StopScript();
		return Reply(id, static _ => { });
	}

	private void StopScript()
	{
		lock (_ScriptGate)
		{
			_Script?.Cancel();
		}
	}

	private static string? Text(JsonElement root, string property) =>
		root.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;
}
