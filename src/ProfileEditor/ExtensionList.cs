using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A version of a package that is on this PC.</summary>
public sealed record ExtensionVersion
{
	public required string Version { get; init; }
	public DateTimeOffset At { get; init; }

	/// <summary>Packed by itself after a build. The others are releases.</summary>
	public bool IsDebug { get; init; }
}

/// <summary>A newer version of a package than the one in use.</summary>
/// <param name="Version">The version.</param>
/// <param name="IsRemote">It is on nuget.org. Otherwise it is a file on this PC.</param>
public sealed record ExtensionUpdate(string Version, bool IsRemote)
{
	/// <summary>As <see cref="Extension.By"/>. Empty if nobody says it.</summary>
	public string By { get; init; } = string.Empty;

	/// <summary>See <see cref="FoundPackage.IsOurs"/>.</summary>
	public bool IsOurs { get; init; }

	/// <summary>What is new in it, in several lines. Its maker has written them. Empty if there are none.</summary>
	public string Notes { get; init; } = string.Empty;

	/// <summary>It can't be used with this SharpSticks.</summary>
	public bool IsTooNew { get; init; }
}

/// <summary>A package in the list of the profile, or in that of all profiles.</summary>
public sealed record Extension
{
	public required string Id { get; init; }
	public bool IsGlobal { get; init; }

	/// <summary>It goes with the newest build of its code.</summary>
	public bool Follows { get; init; }

	/// <summary>The version is from a kept state of the profile that the user went back to, until the next reload.</summary>
	public bool IsRestored { get; init; }

	/// <summary>The one in use. Null before the first build that worked.</summary>
	public string? Version { get; init; }

	public string? Newest { get; init; }

	/// <summary>Its code is on this PC.</summary>
	public bool HasSource { get; init; }

	/// <summary>It is in no local folder, so it comes from nuget.org.</summary>
	public bool IsRemote { get; init; }

	/// <summary>Its version was packed after a change of the code, and only the PC that did that has it: nuget.org never does.</summary>
	public bool IsDebug { get; init; }

	/// <summary>It may not run on this PC yet.</summary>
	public bool NeedsPermission { get; init; }

	public CustomBuildStatus Status { get; init; }
	public ImmutableArray<CustomBuildError> Errors { get; init; } = [];

	/// <summary>The script that it was packed from on this PC.</summary>
	public ExtensionScript? Script { get; init; }

	/// <summary>Who has made it, as far as somebody says so: the account on nuget.org, or for a file the authors named in it.</summary>
	public string? By { get; init; }

	/// <summary>What it says about itself.</summary>
	public string? About { get; init; }

	/// <summary>A newer version, in a folder on this PC or on nuget.org. Null if none is known.</summary>
	public ExtensionUpdate? Update { get; init; }

	/// <summary>The versions that need a newer SharpSticks, as far as that is known.</summary>
	public ImmutableArray<string> TooNew { get; init; } = [];

	/// <summary>The version of <see cref="Update"/>, if the user can go over to it.</summary>
	public string? Available => Update is { IsTooNew: false } update ? update.Version : null;

	/// <summary>The versions on nuget.org, once it was asked. The newest first. With previews only if one is in use.</summary>
	public ImmutableArray<string> Online { get; init; } = [];

	/// <summary>What a release would be called. Null without its code.</summary>
	public string? ReleaseVersion { get; init; }

	/// <summary>The newest first.</summary>
	public ImmutableArray<ExtensionVersion> Versions { get; init; } = [];

	/// <summary>Its types, also if none of its code was ever loaded here.</summary>
	public ImmutableArray<CustomSchema> Offers { get; init; } = [];

	/// <summary>It only reads files of other programs, which no profile needs it for.</summary>
	public bool OnlyImports => !Offers.IsDefaultOrEmpty && Offers.All(static type => type.Category == CustomCategories.Importer);

	/// <summary>Why <see cref="Offers"/> is empty. Null if that is simply all of them.</summary>
	public string? OffersText { get; init; }

	/// <summary>A name for people. Empty if it has only its id. Only for one that isn't in use.</summary>
	public string Title { get; init; } = string.Empty;

	/// <summary>What it says it is for. Only for one that isn't in use.</summary>
	public PackageFit Fit { get; init; } = PackageFit.Nothing;

