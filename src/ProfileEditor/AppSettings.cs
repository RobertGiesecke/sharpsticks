using System.Collections.Immutable;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A program with a version of a profile in it, as the app lists it.</summary>
public sealed record MadeProgram
{
	public required string Key { get; init; }
	public ImmutableArray<string> Versions { get; init; } = [];

	/// <summary>Of the version, if the user has given it one.</summary>
	public string? Name { get; init; }

	public bool IsNative { get; init; }
	public bool IsAsked { get; init; }
	public bool IsRunning { get; init; }
	public bool IsBroken { get; init; }
	public long Size { get; init; }

	/// <summary>"Good one" or "Applied, Today, 14:02", as the list of versions says it.</summary>
	public string Label(DateTime now) =>
		Name ?? (Versions.Select(StoredVersion.Parse).OfType<StoredVersion>().MaxBy(static version => version.SavedAt) is { } newest
			? $"Applied, {TimeText.When(newest.SavedAt.LocalDateTime, now)}"
			: "A version that is gone");

	public static MadeProgram Read(JsonElement program) => new()
	{
		Key = program.GetProperty("program").GetString()!,
		Versions = [..program.GetProperty("versions").EnumerateArray().Select(static version => version.GetString()!)],
		Name = program.TryGetProperty("name", out var name) ? name.GetString() : null,
		IsNative = program.GetProperty("native").GetBoolean(),
		IsAsked = program.GetProperty("asked").GetBoolean(),
		IsRunning = program.GetProperty("running").GetBoolean(),
		IsBroken = program.GetProperty("broken").GetBoolean(),
		Size = program.GetProperty("size").GetInt64(),
	};

	/// <summary>"10.2 MB"</summary>
	public static string SizeText(long bytes) => bytes < 100_000_000
		? string.Create(CultureInfo.InvariantCulture, $"{bytes / 1e6:0.0} MB")
		: bytes < 1_000_000_000 ? string.Create(CultureInfo.InvariantCulture, $"{bytes / 1e6:0} MB")
		: string.Create(CultureInfo.InvariantCulture, $"{bytes / 1e9:0.0} GB");
}

/// <summary>The programs of one profile.</summary>
/// <param name="IsMaking">One is being built.</param>
/// <param name="Applied">The version that runs, or would. Null if nothing was applied yet.</param>
/// <param name="Programs">The newest version first.</param>
public sealed record MadePrograms(bool IsMaking, string? Applied, ImmutableArray<MadeProgram> Programs)
{
	public static MadePrograms None { get; } = new(false, null, []);

	public MadeProgram? Of(string version) => Programs.FirstOrDefault(program => program.Versions.Contains(version));
}

/// <summary>What is set for the app on this PC, and the programs that it has made. The page asks for it when it is first shown.</summary>
/// <param name="ask">Sends a request to the app.</param>
public sealed class AppSettings(Func<string, Action<Utf8JsonWriter>?, Task<JsonElement>> ask)
{
	private readonly Dictionary<string, MadePrograms> _Programs = new(ProfileIds.Comparer);
	private bool _AskedForPrograms;
	private bool _AskedForSettings;

	/// <summary>Raised when code can be opened with another program from now on.</summary>
	public event Action? CodeProgramsChanged;

	/// <summary>Raised when something is known or has changed.</summary>
	public event Action? Changed;

	// ---- Programs ---------------------------------------------------------------------------------

	public bool KnowsPrograms { get; private set; }

	/// <summary>Why there are none here, for example because the editor runs without the app.</summary>
	public string? NoPrograms { get; private set; }

	public int KeptPrograms { get; private set; }
	public bool HasSdk { get; private set; } = true;
	public bool HasNative { get; private set; } = true;

	/// <summary>What has to be installed for native programs.</summary>
	public string NativeTools { get; private set; } = string.Empty;

	public MadePrograms ProgramsOf(string profileId) => _Programs.GetValueOrDefault(profileId) ?? MadePrograms.None;

	public long TotalSize => _Programs.Values.SelectMany(static profile => profile.Programs).Sum(static program => program.Size);
	public int Total => _Programs.Values.Sum(static profile => profile.Programs.Length);

	/// <summary>Asks once. After that, the app tells what has changed.</summary>
	public Task NeedProgramsAsync()
	{
		if (_AskedForPrograms)
		{
			return Task.CompletedTask;
		}

		_AskedForPrograms = true;
		return LoadProgramsAsync(null);
	}

	/// <summary>Asks again, because the tools may have been installed since then, or the connection was lost.</summary>
	public Task ReloadProgramsAsync() => _AskedForPrograms ? LoadProgramsAsync(null) : Task.CompletedTask;

