using System.Reflection;

namespace SharpSticks.Profiles;

/// <summary>
/// What the host offers an editor connection beyond the profile files. Every part is optional: the
/// editor without the tray has no running profile, and tests have only what they test.
/// </summary>
public sealed record EditorServices
{
	/// <summary>All editors that share these services. They hear of each other's changes.</summary>
	public EditorSessions Sessions { get; } = new();

	/// <summary>Live values of the running profile.</summary>
	public IProfileTelemetry? Telemetry { get; init; }

	/// <summary>Imports the setup of a C# script. Needs the .NET SDK.</summary>
	public IScriptImporter? Scripts { get; init; }

	/// <summary>What is remembered from one file of another program to the next. Without it, nothing is.</summary>
	public ImportMemory? Imports { get; init; }

	/// <summary>Where files of other programs are looked for.</summary>
	public ImportedFolders ImportFolders { get; init; } = new();

	/// <summary>What is connected to this PC. Without it, the editor shows only what the profile knows.</summary>
	public IDeviceSource? Devices { get; init; }

	/// <summary>Finds the controls that somebody presses or moves. Without it, the editor can only look at the devices of a profile.</summary>
	public IInputListener? Listener { get; init; }

	/// <summary>The devices of the profile that runs. Without it, only the app's own look at the devices tells.</summary>
	public IRunningDevices? Running { get; init; }

	/// <summary>Says when a profile starts or stops.</summary>
	public IProfileStatus? Status { get; init; }

	/// <summary>Starts, pauses and stops profiles by the programs that run. Without it, profiles only start by hand.</summary>
	public IProfilePrograms? Programs { get; init; }

	/// <summary>The solutions with the user's own modifiers.</summary>
	public ICustomCode? Custom { get; init; }

	/// <summary>Builds that code, and knows its types. Without it, they are unknown.</summary>
	public ICustomBuilds? Builds { get; init; }

	/// <summary>The programs with a version of a profile in them.</summary>
	public IVersionPrograms? VersionPrograms { get; init; }

	/// <summary>What the app and the running profile have said. Without it, the page has no log.</summary>
	public AppLog? Log { get; init; }

	/// <summary>The settings of the app. Without them, the page shows none.</summary>
	public IEditorSettings? Settings { get; init; }

	/// <summary>What has to be done once on this PC. Null where there is nothing, such as on Windows.</summary>
	public IPcSetup? Pc { get; init; }

	/// <summary>Some texts of the page name things of the system, such as the Start menu.</summary>
	public bool IsLinux { get; init; } = OperatingSystem.IsLinux();

	/// <summary>
	/// Ends the app, for a system where it has no icon with a menu. Returns at once: the profiles stop first, and then each page gets
	/// <see cref="EditorSession.EndedMessage"/>. Null where the icon does that.
	/// </summary>
	public Action? Quit { get; init; }

	/// <summary>The settings that several parts of an extension share. Without them, the page shows none.</summary>
	public IEditorConnections? Connections { get; init; }

	/// <summary>What the user has set for all profiles. Without it, the page shows none.</summary>
	public IEditorDefaults? Defaults
	{
		get;
		init
		{
			field = value;
			Sessions.Defaults = value;
		}
	}

	/// <summary>The key in the editor's address, where it is kept from one start to the next. Without it, the page has no settings for it.</summary>
	public IEditorKey? Key { get; init; }

	/// <summary>The package files that a page has sent. Without it, the user can only type where a file is.</summary>
	public ISentPackages? SentPackages { get; init; }

	/// <summary>Finds extensions of others. Without it, only those on this PC can be added.</summary>
	public IPackageFeed? Feed { get; init; }

	/// <summary>Knows newer versions of those that are used. Without it, only those in the folders on this PC are found.</summary>
	public PackageNews? News { get; init; }

	/// <summary>Knows all extensions on nuget.org, to find those that fit this PC. Without it, only those on this PC are suggested.</summary>
	public PackageCatalog? Catalog { get; init; }