	/// <summary>It needs a newer SharpSticks. Only for one that isn't in use.</summary>
	public bool IsTooNew { get; init; }

	/// <summary>It is only on this PC: neither this profile nor all profiles have it.</summary>
	public bool IsOther { get; init; }

	/// <summary>
	/// Why there is no such package, neither here nor on nuget.org, as in a profile that somebody else has made. Null if there
	/// is one, or if its own code is here, which has versions to choose from.
	/// </summary>
	public CustomBuildError? Missing => HasSource ? null : Errors.FirstOrDefault(static error => error.Code == CustomBuildError.MissingCode);

	/// <summary>A reload would change something.</summary>
	public bool HasNewer => Follows && Newest is not null && Newest != Version;

	public string VersionText => IsOther ? Newest ?? "nothing built yet" : (IsRestored, Follows, Version) switch
	{
		(true, _, { } version) => $"{version}, from the version you went back to",
		(_, _, null) => "nothing built yet",
		(_, true, { } version) => $"follows newest ({version})",
		(_, _, { } version) => $"pinned {version}",
	};

	public string ScopeText => IsOther ? OnlyImports ? "importing files" : "not used here" : IsGlobal ? "all profiles" : "this profile";
	/// <summary>Empty for one that is missing: it is nowhere.</summary>
	public string OriginText => Missing is not null ? string.Empty : HasSource ? "code on this PC" : Script is not null ? "script" : IsRemote ? "nuget.org" : "file";

	/// <summary>With who made it.</summary>
	public string OriginDetails => Script is { } script ? script.IsCopy ? $"{OriginText}, copied from {script.Name}" : $"script {script.Name}" : By is { Length: > 0 } by ? $"{OriginText}, made by {by}" : OriginText;

	public string StateText => NeedsPermission ? IsOther ? "you are asked before it runs" : "not allowed yet"
		: Status == CustomBuildStatus.Building ? "building…"
		: Status == CustomBuildStatus.Failed ? Errors.Length == 1 ? "1 error" : $"{Errors.Length} errors"
		: HasNewer ? $"{Newest} is built"
		: Available is not null ? $"{Available} available"
		: Update is { } update ? $"{update.Version} needs a newer SharpSticks"
		: Script is { State: ScriptState.Changed } ? "script changed"
		: string.Empty;

	/// <summary>
	/// <see cref="StateText"/> for the details, which have a button for a newer version: Reload, or Update to it. That
	/// one says it already.
	/// </summary>
	public string StateDetails =>
		(HasNewer || Available is not null) && !NeedsPermission && Status is not (CustomBuildStatus.Building or CustomBuildStatus.Failed) ? string.Empty : StateText;

	/// <summary>The CSS class of <see cref="StateText"/>.</summary>
	public string? StateTone => NeedsPermission && IsOther ? "d" : NeedsPermission || Status == CustomBuildStatus.Failed ? "bad" : (HasNewer || Available is not null || Script is { State: ScriptState.Changed }) && Status != CustomBuildStatus.Building ? "live" : "d";
}

/// <summary>The .cs file that a package was made of.</summary>
public sealed record ExtensionScript(string Path, ScriptState State)
{
	/// <summary>The user has taken the code over, so the script is no longer looked at.</summary>
	public bool IsCopy { get; init; }

	public string Name => Path[(Path.LastIndexOfAny(['\\', '/']) + 1)..];

	/// <summary>mouse-assist.cs gives MouseAssist.</summary>
	public static string IdOf(string file) => string.Concat(file[..^3].Split([..file.Where(static c => !char.IsAsciiLetterOrDigit(c))], StringSplitOptions.RemoveEmptyEntries)
		.Select(static word => char.ToUpperInvariant(word[0]) + word[1..]));
}

/// <summary>An extension on nuget.org.</summary>
public sealed record FoundExtension
{
	public required string Id { get; init; }

	/// <summary>The newest first.</summary>
	public required ImmutableArray<string> Versions { get; init; }

	/// <summary>The account it belongs to.</summary>
	public string By { get; init; } = string.Empty;

	public string About { get; init; } = string.Empty;

	/// <summary>A name for people. Empty if it has only its id.</summary>
	public string Title { get; init; } = string.Empty;

	/// <summary>What it says it is for.</summary>
	public PackageFit Fit { get; init; } = PackageFit.Nothing;

