using System.Text.Json;
using SharpSticks.OutputAbstractions;
using SharpSticks.VJoy;

namespace SharpSticks.App;

/// <summary>
/// <c>sharpsticks devices [--output-status]</c>: prints what is connected as JSON and ends. A process
/// of its own, because the device registries belong to a whole process, and vJoyInterface.dll keeps
/// a device open for as long as the process that asked about it lives.
/// </summary>
internal static class DeviceCommand
{
	public const string Verb = "devices";

	/// <summary>Also asks the vJoy driver which devices are in use. Only this loads vJoyInterface.dll.</summary>
	public const string StatusOption = "--output-status";

	public static int Run(bool withStatus)
	{
		// Only the list may reach stdout. The library writes some messages to the console.
		var output = Console.Out;
		Console.SetOut(Console.Error);
		try
		{
			var list = DeviceList.From(
				DeviceMatching.CurrentPlatform ?? throw new PlatformNotSupportedException("Devices can be listed on Windows and Linux only."),
				PlatformDefaultInputDevice.Factory.EnumerateAvailableInputs(),
				// Reads vJoy's configuration from the registry, without the DLL.
				PlatformDefaultOutputDevice.Factory.EnumerateAvailableOutputs(),
				withStatus ? StatusOf : null);
			output.WriteLine(list.ToJson());
			output.Flush();
			return 0;
		}
		// Everything ends up here on purpose: the message is all that the parent gets to see.
		catch (Exception exception)
		{
			Console.Error.WriteLine(exception.Message);
			return 1;
		}
	}

	private static OutputSlotStatus StatusOf(uint deviceId)
	{
		if (!OperatingSystem.IsWindows())
		{
			// A uinput device exists only while a program uses it.
			return OutputSlotStatus.Busy;
		}

		try
		{
			return VJoyNative.GetVJDStatus(deviceId) switch
			{
				VjdStatus.Free => OutputSlotStatus.Free,
				VjdStatus.Busy => OutputSlotStatus.Busy,
				VjdStatus.Missing => OutputSlotStatus.Missing,
				// "Own" would be this process, which holds nothing.
				_ => OutputSlotStatus.Unknown,
			};
		}
		catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
		{
			return OutputSlotStatus.Unknown;
		}
	}
}

/// <summary>Where the editor's list of devices comes from.</summary>
internal static class DeviceSources
{
	private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(10);
	private static readonly TimeSpan _Keep = TimeSpan.FromSeconds(2);

	/// <summary>
	/// SHARPSTICKS_DEVICES_FILE names a file with the output of <c>sharpsticks devices</c>, to work on
	/// the page without touching a device. Null if it isn't set.
	/// </summary>
	public static IDeviceSource? FromFile() =>
		Environment.GetEnvironmentVariable("SHARPSTICKS_DEVICES_FILE") is { Length: > 0 } path
			? Watched(path)
			: null;

