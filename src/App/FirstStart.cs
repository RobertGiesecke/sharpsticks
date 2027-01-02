using SharpSticks.LinuxNative;
using SharpSticks.LinuxOutput;

namespace SharpSticks.App;

/// <summary>What a start on Linux says about the PC, as long as something is missing there. Nothing otherwise.</summary>
/// <param name="system">The PC.</param>
/// <param name="setup">Allows virtual devices.</param>
/// <param name="hasSdk">Whether the .NET SDK is there.</param>
internal sealed class FirstStart(ISetupSystem system, UinputSetup setup, Func<CancellationToken, Task<bool>> hasSdk)
{
	public const string NoSdk = "The .NET 11 SDK isn't installed. Your profiles run without it. You need it for extensions and for your own code.";

	/// <summary>Not a command: few distributions have version 11 in their packages.</summary>
	public const string SdkPage = "https://learn.microsoft.com/dotnet/core/install/linux";

	/// <param name="saysSdk">See <see cref="HostSettings.SaysSdkIsMissing"/>.</param>
	/// <returns>Null on other systems.</returns>
	public static FirstStart? OnThisPc(bool saysSdk = true)
	{
		if (!OperatingSystem.IsLinux())
		{
			return null;
		}

		var system = new LinuxSetupSystem();
		return new(system, new(system, Environment.ProcessPath!), saysSdk ? new BuildTools(new ScriptProcessRunner()).HasSdkAsync : static _ => Task.FromResult(true));
	}

	/// <summary>For commands that only look. They ask nothing, because scripts use them.</summary>
	public async Task SayAsync(TextWriter output)
	{
		if (!setup.IsReady)
		{
			output.WriteLine(UinputAccess.Missing);
			output.WriteLine($"Set it up: {setup.Command}");
		}

		await SaySdkAsync(output).ConfigureAwait(false);
	}

	/// <summary>Before the menu: whoever sits at the terminal can have it set up at once.</summary>
	public async Task BeginAsync(TextReader input, TextWriter output)
	{
		if (!system.HasTerminal)
		{
			await SayAsync(output).ConfigureAwait(false);
			return;
		}

		if (!setup.IsReady)
		{
			output.WriteLine(UinputAccess.Missing);
			if (setup.Offer(isYes: false, input, output) != 0)
			{
				output.WriteLine($"Set it up later: {setup.Command}");
			}

			output.WriteLine();
		}

		await SaySdkAsync(output).ConfigureAwait(false);
	}

	private async Task SaySdkAsync(TextWriter output)
	{
		if (!await hasSdk(CancellationToken.None).ConfigureAwait(false))
		{
			output.WriteLine(NoSdk);
			output.WriteLine($"How to install it: {SdkPage}");
		}
	}

	/// <summary>
	/// Whether this start has to open the editor: a file manager starts the app without a terminal, so nobody would see the menu. After a
	/// login nobody has asked for anything.
	/// </summary>
	public bool OpensEditor(TrayOptions options) => options is { HasEditor: true, IsAtLogin: false } && !system.HasTerminal;
}