	/// <summary>See <see cref="FoundPackage.IsOurs"/>.</summary>
	public bool IsOurs { get; init; }

	public long Downloads { get; init; }
}

/// <summary>A .nupkg file that the app can find.</summary>
/// <param name="Text">Its path as the user has typed it, or what the app calls one that the page has sent.</param>
/// <param name="IsSent">See <see cref="PackageSender"/>.</param>
public readonly record struct ChosenPackage(string Text, bool IsSent)
{
	/// <summary>What the user calls one that was sent. Only for what is said of it.</summary>
	public string? Name { get; init; }

	public void Write(Utf8JsonWriter json)
	{
		json.WriteString(IsSent ? "sent" : "path", Text);
		if (Name is not null)
		{
			json.WriteString("name", Name);
		}
	}
}

/// <summary>What the app says of a file for a package that is missing.</summary>
/// <param name="Problem">Why it can't be used. Null if it can.</param>
/// <param name="Version">The version in the file.</param>
/// <param name="IsListed">It is the version that is missing.</param>
public sealed record ExtensionFileCheck(string? Problem, string Version, bool IsListed)
{
	/// <summary>The id of the package. Empty with a problem.</summary>
	public string Id { get; init; } = string.Empty;
}

/// <summary>A class that the app adds to the user's code.</summary>
/// <param name="Kind">"modifier", "macroAction", "axisSource", "buttonSource" or "output".</param>
/// <param name="Name">As typed. The app makes the name of a class from it.</param>
public sealed record NewClass(string Kind, string Name);

/// <summary>Code of the user from before it was a package. It needs an id before it is built again.</summary>
/// <param name="SuggestedId">The name of its assembly.</param>
public sealed record OldCode(string Folder, string SuggestedId, bool IsGlobal);

/// <summary>Where a package that can't be removed is used.</summary>
public sealed record ExtensionUse
{
	public required string ProfileId { get; init; }
	public required string Name { get; init; }
	public required string Branch { get; init; }
	public required string BranchName { get; init; }
	public ImmutableArray<string> Paths { get; init; } = [];
}

/// <summary>
/// The packages with custom types that the shown branch uses, and what the user can do with them. The page never
/// changes them in the profile itself: the app does, and the changed profile comes back as from another window.
/// </summary>
/// <param name="host">The app.</param>
/// <param name="work">The profile and its branch.</param>
/// <param name="flush">Sends the last edits, because the app works on what it has.</param>
public sealed class ExtensionList(HostConnection host, Workspace work, Func<Task> flush)
{
	private int _Loads;

	/// <summary>Null until the app has answered.</summary>
	public ImmutableArray<Extension>? Rows { get; private set; }

	/// <summary>What else is on this PC.</summary>
	public ImmutableArray<Extension> Others { get; private set; } = [];

	public ImmutableArray<OldCode> Old { get; private set; } = [];

	/// <summary>What could be added for the devices and games of the profile.</summary>
	public ExtensionSuggestions Suggestions { get; private set; } = ExtensionSuggestions.None;

	/// <summary>An id that is free.</summary>
	public string Suggested { get; private set; } = string.Empty;

	/// <summary>The app can't change packages, for example without its folder for code.</summary>
	public bool IsUnavailable { get; private set; }

	/// <summary>What the app is doing now, such as "Packing a release…". Null if nothing.</summary>
	public string? Doing { get; private set; }

	/// <summary>Why the last thing wasn't done, and for which package.</summary>
	public (string Id, string Text)? Failure { get; private set; }

	/// <summary>What stood in the way of removing the package of <see cref="Failure"/>.</summary>
	public ImmutableArray<ExtensionUse> StillUsed { get; private set; } = [];

	public event Action? Changed;

	/// <summary>Also one that isn't used here.</summary>
	public Extension? Find(string? id) => Rows.OrEmpty().Concat(Others).FirstOrDefault(row => ProfileIds.Comparer.Equals(row.Id, id));

	/// <summary>A type of a package, also if its code isn't loaded.</summary>
	public CustomSchema? FindType(string type, string? package) => Find(package)?.Offers.FirstOrDefault(offer => offer.Type == type);

