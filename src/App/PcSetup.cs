using System.Text.Json;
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

	/// <summary>Null until somebody has looked.</summary>
	private bool? _HasSdk;

	private Task<PcSetupEnd>? _Running;

	/// <returns>Null on other systems.</returns>
	//TODO: on Windows, whether vJoy is there and has what the profiles use.
	public static PcSetup? OnThisPc(HostSettingsFile settings) => OperatingSystem.IsLinux()
		? new(new(new LinuxSetupSystem(), Environment.ProcessPath!), new BuildTools(new ScriptProcessRunner()).HasSdkAsync, settings)
		: null;

	public async Task<PcState> LookAsync(bool isAgain, CancellationToken cancellation)
	{
		var says = settings.Current.SaysSdkIsMissing;
		if (says && (_HasSdk is null || isAgain))
		{
			_HasSdk = await hasSdk(cancellation).ConfigureAwait(false);
		}

		return new()
		{
			CanMakeSticks = setup.IsReady, CanSetUp = setup.HasWindow, Command = setup.Command, LacksSdk = says && _HasSdk == false, SdkPage = FirstStart.SdkPage,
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
/// <c>restart</c> is how the setup ends. It is read each time. Nothing of the system is touched.
/// </summary>
internal sealed class SimulatedPcSetup(string path) : IPcSetup
{
	private bool _IsSetUp;
	private bool _IsPutOff;

	public static SimulatedPcSetup? FromEnvironment() =>
		Environment.GetEnvironmentVariable("SHARPSTICKS_PC_FILE") is { Length: > 0 } path ? new(path) : null;

	private bool Says(string word) => (SafeRead.TextOrNull(path) ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(word);

	public Task<PcState> LookAsync(bool isAgain, CancellationToken cancellation) => Task.FromResult(new PcState
	{
		CanMakeSticks = _IsSetUp || !Says("sticks"), CanSetUp = !Says("terminal"), Command = "\"/home/me/sharpsticks/sharpsticks\" setup uinput",
		LacksSdk = !_IsPutOff && Says("sdk"), SdkPage = FirstStart.SdkPage,
	});

	public Task<PcSetupEnd> SetUpAsync()
	{
		var end = Says("refused") ? PcSetupEnd.Refused : Says("failed") ? PcSetupEnd.Failed : Says("restart") ? PcSetupEnd.NeedsRestart : PcSetupEnd.Done;
		_IsSetUp |= end == PcSetupEnd.Done;
		return Task.FromResult(end);
	}

	public void PutOffSdk() => _IsPutOff = true;
}
