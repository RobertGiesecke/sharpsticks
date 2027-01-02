using System.Text.Json;

namespace SharpSticks.Profiles;

// Types from the user's own code and from packages. The app builds them into another program, which takes a
// while the first time, so some answers come late.
public sealed partial class EditorSession
{
	/// <summary>
	/// Sends an answer that took longer. <see cref="Handle"/> has returned an empty text for it then.
	/// Without this, Handle waits instead, as in tests.
	/// </summary>
	public Action<string>? Answer { get; init; }

	/// <summary>Held while a request is handled or a late one is finished, so that they don't mix.</summary>
	private readonly Lock _Handling = new();

	private readonly CancellationTokenSource _Closed = new();
	private bool _IsApplying;
	private bool _WatchesBuilds;

	/// <summary>The profile that the page last asked the types of.</summary>
	private volatile string? _BuildsProfile;

	private sealed record FollowedBranch(string ProfileId, string Branch);

	/// <summary>The branch whose code this session follows. Each branch has its own packages.</summary>
	private volatile FollowedBranch? _Follows;

	private string? Builds(string type, JsonElement root, long? id)
	{
		if (type is not ("kinds.get" or "packages.agree" or "custom.reload" or "preview.get" or "entries.get"))
		{
			return Modifiers(type, root, id);
		}

		if (Services.Builds is not { } builds)
		{
			return Error(id, "custom.unavailable", "Your own code can’t be built from here.");
		}

		if (type == "custom.reload")
		{
			return Reload(builds, root, id);
		}

		if (type == "preview.get")
		{
			return Preview(builds, root, id);
		}

		if (type == "entries.get")
		{
			return Entries(builds, root, id);
		}

		if (type == "packages.agree")
		{
			builds.Agree(Packages(root));
		}

		var profile = NamedProfile(root);
		var branch = BranchOf(root, profile.Document.Id);
		_BuildsProfile = profile.Document.Id;
		_Follows = new(profile.Document.Id, branch);
		builds.Follow(this, profile);
		var state = builds.Get(profile, retry: root.TryGetProperty("retry", out var retry) && retry.ValueKind == JsonValueKind.True);
		SaveMoved(profile.Document.Id, branch, state);
		return Reply(id, json =>
		{
			if (type == "kinds.get")
			{
				json.WriteString("profile", ProfileId(root));
				WriteBuild(json, state);
				json.WritePropertyName("kinds");
				state.Kinds.WriteSchemas(json);
			}
		});
	}

	/// <summary>How something looks that only the user's code can tell.</summary>
	private string Preview(ICustomBuilds builds, JsonElement root, long? id)
	{
		if (!root.TryGetProperty("question", out var asked) || asked.ValueKind != JsonValueKind.Object || asked.Deserialize(ProfileJsonContext.Default.GridQuestion) is not { } question)
		{
			throw Invalid("preview.get needs a question.");
		}

		var profile = NamedProfile(root);
		return Later(id, async cancellation =>
		{
			var answer = await builds.PreviewAsync(profile, question, cancellation).ConfigureAwait(false);
			return Reply(id, json =>
			{
				json.WritePropertyName("answer");
				JsonSerializer.Serialize(json, answer, ProfileJsonContext.Default.GridAnswer);
			});
		});
	}

	/// <summary>What the user's code offers for the devices of a profile.</summary>
	private string Entries(ICustomBuilds builds, JsonElement root, long? id)
	{
		if (!root.TryGetProperty("devices", out var asked) || asked.ValueKind != JsonValueKind.Object
		    || asked.Deserialize(ProfileJsonContext.Default.ImmutableSortedDictionaryStringDeviceDescription) is not { } devices)
		{
			throw Invalid("entries.get needs the devices.");
		}

		var profile = NamedProfile(root);
		return Later(id, async cancellation =>
		{
			var answer = await builds.EntriesAsync(profile, devices, cancellation).ConfigureAwait(false);
			return Reply(id, json =>
			{
				json.WritePropertyName("answer");
				answer.WriteTo(json);
			});
		});
	}

	private static ImmutableArray<PackageDto> Packages(JsonElement root)
	{
		if (!root.TryGetProperty("packages", out var packages) || packages.ValueKind != JsonValueKind.Array)
		{
			throw Invalid("The request needs a list of packages.");
		}

		return
		[
			..packages.EnumerateArray().Select(static package =>
				package.ValueKind == JsonValueKind.Object && Text(package, "id") is { } name && Text(package, "version") is { } version
					? new PackageDto { Id = name, Version = version }
					: throw Invalid("A package needs an id and a version.")),
		];
	}