	public async Task LoadAsync()
	{
		var load = ++_Loads;
		try
		{
			var reply = await host.AskAsync("extensions.list", WriteBranch);
			if (load != _Loads)
			{
				return;
			}

			Rows = [..reply.GetProperty("extensions").EnumerateArray().Select(ReadRow)];
			Others = [..reply.GetProperty("available").EnumerateArray().Select(ReadOther)];
			Old =
			[
				..reply.GetProperty("migrate").EnumerateArray().Select(static entry =>
					new OldCode(entry.GetProperty("folder").GetString()!, entry.GetProperty("package").GetString()!, entry.GetProperty("scope").GetString() == "global")),
			];
			Suggestions = ExtensionSuggestions.Read(reply, Others, Rows.Value);
			Suggested = reply.GetProperty("suggested").GetString()!;
			IsUnavailable = false;
		}
		catch (HostException exception)
		{
			if (load != _Loads || exception.Code == "connection.closed")
			{
				return;
			}

			IsUnavailable = true;
			Rows ??= [];
		}
		catch (Exception exception) when (IsClosed(exception))
		{
			return;
		}

		Changed?.Invoke();
	}

	private static Extension ReadRow(JsonElement row)
	{
		var state = row.GetProperty("state").GetString();
		var origin = row.GetProperty("origin").GetString();
		return new()
		{
			Id = row.GetProperty("package").GetString()!,
			IsGlobal = row.GetProperty("scope").GetString() == "global",
			Follows = row.GetProperty("follow").GetBoolean(),
			IsRestored = row.TryGetProperty("restored", out var restored) && restored.GetBoolean(),
			Version = CustomCode.Text(row, "version"),
			Newest = CustomCode.Text(row, "newest"),
			HasSource = origin == "source",
			IsRemote = origin == "nuget",
			IsDebug = row.GetProperty("debug").GetBoolean(),
			NeedsPermission = state == "agree",
			Status = state switch
			{
				"building" => CustomBuildStatus.Building,
				"failed" => CustomBuildStatus.Failed,
				"ok" => CustomBuildStatus.Ok,
				_ => CustomBuildStatus.None,
			},
			Errors = CustomCode.ReadErrors(row),
			By = CustomCode.Text(row, "by"),
			About = CustomCode.Text(row, "about"),
			Update = row.TryGetProperty("update", out var update) ? new(update.GetProperty("version").GetString()!, update.GetProperty("origin").GetString() == "nuget")
			{
				By = update.GetProperty("by").GetString()!, IsOurs = update.TryGetProperty("ours", out var ours) && ours.GetBoolean(), Notes = update.GetProperty("notes").GetString()!, IsTooNew = update.GetProperty("tooNew").GetBoolean(),
			} : null,
			Online = [..row.GetProperty("online").EnumerateArray().Select(static version => version.GetString()!)],
			TooNew = [..row.GetProperty("tooNew").EnumerateArray().Select(static version => version.GetString()!)],
			Script = ReadScript(row),
			ReleaseVersion = CustomCode.Text(row, "projectVersion"),
			Versions = ReadVersions(row),
			Offers = ReadOffers(row),
			OffersText = ReadOffersText(row),
		};
	}

	private static Extension ReadOther(JsonElement row)
	{
		var versions = ReadVersions(row);
		return new()
		{
			Id = row.GetProperty("package").GetString()!,
			IsOther = true,
			Newest = versions is [var newest, ..] ? newest.Version : null,
			HasSource = row.GetProperty("origin").GetString() == "source",
			By = CustomCode.Text(row, "by"),
			About = CustomCode.Text(row, "about"),
			Script = ReadScript(row),
			NeedsPermission = !row.GetProperty("allowed").GetBoolean(),
			Title = CustomCode.Text(row, "title") ?? string.Empty,
			Fit = ReadFit(row),
			IsTooNew = row.TryGetProperty("tooNew", out var tooNew) && tooNew.GetBoolean(),
			Versions = versions,
			Offers = ReadOffers(row),
			OffersText = ReadOffersText(row),
		};
	}

	private static ExtensionScript? ReadScript(JsonElement row) => !row.TryGetProperty("script", out var script) ? null
		: new(script.GetProperty("path").GetString()!, script.GetProperty("state").GetString() switch
		{
			"changed" => ScriptState.Changed,
			"missing" => ScriptState.Missing,
			_ => ScriptState.Same,
		}) { IsCopy = script.TryGetProperty("copy", out _) };

