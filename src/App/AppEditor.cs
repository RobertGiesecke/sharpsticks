using SharpSticks.App.Windows;

namespace SharpSticks.App;

/// <summary>All that the app has only for its editor, in one place, so that the version without it can leave it out.</summary>
internal sealed class AppEditor : IProfileNews, IDisposable
{
	private readonly ProfileStore _Store;
	private readonly ProfileSupervisor _Supervisor;
	private readonly ProfileAutomation _Automation;
	private readonly PictureFiles _Pictures;
	private readonly SoundFiles _Sounds;
	private readonly SentPackages _Sent = new(SentPackages.DefaultFolder);

	/// <summary>Null if the app was started without the editor.</summary>
	private readonly EditorAddress? _Address;

	private readonly EditorServices _Services;
	private readonly EditorQuitBox _Quit = new();
	private readonly ProfileSaver _Saver;
	private readonly List<IDisposable?> _Owned = [];

	/// <param name="catalog">The profiles.</param>
	/// <param name="store">Reads and writes them.</param>
	/// <param name="supervisor">Runs them.</param>
	/// <param name="automation">Starts them with their programs.</param>
	/// <param name="custom">The user's own code.</param>
	/// <param name="builds">Builds it.</param>
	/// <param name="login">Start at login, for the settings page.</param>
	/// <param name="options">How the app was started.</param>
	/// <param name="log">What was said so far, and what comes.</param>
	public AppEditor(ProfileCatalog catalog, ProfileStore store, ProfileSupervisor supervisor, ProfileAutomation automation, CustomCode custom, CustomBuilds builds, IStartAtLogin login, TrayOptions options, AppLog log)
	{
		(_Store, _Supervisor, _Automation) = (store, supervisor, automation);
		var feed = Own(new NuGetFeed());
		var news = Own(PackageNewsFile.Open(feed, store.Settings));
		var list = Own(PackageNewsFile.OpenCatalog(feed, store.Settings));
		var outputs = Own(new RunningOutputs(supervisor));
		var simulatedListener = Own(SimulatedListener.FromEnvironment());
		var listener = Own(ListenProcess.Of(Environment.ProcessPath!));
		_Address = options.HasEditor ? Own(new EditorAddress(EditorAddress.PathOf(EditorAddress.App))) : null;
		var connections = new ConnectionStore();
		var secrets = new LogSecrets(_Address, ConnectionFile.DefaultPath);
		connections.Changed += () => secrets.All();
		log.Secrets = secrets.All;
		store.Pictures = _Pictures = new(catalog.Folder);
		_Sounds = new(catalog.Folder);
		var telemetry = new TelemetryHub(store.Revision);
		supervisor.ReportTo(telemetry, store.FindWatched);
		_Services = new()
		{
			Telemetry = telemetry,
			Quit = OperatingSystem.IsWindows() ? null : _Quit.Begin,
			Status = automation,
			Programs = automation,
			Running = supervisor,
			Scripts = ScriptImport.Create(feed),
			Imports = new(automation.Settings),
			PackageFolder = CustomCommand.Packages().FolderOf,
			ShowFolder = CodePrograms.Show,
			ShowFile = CodePrograms.ShowFile,
			PictureSize = _Pictures.SizeOf,
			Sounds = _Sounds,
			Voices = static () => PlatformDefaultOutputDevice.Factory.CreateMacroHost()?.Voices() ?? [],
			Permissions = new ProgramPermissionStore(),
			SentPackages = _Sent,
			Custom = custom,
			Builds = builds,
			Feed = feed,
			News = news,
			Catalog = list,
			VersionPrograms = new VersionPrograms(builds, store, CodePrograms.Show),
			Settings = new SettingsForEditor(store.Settings, PackageFiles.DefaultFolder, CustomCommand.Programs, login),
			Pc = PcSetup.OnThisPc(store.Settings, automation.Look),
			Defaults = new DefaultsStore(),
			Connections = connections,
			Log = log,
			Devices = DeviceSources.FromFile() ?? DeviceSources.FromChild(Environment.ProcessPath!, outputs),
			Listener = (IInputListener?)simulatedListener ?? listener,
			Key = _Address is { IsKept: true } ? _Address : null,
		};
		_Saver = new(store, _Services);
	}

	/// <summary>Ends the app from the editor, for a system where the icon may not be shown.</summary>
	public Action? Quit { init => _Quit.Action = value; }

	/// <summary>The services are made before the app is complete.</summary>
	private sealed class EditorQuitBox
	{
		public Action? Action { get; set; }
		public void Begin() => Action?.Invoke();
	}

	private T Own<T>(T part) where T : IDisposable?
	{
		_Owned.Add(part);
		return part;
	}

	public event Action<string>? FileChanged
	{
		add => _Services.Sessions.FileChanged += value;
		remove => _Services.Sessions.FileChanged -= value;
	}

	public event Action? ListChanged
	{
		add => _Services.Sessions.ListChanged += value;
		remove => _Services.Sessions.ListChanged -= value;
	}

	public event Action<string>? DefaultsChanged
	{
		add => _Services.Sessions.DefaultsChanged += value;
		remove => _Services.Sessions.DefaultsChanged -= value;
	}

	public void Look() => _Services.Sessions.NoticeFiles(_Store);

	public IEditorPage CreatePage()
	{
		var byHand = new SupervisorControl(_Store, _Supervisor);
		// A test run with files of its own must not take the link from the copy that the user has.
		var link = StartLinkFile.FromEnvironment() ?? (OperatingSystem.IsWindows() && !EditorAddress.IsOfTestRun ? new WindowsStartLink() : (IStartLink?)null);
		return new EditorServer(EditorServer.DefaultRoot, _Store, new AutomationControl(_Automation, byHand.RestartIfRunning), _Services, _Pictures, _Address)
		{
			Packages = _Sent,
			Sounds = _Sounds,
			Started = () =>
			{
				if (link is not null)
				{
					StartLink.Register(link, Environment.ProcessPath!);
				}
			},
		};
	}

	public void Dispose()
	{
		_Saver.Dispose();
		for (var index = _Owned.Count - 1; index >= 0; index--)
		{
			_Owned[index]?.Dispose();
		}
	}
}