	/// <param name="message">The event versionPrograms.changed.</param>
	public Task OnProgramsChangedAsync(JsonElement message) =>
		_AskedForPrograms ? LoadProgramsAsync(message.GetProperty("profile").GetString()) : Task.CompletedTask;

	private async Task LoadProgramsAsync(string? profileId)
	{
		try
		{
			var reply = await ask("versionPrograms.list", json =>
			{
				if (profileId is not null)
				{
					json.WriteString("profile", profileId);
				}
			});
			if (profileId is null)
			{
				_Programs.Clear();
			}

			(KeptPrograms, HasSdk, HasNative, NativeTools) =
				(reply.GetProperty("keep").GetInt32(), reply.GetProperty("sdk").GetBoolean(), reply.GetProperty("native").GetBoolean(), reply.GetProperty("nativeTools").GetString()!);
			foreach (var profile in reply.GetProperty("profiles").EnumerateArray())
			{
				_Programs[profile.GetProperty("profile").GetString()!] = new(profile.GetProperty("making").GetBoolean(),
					profile.TryGetProperty("applied", out var applied) ? applied.GetString() : null, [..profile.GetProperty("programs").EnumerateArray().Select(MadeProgram.Read)]);
			}

			(KnowsPrograms, NoPrograms) = (true, null);
		}
		catch (HostException exception) when (exception.Code == "profile.unknown")
		{
			// It was deleted while its program was being made.
			_Programs.Remove(profileId!);
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			if (!KnowsPrograms)
			{
				(NoPrograms, _AskedForPrograms) = (exception.Message, false);
			}
		}

		Changed?.Invoke();
	}

	/// <param name="version">Null for the one that was applied last.</param>
	/// <exception cref="HostException">It can't be made.</exception>
	public Task MakeAsync(string profileId, string? version) => ask("versionPrograms.make", json =>
	{
		json.WriteString("profile", profileId);
		if (version is not null)
		{
			json.WriteString("version", version);
		}
	});

	public Task DeleteAsync(string profileId, MadeProgram program) => ask("versionPrograms.delete", json => Name(json, profileId, program));

	public Task ShowAsync(string profileId, MadeProgram program) => ask("versionPrograms.show", json => Name(json, profileId, program));

	private static void Name(Utf8JsonWriter json, string profileId, MadeProgram program)
	{
		json.WriteString("profile", profileId);
		json.WriteString("program", program.Key);
	}

	public async Task KeepProgramsAsync(int count)
	{
		await ask("versionPrograms.keep", json => json.WriteNumber("keep", count));
		await LoadProgramsAsync(null);
	}

	// ---- The rest ---------------------------------------------------------------------------------

	/// <summary>Null while it isn't known.</summary>
	public EditorSettings? Current { get; private set; }

	/// <summary>Why it isn't.</summary>
	public string? NoSettings { get; private set; }

	/// <summary>Whether there is a new key in the editor's address at every start. Null while it isn't known, and where the app keeps none.</summary>
	public bool? NewKeyAtStart { get; private set; }

	/// <summary>Asks each time the page is opened: another window may have changed them.</summary>
	public async Task LoadAsync()
	{
		if (_AskedForSettings)
		{
			return;
		}

		_AskedForSettings = true;
		try
		{
			Take(await ask("settings.get", null));
			TakeKey(await ask("key.get", null));
		}
		catch (HostException exception) when (exception.Code == "key.unavailable")
		{
			// The rest is known.
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			NoSettings = exception.Message;
			Changed?.Invoke();
		}
		finally
		{
			_AskedForSettings = false;
		}
	}

	public async Task KeepVersionsAsync(int? applied, int? automatic) => Take(await ask("settings.versions", json =>
	{
		if (applied is { } first)
		{
			json.WriteNumber("applied", first);
		}

		if (automatic is { } second)
		{
			json.WriteNumber("automatic", second);
		}
	}));

	public async Task PlaySoundAsync(bool isOn) => Take(await ask("settings.sound", json => json.WriteBoolean("on", isOn)));

	/// <param name="isOn">See <see cref="EditorSettings.LooksForNewer"/>.</param>
	public async Task LookForNewerAsync(bool isOn) => Take(await ask("settings.newer", json => json.WriteBoolean("on", isOn)));

	/// <param name="isOn">See <see cref="EditorSettings.SuggestsExtensions"/>.</param>
	public async Task SuggestExtensionsAsync(bool isOn) => Take(await ask("settings.suggest", json => json.WriteBoolean("on", isOn)));