	private static ImmutableArray<CustomSchema> ReadOffers(JsonElement row) => [..row.GetProperty("offers").EnumerateArray().Select(CustomSchema.Read)];

	private static string? ReadOffersText(JsonElement row) => CustomCode.Text(row, "offersState") switch
	{
		"notBuilt" => "What it adds is known after its first build that works.",
		"unknown" => "The package doesn’t say what it adds.",
		_ => null,
	};

	private static ImmutableArray<ExtensionVersion> ReadVersions(JsonElement row) =>
	[
		..row.GetProperty("versions").EnumerateArray().Select(static version => new ExtensionVersion
		{
			Version = version.GetProperty("version").GetString()!, At = version.GetProperty("at").GetDateTimeOffset(), IsDebug = version.GetProperty("kind").GetString() == "debug",
		}),
	];

	// ---- nuget.org -------------------------------------------------------------------------------


	/// <summary>The extensions on nuget.org that fit the text.</summary>
	/// <exception cref="HostException">nuget.org can't be reached.</exception>
	public async Task<ImmutableArray<FoundExtension>> SearchAsync(string text) => ReadFound((await host.AskAsync("extensions.search", json => json.WriteString("text", text))).GetProperty("found"));

	/// <summary>One package on nuget.org. Null if there is none.</summary>
	/// <exception cref="HostException">nuget.org can't be reached.</exception>
	public async Task<FoundExtension?> FindOnlineAsync(string id) =>
		ReadFound((await host.AskAsync("extensions.search", json => json.WriteString("package", id))).GetProperty("found")) is [var found, ..] ? found : null;

	/// <summary>Asks nuget.org for a newer version. The list says then what there is.</summary>
	public async Task LookForUpdateAsync(Extension row)
	{
		if (await AskAsync(row.Id, "Asking nuget.org…", "extensions.look") is not { } reply)
		{
			return;
		}

		if (!reply.GetProperty("isThere").GetBoolean())
		{
			work.Say($"There is no {row.Id} on nuget.org.", NoticeKind.Bad);
		}
		else if (CustomCode.Text(reply, "newer") is null)
		{
			work.Say($"{row.Id} {row.Version} is the newest {(row.Version is { } version && PackageLook.IsPreview(version) ? "version" : "release")}.");
		}
	}

	/// <summary>Goes over to the version that the user has just allowed. It isn't built then, see <see cref="CustomCode.UpdateAsync"/>.</summary>
	/// <returns>Whether that worked.</returns>
	internal async Task<bool> UpdateAsync(Extension row, ExtensionUpdate update) => await AskAsync(row.Id, "Updating…", "extensions.update", json =>
	{
		WriteVersion(json, update.Version);
		json.WriteString("origin", update.IsRemote ? "nuget" : "file");
	}) is not null;

	/// <summary>Whether this page is the first to tell the user that there is this version.</summary>
	public async Task<bool> TellAsync(Extension row) => (await host.AskAsync("extensions.tell", json =>
	{
		json.WriteString("package", row.Id);
		json.WriteString("version", row.Available);
	})).GetProperty("first").GetBoolean();

	/// <summary>The same for an extension that fits a device. Its version doesn't matter: it is said once.</summary>
	internal async Task<bool> TellSuggestedAsync(string id) => (await host.AskAsync("extensions.tell", json =>
	{
		json.WriteString("package", id);
		json.WriteString("version", "suggested");
	})).GetProperty("first").GetBoolean();

	/// <summary>The app never suggests this one again on this PC.</summary>
	internal async Task DontSuggestAsync(string id)
	{
		if (await DoAsync(id, "Changing…", "extensions.dontSuggest"))
		{
			work.Say($"{id} isn’t suggested any more. You find it in the settings under “Not suggested”.", new NoticeAction("Undo", "Suggest it again where it fits.", () => SuggestAgainAsync(id)) { Name = $"Suggest {id} again", Closes = true });
		}
		else if (Failure is { } failure)
		{
			work.Say(failure.Text, NoticeKind.Bad);
		}
	}

	private async Task SuggestAgainAsync(string id)
	{
		if (!await DoAsync(id, "Changing…", "settings.suggestAgain") && Failure is { } failure)
		{
			work.Say(failure.Text, NoticeKind.Bad);
		}
	}