	private static ProfileException Invalid(string message) =>
		new(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "request.invalid", Path = string.Empty, Message = message });

	/// <summary>
	/// The profile of the request: its <c>document</c> if it has one, else its <c>branch</c> with the edits on it, or the
	/// one that the page shows.
	/// </summary>
	private LoadedProfile NamedProfile(JsonElement root)
	{
		var profileId = KnownProfile(root);
		var document = root.TryGetProperty("document", out var element) && element.ValueKind == JsonValueKind.Object
			? ProfileJson.Parse(element.GetRawText())
			: Current(profileId, BranchOf(root, profileId)).Document;
		return LoadedProfile.FromDocument(document with { Id = profileId }, store.ReadDeviceFile);
	}

	private void WatchBuilds()
	{
		if (_WatchesBuilds || Services.Builds is not { } builds || Push is null)
		{
			return;
		}

		_WatchesBuilds = true;
		builds.Changed += PushBuild;
		builds.Wrote += OnOutput;
		if (builds.Packages is { } packages)
		{
			packages.PackageFilesChanged += PushExtensions;
			OnClose(() => packages.PackageFilesChanged -= PushExtensions);
		}

		if (Services.News is { } news)
		{
			news.Changed += PushExtensions;
			OnClose(() => news.Changed -= PushExtensions);
		}

		if (Services.Catalog is { } catalog)
		{
			catalog.Changed += PushExtensions;
			OnClose(() => catalog.Changed -= PushExtensions);
		}

		OnClose(() =>
		{
			builds.Changed -= PushBuild;
			builds.Wrote -= OnOutput;
			builds.Unfollow(this);
		});
	}

	private void PushBuild(CustomBuildReport report)
	{
		// Another window can show another branch, which has other packages.
		if (report.Follower is null ? _Follows is not null : report.Follower != this)
		{
			return;
		}

		PushState(report.ProfileId, report.State);
		if (_Follows is { } follows && ProfileIds.Comparer.Equals(follows.ProfileId, report.ProfileId))
		{
			SaveMoved(follows.ProfileId, follows.Branch, report.State);
		}
	}

	private void PushState(string profileId, CustomBuildState state) => Push?.Invoke(Message("custom.build", null, json =>
	{
		json.WriteString("profile", profileId);
		WriteBuild(json, state);
	}));

	/// <summary>What the user is asked to let run: with where it comes from, and who says to have made it.</summary>
	private void WritePackagesToAgree(Utf8JsonWriter json, ImmutableArray<PackageDto> packages)
	{
		var local = packages.IsEmpty ? [] : Services.Builds?.Packages?.Local() ?? [];
		json.WriteStartArray("packagesToAgree");
		foreach (var package in packages)
		{
			var isCode = package.Version == CustomBuildState.SourceVersion;
			var isHere = local.Any(known => package.Is(known.Id) && ProfileIds.Comparer.Equals(known.Version, package.Version));
			json.WriteStartObject();
			json.WriteString("id", package.Id);
			json.WriteString("version", package.Version);
			json.WriteString("origin", isCode ? "source" : isHere ? "file" : "nuget");
			json.WriteString("by", isHere ? Services.Builds!.Packages!.AboutOf(package.Id, package.Version)?.By : isCode ? null : _Found.GetValueOrDefault(package.Id)?.Maker);
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	private void WriteBuild(Utf8JsonWriter json, CustomBuildState state)
	{
		json.WriteString("state", Name(state.Status));
		json.WriteString("newer", state.Newer switch
		{
			null => null,
			CustomBuildStatus.Ok => "ready",
			{ } newer => Name(newer),
		});
		json.WriteBoolean("stale", state.IsStale);
		WriteVersion("loaded", state.Loaded);
		WriteVersion("built", state.Built);
		WriteErrors(json, state.Errors);
		WritePackagesToAgree(json, state.PackagesToAgree);
		if (!state.Replaced.IsEmpty)
		{
			WritePackages("replaced", state.Replaced);
		}

		void WritePackages(string name, ImmutableArray<PackageDto> packages)
		{
			json.WriteStartArray(name);
			foreach (var package in packages)
			{
				json.WriteStartObject();
				json.WriteString("id", package.Id);
				json.WriteString("version", package.Version);
				json.WriteEndObject();
			}

			json.WriteEndArray();
		}

		void WriteVersion(string name, CustomBuildVersion? version)
		{
			if (version is null)
			{
				json.WriteNull(name);
				return;
			}

			json.WriteStartObject(name);
			json.WriteString("id", version.Id);
			WritePackages("packages", version.Packages);
			json.WriteString("builtAt", version.BuiltAt);
			if (version.LoadedAt is { } loadedAt)
			{
				json.WriteString("loadedAt", loadedAt);
			}

			json.WriteEndObject();
		}
	}

	private static void WriteErrors(Utf8JsonWriter json, ImmutableArray<CustomBuildError> errors)
	{
		json.WriteStartArray("errors");
		foreach (var error in errors)
		{
			json.WriteStartObject();
			json.WriteString("file", error.File);
			WriteNumber("line", error.Line);
			WriteNumber("column", error.Column);
			json.WriteString("code", error.Code);
			json.WriteString("message", error.Message);
			json.WriteEndObject();
		}

		json.WriteEndArray();

		void WriteNumber(string name, int? number)
		{
			if (number is { } value)
			{
				json.WriteNumber(name, value);
			}
			else
			{
				json.WriteNull(name);
			}
		}
	}

	private static string Name(CustomBuildStatus status) => status switch
	{
		CustomBuildStatus.Building => "building",
		CustomBuildStatus.Ok => "ok",
		CustomBuildStatus.Failed => "failed",
		_ => "none",
	};

	// ---- Checking and applying ------------------------------------------------------------------

	/// <summary>The problems of a profile, and how far its custom code is. Null if it has none.</summary>
	private readonly record struct Checked(ImmutableArray<ProfileProblem> Problems, CustomBuildStatus? Custom = null)
	{
		public bool HasErrors => Problems.Any(static problem => problem.Severity == ProblemSeverity.Error);
	}

	/// <summary>Null for a profile that the app's own program can run, which is nearly every one.</summary>
	private LoadedProfile? WithCustomCode(ProfileDocument document)
	{
		if (Services.Builds is null)
		{
			return null;
		}

		try
		{
			var profile = LoadedProfile.FromDocument(document, store.ReadDeviceFile);
			return CustomCodeNeed.UsesCustomTypes(profile) ? profile : null;
		}
		catch (ProfileException)
		{
			// The check that follows says so.
			return null;
		}
	}

	/// <summary>Checks where the custom code is. Its build has to be done.</summary>
	private async Task<Checked> CheckWithCodeAsync(LoadedProfile profile, CancellationToken cancellation)
	{
		try
		{
			return new(await Services.Builds!.ValidateAsync(profile, cancellation).ConfigureAwait(false), CustomBuildStatus.Ok);
		}
		catch (ProfileException exception)
		{
			// The descriptions still tell most of it.
			return new([..Check(profile.Document).Problems, ..exception.Problems], CustomBuildStatus.Failed);
		}
	}

	/// <summary>Applies or starts a profile once its code is built and has accepted the settings.</summary>
	private string AfterBuild(long? id, LoadedProfile profile, Func<Checked, string> finish)
	{
		if (_IsApplying)
		{
			return Error(id, "apply.busy", "This page is still waiting for the build of your own code.");
		}

		_IsApplying = true;
		return Later(id, async cancellation =>
		{
			try
			{
				await Services.Builds!.BuildAsync(profile, cancellation).ConfigureAwait(false);
				var result = await CheckWithCodeAsync(profile, cancellation).ConfigureAwait(false);
				lock (_Handling)
				{
					cancellation.ThrowIfCancellationRequested();
					return finish(result);
				}
			}
			finally
			{
				lock (_Handling)
				{
					_IsApplying = false;
				}
			}
		});
	}

	/// <summary>Answers now if the work is done at once, else through <see cref="Answer"/>.</summary>
	private string Later(long? id, Func<CancellationToken, Task<string>> work)
	{
		// On another thread: this one holds the lock, which the work needs in the end.
		var answer = Task.Run(async () =>
		{
			try
			{
				return await work(_Closed.Token).ConfigureAwait(false);
			}
			catch (ProfileException exception)
			{
				return Failed(id, exception);
			}
			catch (OperationCanceledException)
			{
				return Error(id, "request.cancelled", "The page was closed.");
			}
			// Without an answer, the page would wait forever.
			catch (Exception exception)
			{
				return Error(id, "request.failed", exception.Message);
			}
		});
		if (Answer is null)
		{
			_Late = answer;
			return string.Empty;
		}

		_ = SendAsync();
		return string.Empty;

		async Task SendAsync() => Answer(await answer.ConfigureAwait(false));
	}

	/// <summary>For <see cref="Handle"/>, which waits for it after it has left the lock.</summary>
	private Task<string>? _Late;

	private static string Failed(long? id, ProfileException exception) =>
		Error(id, exception.Problems is [var first, ..] ? first.Code : "profile.invalid", exception.Reason, exception.Problems);
}