	// Read each time, so that changing the file is like plugging something in. And as with a real plug, the page hears of it.
	private static CachedDeviceSource Watched(string path)
	{
		var full = Path.GetFullPath(path);
		var watcher = new FileSystemWatcher(Path.GetDirectoryName(full)!, Path.GetFileName(full)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
		var source = new CachedDeviceSource(async () => DeviceList.Parse(await ReadSharedAsync(full).ConfigureAwait(false)), TimeSpan.Zero) { Watcher = watcher };
		watcher.Changed += (_, _) => source.MayHaveChanged();
		watcher.Created += (_, _) => source.MayHaveChanged();
		watcher.Renamed += (_, _) => source.MayHaveChanged();
		watcher.EnableRaisingEvents = true;
		return source;
	}

	// Whoever changes the file may still have it open.
	private static async Task<string> ReadSharedAsync(string path)
	{
		for (var attempt = 0; ; attempt++)
		{
			try
			{
				return await File.ReadAllTextAsync(path).ConfigureAwait(false);
			}
			catch (IOException) when (attempt < 5)
			{
				await Task.Delay(50).ConfigureAwait(false);
			}
		}
	}

	/// <summary>Hears from the system when something is plugged in or pulled out. Opens no device.</summary>
	private static CachedDeviceSource Watching(Func<Task<DeviceList>> read)
	{
		IDeviceWatcher? watcher = null;
		try
		{
			watcher = PlatformDefaultInputDevice.Factory.WatchDevices();
		}
		catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
		{
			// Then the list is as old as the last question for it, as before.
		}

		var source = new CachedDeviceSource(read, _Keep) { Watcher = watcher };
		if (watcher is not null)
		{
			watcher.DevicesMayHaveChanged += source.MayHaveChanged;
		}

		return source;
	}

	/// <summary>For the editor without the tray. It doesn't know what runs, so it leaves the vJoy driver alone.</summary>
	public static IDeviceSource FromChild(string executable) =>
		Watching(() => ReadInChildAsync(executable, withStatus: false));

	/// <summary>For the tray, which knows the outputs of the running profile.</summary>
	public static IDeviceSource FromChild(string executable, RunningOutputs running) =>
		Watching(async () =>
		{
			// Nobody has checked whether asking about one vJoy device disturbs the others, so the
			// driver is left alone while a profile runs, starts or stops.
			//TODO: ask about the other devices then too, once that is known to be harmless.
			var list = await ReadInChildAsync(executable, withStatus: running.IsQuiet).ConfigureAwait(false);
			return list.WithOwn(running.Slots);
		});

	private static async Task<DeviceList> ReadInChildAsync(string executable, bool withStatus)
	{
		using var process = Process.Start(new ProcessStartInfo(executable,
			withStatus ? [DeviceCommand.Verb, DeviceCommand.StatusOption] : [DeviceCommand.Verb])
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true,
		})!;
		using var timeout = new CancellationTokenSource(_Timeout);
		try
		{
			var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
			var errors = process.StandardError.ReadToEndAsync(timeout.Token);
			await Task.WhenAll(output, errors).ConfigureAwait(false);
			await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
			if (process.ExitCode != 0)
			{
				throw new IOException(await errors.ConfigureAwait(false) is { Length: > 0 } text ? text.Trim() : "The devices could not be read.");
			}

			return DeviceList.Parse(await output.ConfigureAwait(false));
		}
		catch (OperationCanceledException)
		{
			process.Kill();
			throw new TimeoutException("Reading the devices took too long.");
		}
		catch (JsonException exception)
		{
			throw new IOException("The list of devices could not be understood.", exception);
		}
	}
}

/// <summary>The output devices that the running profile holds.</summary>
internal sealed class RunningOutputs : IDisposable
{
	/// <summary>A profile that restarts after an Apply is gone for a moment. It gets this long to come back and claim its devices.</summary>
	private static readonly TimeSpan _Pause = TimeSpan.FromSeconds(20);

	private readonly ProfileSupervisor _Supervisor;
	private volatile ImmutableHashSet<uint> _Slots = [];
	private long _ChangedAt;

	public RunningOutputs(ProfileSupervisor supervisor)
	{
		_Supervisor = supervisor;
		supervisor.Changed += OnChanged;
	}

	/// <summary>Empty if no profile runs.</summary>
	public ImmutableHashSet<uint> Slots => _Slots;

	/// <summary>No profile runs, and none has just ended.</summary>
	public bool IsQuiet =>
		_Supervisor.Current is null
		&& (Volatile.Read(ref _ChangedAt) == 0 || Stopwatch.GetElapsedTime(Volatile.Read(ref _ChangedAt)) > _Pause);

	private void OnChanged()
	{
		Volatile.Write(ref _ChangedAt, Stopwatch.GetTimestamp());
		ImmutableHashSet<uint> slots = [];
		if (_Supervisor.Current is { } entry)
		{
			try
			{
				slots = [..LoadedProfile.Load(entry.Path).Document.Outputs?.Values.Select(static output => output.DeviceId) ?? []];
			}
			catch (ProfileException)
			{
				// The file was changed since it started. Its devices then count as unknown.
			}
		}

		_Slots = slots;
	}

	public void Dispose() => _Supervisor.Changed -= OnChanged;
}