	private static PackageFit ReadFit(JsonElement row) => row.TryGetProperty("tags", out var tags) ? PackageFit.Of([..tags.EnumerateArray().Select(static tag => tag.GetString()!)]) : PackageFit.Nothing;

	internal static ImmutableArray<FoundExtension> ReadFound(JsonElement all) =>
	[
		..all.EnumerateArray().Select(static found => new FoundExtension
		{
			Id = found.GetProperty("package").GetString()!, By = CustomCode.Text(found, "by") ?? string.Empty, About = CustomCode.Text(found, "about") ?? string.Empty,
			Versions = [..found.GetProperty("versions").EnumerateArray().Select(static version => version.GetString()!)],
			Title = CustomCode.Text(found, "title") ?? string.Empty, Fit = ReadFit(found),
			IsOurs = found.TryGetProperty("ours", out var ours) && ours.GetBoolean(), Downloads = found.TryGetProperty("downloads", out var downloads) ? downloads.GetInt64() : 0,
		}),
	];

	// ---- Changes ---------------------------------------------------------------------------------

	/// <summary>Creates the code of a new extension, and opens it.</summary>
	/// <param name="program">Null to open it later.</param>
	/// <param name="added">A class to start with, beside the examples.</param>
	/// <returns>Whether that worked.</returns>
	public async Task<bool> CreateAsync(string id, bool isGlobal, CodeProgram? program, NewClass? added = null)
	{
		var isDone = await DoAsync(id, "Creating the code…", "extensions.create", json =>
		{
			WriteScope(json, isGlobal);
			WriteProgram(json, program);
			WriteClass(json, added);
		});
		if (isDone)
		{
			work.Say((program, added) switch
			{
				(null, null) => $"{id} is created.",
				(null, _) => $"{id} is created, with {added.Name} and a test for it.",
				(_, null) => $"{id} opens in {program.Name}. Its README shows how to add a class.",
				_ => $"{id} opens in {program.Name}, with {added.Name} and a test for it.",
			});
		}

		return isDone;
	}

	/// <summary>Adds a class with a test to code that is there.</summary>
	/// <param name="id">The package.</param>
	/// <param name="added">The class.</param>
	/// <param name="program">Null to open it later.</param>
	public async Task<bool> AddClassAsync(string id, NewClass added, CodeProgram? program)
	{
		var isDone = await DoAsync(id, "Adding the class…", "extensions.addClass", json =>
		{
			WriteProgram(json, program);
			WriteClass(json, added);
		});
		if (isDone)
		{
			work.Say(program is null ? $"{id} has {added.Name} now, and a test for it." : $"{added.Name} opens in {program.Name}. {id} has a test for it too.");
		}

		return isDone;
	}

	/// <summary>Why no class can have this name. Null if it can.</summary>
	/// <param name="id">The package it goes into. Null for one that is still to be created.</param>
	/// <param name="added">What it could be, each with the same name.</param>
	public async Task<string?> CheckClassAsync(string? id, params IEnumerable<NewClass> added)
	{
		foreach (var one in added)
		{
			var reply = await host.AskAsync("extensions.check", json =>
			{
				WriteClass(json, one);
				if (id is not null)
				{
					json.WriteString("in", id);
				}
			});
			if (CustomCode.Text(reply, "classProblem") is { } problem)
			{
				return problem;
			}
		}

		return null;
	}

	private static void WriteProgram(Utf8JsonWriter json, CodeProgram? program)
	{
		if (program is not null)
		{
			json.WriteString("with", program.Id);
		}
	}

	private static void WriteClass(Utf8JsonWriter json, NewClass? added)
	{
		if (added is not null)
		{
			json.WriteString("kind", added.Kind);
			json.WriteString("class", added.Name);
		}
	}

	/// <summary>Adds a package that is on this PC. Without a version it follows its code, or is the newest one here.</summary>
	public Task<bool> AddAsync(string id, bool isGlobal, string? version = null) => DoAsync(id, "Adding…", "extensions.add", json =>
	{
		WriteScope(json, isGlobal);
		WriteVersion(json, version);
	});

	/// <summary>Adds the package to another profile, on the branch that runs there.</summary>
	public async Task<bool> AddToAsync(Extension row, StoredProfile profile)
	{
		var isDone = await DoAsync(row.Id, "Adding…", "extensions.add", json =>
		{
			json.WriteString("scope", "profile");
			WriteVersion(json, row.Follows ? null : row.Version);
		}, (profile.Id, profile.Open));
		if (isDone)
		{
			work.Say($"“{profile.Name}” has {row.Id} now.");
		}

		return isDone;
	}

