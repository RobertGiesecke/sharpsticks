using SharpSticks.InputSynthesis;
using System.Text.Json;
using SharpSticks.LinuxNative;
using SharpSticks.LinuxOutput;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>What is missing on this PC, for the block "This PC" of the editor. The start in a terminal says the same, see <see cref="FirstStart"/>.</summary>
/// <param name="setup">Allows virtual devices.</param>
/// <param name="hasSdk">Whether the .NET SDK is there.</param>
/// <param name="settings">Remembers that somebody doesn't want it.</param>
internal sealed class PcSetup(UinputSetup setup, Func<CancellationToken, Task<bool>> hasSdk, HostSettingsFile settings) : IPcSetup
{
	private readonly Lock _Gate = new();

	/// <summary>Called whenever somebody has looked and virtual sticks are allowed, also if that was done in a terminal. Profiles that waited for it can start then.</summary>
	public Action? Ready { get; init; }

	/// <summary>Null until somebody has looked.</summary>
	private bool? _HasSdk;

	private Task<PcSetupEnd>? _Running;

	/// <param name="settings">See <see cref="PcSetup"/>.</param>
	/// <param name="ready">See <see cref="Ready"/>.</param>
	/// <returns>Null on other systems.</returns>
	//TODO: on Windows, whether vJoy is there and has what the profiles use.
	public static PcSetup? OnThisPc(HostSettingsFile settings, Action? ready = null) => OperatingSystem.IsLinux()
		? new(new(new LinuxSetupSystem(), Environment.ProcessPath!), new BuildTools(new ScriptProcessRunner()).HasSdkAsync, settings) { Ready = ready }
		: null;

	public async Task<PcState> LookAsync(bool isAgain, CancellationToken cancellation)
	{
		var says = settings.Current.SaysSdkIsMissing;
		if (says && (_HasSdk is null || isAgain))
		{
			_HasSdk = await hasSdk(cancellation).ConfigureAwait(false);
		}

		var isReady = setup.IsReady;
		if (isReady)
		{
			Ready?.Invoke();
		}

		return new()
		{
			CanMakeSticks = isReady, CanSetUp = setup.HasWindow, Command = setup.Command, LacksSdk = says && _HasSdk == false, SdkPage = FirstStart.SdkPage,
		};
	}

	public Task<PcSetupEnd> SetUpAsync()
	{
		lock (_Gate)
		{
			// Two pages can ask, but one window for the password is enough.
			return _Running is { IsCompleted: false } running ? running : _Running = Task.Run(() => setup.ApplyInWindow() switch
			{
				SetupOutcome.Done => PcSetupEnd.Done,
				SetupOutcome.Refused => PcSetupEnd.Refused,
				SetupOutcome.NeedsRestart => PcSetupEnd.NeedsRestart,
				_ => PcSetupEnd.Failed,
			});
		}
	}

	public void PutOffSdk()
	{
		try
		{
			settings.Change(static current => current with { SaysSdkIsMissing = false });
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw new ProfileException(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "settings.write", Path = string.Empty, Message = $"The setting can’t be stored: {exception.Message}" });
		}
	}
}

/// <summary>
/// A made-up PC, to look at the block in the editor on any system. SHARPSTICKS_PC_FILE names a text file with words: <c>sticks</c> and
/// <c>sdk</c> are missing, <c>terminal</c> is a system that can't ask for the password in a window, and <c>refused</c>, <c>failed</c> or
/// <c>restart</c> is how the setup ends. <c>device</c> is one that stops every profile with a long message. It is read each time, but <c>noicon</c> only at the start: the app has no icon in the tray then,
/// so the editor can end it. Nothing of the system is touched.
/// </summary>
internal sealed class SimulatedPcSetup(string path) : IPcSetup
{
	private bool _IsSetUp;
	private bool _IsPutOff;

	public static SimulatedPcSetup? FromEnvironment() =>
		Environment.GetEnvironmentVariable("SHARPSTICKS_PC_FILE") is { Length: > 0 } path ? new(path) : null;

	public bool HasNoIcon => Says("noicon");

	/// <summary>Why no profile can start on this PC. Null if they can.</summary>
	public RunObstacle? WhyNot => !CanMakeSticks ? UinputAccess.Explain(UinputAccess.NoPermission, Program)
		: Says("device") ? new() { Sentence = "Acme.Lights.DeviceException: The panel at index 3 did not answer within 500 ms after the command 0x65 was sent to it, and it has been closed (0x8007001F)" }
		: null;

	public bool CanMakeSticks => _IsSetUp || !Says("sticks");

	/// <summary>As <see cref="PcSetup.Ready"/>.</summary>
	public Action? Ready { get; set; }

	private bool Says(string word) => (SafeRead.TextOrNull(path) ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(word);

	public const string Program = "/home/me/sharpsticks/sharpsticks";

	public Task<PcState> LookAsync(bool isAgain, CancellationToken cancellation)
	{
		if (CanMakeSticks)
		{
			Ready?.Invoke();
		}

		return Task.FromResult(new PcState
		{
			CanMakeSticks = CanMakeSticks, CanSetUp = !Says("terminal"), Command = UinputAccess.CommandOf(Program),
			LacksSdk = !_IsPutOff && Says("sdk"), SdkPage = FirstStart.SdkPage,
		});
	}

	public Task<PcSetupEnd> SetUpAsync()
	{
		var end = Says("refused") ? PcSetupEnd.Refused : Says("failed") ? PcSetupEnd.Failed : Says("restart") ? PcSetupEnd.NeedsRestart : PcSetupEnd.Done;
		_IsSetUp |= end == PcSetupEnd.Done;
		return Task.FromResult(end);
	}

	public void PutOffSdk() => _IsPutOff = true;
}