	/// <summary>
	/// The folder of a package that the app has itself, by id and version, for scripts that need it. Null for any other
	/// package: nuget.org has that one.
	/// </summary>
	public Func<string, string, string?>? PackageFolder { get; init; }

	/// <summary>Shows a folder of this PC in its file manager. Throws if that doesn't work.</summary>
	public Action<string>? ShowFolder { get; init; }

	/// <summary>Shows a file of this PC in its file manager, and selects it there if that is possible. It is never opened. Throws if that doesn't work.</summary>
	public Action<string>? ShowFile { get; init; }

	/// <summary>How many bytes a picture of a device has, by the name of its file. Null for one that isn't here.</summary>
	public Func<string, long?>? PictureSize { get; init; }

	/// <summary>The sounds of macros. Without them, a step can only name one.</summary>
	public ISoundFiles? Sounds { get; init; }

	/// <summary>The voices of this PC by their names. Null where nobody knows them.</summary>
	public Func<IReadOnlyList<string>>? Voices { get; init; }

	/// <summary>Which programs the steps of a profile may start on this PC. Without it, the page can't ask.</summary>
	public IProgramPermissionStore? Permissions { get; init; }

	/// <summary>Which build of the app this is. A page that was opened from another one loads itself again.</summary>
	public string Build { get; init; } = typeof(EditorServices).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;

	/// <summary>For <see cref="ProfileSaver"/>, so that a test doesn't have to wait.</summary>
	public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>
/// The package files that the user has chosen in a page. A browser doesn't say where such a file is, so the page sends its
/// content, and the app gives it a name to ask about it.
/// </summary>
public interface ISentPackages
{
	/// <summary>The page holds all of it in memory. A larger one has to be named by its path.</summary>
	const int MaxBytes = 64_000_000;

	/// <summary>Where the app keeps it. Null if there is none with this name, or no longer.</summary>
	string? Find(string name);

	/// <summary>Nobody needs it any more.</summary>
	void Remove(string name);
}

/// <summary>
/// Live values of the running profile, for the editor. What it sends are whole messages of the protocol, see
/// <see cref="LiveMessage"/>, so the host passes them on without reading them.
/// </summary>
public interface IProfileTelemetry
{
	/// <summary>
	/// Replaces what <paramref name="receiver"/> gets: the values of these routes of this profile, at
	/// most <paramref name="maxHz"/> times a second, and every change of the mode. An empty list ends
	/// it. While the profile doesn't run, the values come from a watcher, which only reads the inputs. When
	/// the profile starts or stops, and after an Apply, the values go on by themselves. If there can't be any, a
	/// <see cref="WatchObstacle"/> says why.
	/// </summary>
	/// <param name="profileId">Which profile, or which of its branches that don't run: a <see cref="WatchKey"/>.</param>
	/// <param name="send">Gets why there are no values. Called on any thread. It must not block.</param>
	/// <param name="sendLive">Gets the values, many times a second. Called on any thread. It must not block.</param>
	/// <param name="controls">
	/// Also what every axis and button of the profile's devices reports (<see cref="LiveMessageKind.Controls"/>). An empty
	/// list of routes doesn't end the subscription then.
	/// </param>
	/// <param name="extensions">
	/// Also what everything that these extensions offer says now (<see cref="LiveMessageKind.Offers"/>). The ids of their packages. Costs
	/// something, so only while somebody looks at it.
	/// </param>
	void Subscribe(object receiver, string profileId, ImmutableArray<string> routes, int maxHz, Action<string> send, TelemetrySink sendLive, bool controls = false, ImmutableArray<string> extensions = default);

	/// <summary>The receiver is gone.</summary>
	void Unsubscribe(object receiver);

	/// <summary>Tries again to get values of a profile. Whoever waits for them hears of the outcome, also if it is the same.</summary>
	void Retry(string profileId)
	{
	}
}