	/// <returns>Its id, which only the app can read. Null if it wasn't added.</returns>
	public async Task<string?> AddFileAsync(ChosenPackage file, bool isGlobal)
	{
		var reply = await AskAsync(string.Empty, "Adding…", "extensions.addFile", json =>
		{
			file.Write(json);
			WriteScope(json, isGlobal);
		});
		return reply?.GetProperty("package").GetString();
	}

	/// <summary>Asks which package a file is. Nothing is taken yet.</summary>
	/// <param name="row">The package that is missing. Null for any package.</param>
	public async Task<ExtensionFileCheck> CheckFileAsync(Extension? row, ChosenPackage file)
	{
		var reply = await host.AskAsync("extensions.checkFile", json =>
		{
			WriteBranch(json);
			if (row is not null)
			{
				json.WriteString("package", row.Id);
			}

			file.Write(json);
		});
		return CustomCode.Text(reply, "problem") is { } problem ? new(problem, string.Empty, false)
			: new(null, reply.GetProperty("version").GetString()!, reply.GetProperty("isListed").GetBoolean()) { Id = reply.GetProperty("package").GetString()! };
	}

	/// <summary>Takes a file for a package that is missing. The list names the version of the file then.</summary>
	/// <param name="row">The package that is missing.</param>
	/// <param name="version">The version that <see cref="CheckFileAsync"/> has found in it.</param>
	public Task<bool> TakeFileAsync(Extension row, ChosenPackage file, string version) => DoAsync(row.Id, "Adding…", "extensions.addFile", json =>
	{
		file.Write(json);
		WriteVersion(json, version);
	});

	public Task<bool> SetScopeAsync(Extension row, bool isGlobal) => DoAsync(row.Id, "Changing…", "extensions.scope", json => WriteScope(json, isGlobal));

	/// <param name="isOnlyHere">Only this branch of a package that all profiles have.</param>
	public Task<bool> PinAsync(Extension row, string version, bool isOnlyHere = false) => DoAsync(row.Id, "Pinning…", "extensions.pin", json =>
	{
		WriteVersion(json, version);
		if (isOnlyHere)
		{
			json.WriteString("scope", "profile");
		}
	});

	public Task<bool> FollowAsync(Extension row) => DoAsync(row.Id, "Changing…", "extensions.follow");

	public Task<bool> RemoveAsync(Extension row) => DoAsync(row.Id, "Removing…", "extensions.remove", json => WriteScope(json, row.IsGlobal));

	public async Task PackAsync(Extension row)
	{
		if (await AskAsync(row.Id, "Packing a release…", "extensions.pack") is { } reply)
		{
			ImmutableArray<string> missing = reply.TryGetProperty("missingTags", out var tags) ? [..tags.EnumerateArray().Select(static tag => tag.GetString()!)] : [];
			var packed = $"{row.Id} {row.ReleaseVersion} is packed. Choose it under “Version” to use it.";
			if (missing.IsEmpty)
			{
				work.Say(packed);
			}
			else
			{
				// It stays until it is read: a package keeps its tags, so this is only good for the next version.
				work.Say($"{packed} Nobody will find it by its device yet: add {string.Join(" and ", missing)} to PackageTags in its project.", NoticeKind.Bad);
			}
		}
	}

	/// <summary>Gives old code an id. That builds it, so it can take a while.</summary>
	public Task<bool> MigrateAsync(OldCode old, string id) => DoAsync(id, "Building your code…", "extensions.migrate", json => json.WriteString("folder", old.Folder));

	/// <summary>Why no new extension can have this id. Null if it can.</summary>
	/// <param name="id">The id.</param>
	/// <param name="script">The path of the script that it is made of. Then its own id is free too.</param>
	public async Task<string?> CheckAsync(string id, string? script = null)
	{
		var reply = await host.AskAsync("extensions.check", json =>
		{
			json.WriteString("package", id);
			if (script is not null)
			{
				json.WriteString("path", script);
			}
		});
		return CustomCode.Text(reply, "problem");
	}