	/// <param name="package">One of <see cref="EditorSettings.NotSuggested"/>.</param>
	public async Task SuggestAgainAsync(string package) => Take(await ask("settings.suggestAgain", json => json.WriteString("package", package)));

	/// <summary>The same as "Start at login" in the menu of the app's icon.</summary>
	public async Task StartAtLoginAsync(bool isOn) => Take(await ask("settings.login", json => json.WriteBoolean("on", isOn)));

	public async Task RenewKeyAtStartAsync(bool isOn) => TakeKey(await ask("key.atStart", json => json.WriteBoolean("on", isOn)));

	/// <returns>The new key. The app has forgotten the old one already.</returns>
	public async Task<string> MakeKeyAsync()
	{
		var reply = await ask("key.new", null);
		TakeKey(reply);
		return reply.GetProperty("key").GetString()!;
	}

	private void TakeKey(JsonElement reply)
	{
		NewKeyAtStart = reply.GetProperty("newAtStart").GetBoolean();
		Changed?.Invoke();
	}

	/// <summary>Asks again if the settings are known: the menu of the app's icon may have changed one.</summary>
	public Task ReloadAsync() => Current is null ? Task.CompletedTask : LoadAsync();

	/// <param name="command">See <see cref="EditorSettings.CodeCommand"/>.</param>
	public async Task OpenCodeWithAsync(string command)
	{
		Take(await ask("settings.codeCommand", json => json.WriteString("command", command)));
		CodeProgramsChanged?.Invoke();
	}

	/// <summary>Has the app look for programs all over this PC.</summary>
	public async Task FindCodeProgramsAsync()
	{
		Take(await ask("settings.findCodePrograms", null));
		CodeProgramsChanged?.Invoke();
	}

	/// <param name="id">Empty for the program that was used last.</param>
	public async Task ChooseCodeProgramAsync(string id)
	{
		Take(await ask("settings.codeProgram", json => json.WriteString("program", id)));
		CodeProgramsChanged?.Invoke();
	}

	public async Task AddFolderAsync(string path) => Take(await ask("settings.addFolder", json => json.WriteString("path", path)));

	public async Task RemoveFolderAsync(string path) => Take(await ask("settings.removeFolder", json => json.WriteString("path", path)));

	/// <summary>The app runs on Linux, whatever the browser says of its own system.</summary>
	public bool IsLinux { get; private set; }

	private void Take(JsonElement reply)
	{
		IsLinux = reply.GetProperty("linux").GetBoolean();
		Current = new()
		{
			KeptApplied = reply.GetProperty("applied").GetInt32(), KeptAutomatic = reply.GetProperty("automatic").GetInt32(), OwnFolder = reply.GetProperty("ownFolder").GetString()!,
			PlaysSound = reply.GetProperty("sound").GetBoolean(), LooksForNewer = reply.GetProperty("newer").GetBoolean(),
			SuggestsExtensions = reply.GetProperty("suggests").GetBoolean(), NotSuggested = [..reply.GetProperty("notSuggested").EnumerateArray().Select(static package => package.GetString()!)],
			StartsAtLogin = reply.TryGetProperty("login", out var login) ? login.GetBoolean() : null, CodeCommand = reply.GetProperty("codeCommand").GetString()!,
			CodeProgram = reply.TryGetProperty("codeProgram", out var chosen) ? Program(chosen) : null,
			CodePrograms = [..reply.GetProperty("codePrograms").EnumerateArray().Select(Program)],
			Folders =
			[
				..reply.GetProperty("folders").EnumerateArray().Select(static folder =>
					new PackageFolder(folder.GetProperty("path").GetString()!, folder.TryGetProperty("packages", out var packages) ? packages.GetInt32() : null)),
			],
		};
		NoSettings = null;
		Changed?.Invoke();

		static FoundProgram Program(JsonElement program) =>
			new(program.GetProperty("id").GetString()!, program.GetProperty("name").GetString()!, program.GetProperty("path").GetString()!);
	}
}

/// <summary>What the parts of the page do with them. The editor shows what went wrong.</summary>
/// <param name="Settings">What is known.</param>
/// <param name="Try">Does something, and says in the header why it didn't work.</param>
/// <param name="Show">Opens the settings, at the section with this id.</param>
/// <param name="TakeKey">Goes on with a new key in the address of the editor.</param>
public sealed record AppCommands(AppSettings Settings, Func<Func<Task>, Task> Try, Action<string> Show, Action<string> TakeKey)
{
	/// <summary>Opens the list of problems, which also has the errors of the user's code and the packages to allow.</summary>
	public required Action ShowProblems { get; init; }

	/// <summary>Opens the import at the files of other programs.</summary>
	public required Action ShowPrograms { get; init; }
}