	/// <summary>Makes a package of a script, and adds it.</summary>
	public Task<bool> PackScriptAsync(string id, string path, bool isGlobal) => DoAsync(id, "Packing the script…", "extensions.packScript", json =>
	{
		json.WriteString("path", path);
		WriteScope(json, isGlobal);
	});

	/// <summary>Makes a new version from the script, and goes over to it.</summary>
	public async Task PackAgainAsync(Extension row)
	{
		// The script has a setup too, so its types have code of their own on this PC. The app builds that like any other change of code.
		if (row.HasSource)
		{
			if (await DoAsync(row.Id, "Reading the script…", "extensions.takeScript"))
			{
				work.Say($"{row.Id} has the code of {row.Script?.Name} as it is now.");
			}

			return;
		}

		if (await AskAsync(row.Id, "Packing the script…", "extensions.packScript") is { } reply)
		{
			work.Say($"{row.Id} is {CustomCode.Text(reply, "version")} now.");
		}
	}

	public async Task OpenSourceAsync(Extension row, CodeProgram program)
	{
		if (await DoAsync(row.Id, "Opening…", "custom.open", json => json.WriteString("with", program.Id)))
		{
			work.Say($"{row.Id} opens in {program.Name}.");
		}
	}

	/// <summary>What was refused is about another moment now.</summary>
	public void ForgetFailure()
	{
		if (Failure is not null)
		{
			(Failure, StillUsed) = (null, []);
			Changed?.Invoke();
		}
	}

	/// <param name="id">The package that it is about.</param>
	/// <param name="doing">What the page says until the answer comes.</param>
	/// <param name="type">The request.</param>
	/// <param name="write">Its own fields.</param>
	/// <param name="target">Another profile and its branch than the ones that are shown.</param>
	/// <returns>The answer. Null if that didn't work, and then <see cref="Failure"/> says why.</returns>
	private async Task<JsonElement?> AskAsync(string id, string doing, string type, Action<Utf8JsonWriter>? write = null, (string ProfileId, string Branch)? target = null)
	{
		if (Doing is not null)
		{
			return null;
		}

		(Doing, Failure, StillUsed) = (doing, null, []);
		Changed?.Invoke();
		try
		{
			await flush();
			return await host.AskAsync(type, json =>
			{
				if (target is var (profileId, branch))
				{
					json.WriteString("profile", profileId);
					json.WriteString("branch", branch);
				}
				else
				{
					WriteBranch(json);
				}

				if (id.Length > 0)
				{
					json.WriteString("package", id);
				}

				write?.Invoke(json);
			});
		}
		catch (HostException exception)
		{
			Failure = (id, exception.Code == CustomBuildReport.FailedCode ? $"The code doesn’t build. {exception.Message}" : exception.Message);
			StillUsed = exception.Details is { } details && details.TryGetProperty("uses", out var uses)
				? [..uses.EnumerateArray().Select(ReadUse)]
				: [];
			return null;
		}
		catch (Exception exception) when (IsClosed(exception))
		{
			return null;
		}
		finally
		{
			Doing = null;
			Changed?.Invoke();
		}
	}

	private async Task<bool> DoAsync(string id, string doing, string type, Action<Utf8JsonWriter>? write = null, (string ProfileId, string Branch)? target = null) =>
		await AskAsync(id, doing, type, write, target) is not null;

	private static ExtensionUse ReadUse(JsonElement use) => new()
	{
		ProfileId = use.GetProperty("profile").GetString()!,
		Name = use.GetProperty("name").GetString()!,
		Branch = use.GetProperty("branch").GetString()!,
		BranchName = use.GetProperty("branchName").GetString()!,
		Paths = [..use.GetProperty("paths").EnumerateArray().Select(static path => path.GetString()!)],
	};

	private void WriteBranch(Utf8JsonWriter json)
	{
		json.WriteString("profile", work.ProfileId);
		json.WriteString("branch", work.Branch);
	}

	private static void WriteScope(Utf8JsonWriter json, bool isGlobal) => json.WriteString("scope", isGlobal ? "global" : "profile");

	private static void WriteVersion(Utf8JsonWriter json, string? version)
	{
		if (version is not null)
		{
			json.WriteString("version", version);
		}
	}

	// The page says by itself that the connection is gone.
	private static bool IsClosed(Exception exception) => exception is WebSocketException or OperationCanceledException or ObjectDisposedException;
}
