using System.Diagnostics;
using System.Text.Json;

namespace SharpSticks.Tests;

/// <summary>A program that is built for another system gets the devices of that one, and not those of the PC that builds it.</summary>
public sealed class BuildTargetTests
{
	[Theory]
	[InlineData("linux-x64", "SharpSticks.LinuxInput.LinuxInputJoystickDevice", "SharpSticks.LinuxOutput.LinuxOutputDevice", "SharpSticks.PlatformDefaults.LinuxDefaultDeviceFactory")]
	[InlineData("linux-musl-arm64", "SharpSticks.LinuxInput.LinuxInputJoystickDevice", "SharpSticks.LinuxOutput.LinuxOutputDevice", "SharpSticks.PlatformDefaults.LinuxDefaultDeviceFactory")]
	[InlineData("win-arm64", "SharpSticks.DirectInput.DirectInputJoystickDevice", "SharpSticks.VJoy.VJoyDevice", "SharpSticks.PlatformDefaults.WindowsDefaultDeviceFactory")]
	[InlineData(null, null, null, null)]
	public async Task TheDevices_AreThoseOfTheSystemItIsBuiltFor(string? target, string? input, string? output, string? factory)
	{
		if (target is null)
		{
			(input, output, factory) = OperatingSystem.IsWindows()
				? ("SharpSticks.DirectInput.DirectInputJoystickDevice", "SharpSticks.VJoy.VJoyDevice", "SharpSticks.PlatformDefaults.WindowsDefaultDeviceFactory")
				: ("SharpSticks.LinuxInput.LinuxInputJoystickDevice", "SharpSticks.LinuxOutput.LinuxOutputDevice", "SharpSticks.PlatformDefaults.LinuxDefaultDeviceFactory");
		}

		// As in a package: these files are all that a script gets of it.
		var found = await Task.WhenAll(
			AliasesAsync("PlatformInput", target), AliasesAsync("PlatformOutput", target), AliasesAsync("PlatformDefaults", target));
		Assert.Equal(input, found[0]["PlatformDefaultInputDevice"]);
		Assert.Equal(input + "Factory", found[0]["PlatformDefaultInputDeviceFactory"]);
		Assert.Equal(output, found[1]["PlatformDefaultOutputDevice"]);
		Assert.Equal(output + "Factory", found[1]["PlatformDefaultOutputDeviceFactory"]);
		Assert.Equal(factory, found[2]["PlatformDefaultDeviceFactory"]);
	}

	private static async Task<Dictionary<string, string>> AliasesAsync(string project, string? target)
	{
		var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
		start.ArgumentList.Add("msbuild");
		start.ArgumentList.Add(Path.Combine(RepositoryFolder.Path, "src", project, "buildTransitive", project + ".partial.props"));
		start.ArgumentList.Add("-getItem:Using");
		if (target is not null)
		{
			start.ArgumentList.Add("-p:RuntimeIdentifier=" + target);
		}

		using var process = Process.Start(start)!;
		var errors = process.StandardError.ReadToEndAsync();
		var text = await process.StandardOutput.ReadToEndAsync();
		await process.WaitForExitAsync();
		Assert.True(process.ExitCode == 0, text + await errors);
		using var json = JsonDocument.Parse(text);
		return json.RootElement.GetProperty("Items").GetProperty("Using").EnumerateArray()
			.ToDictionary(static item => item.GetProperty("Alias").GetString()!, static item => item.GetProperty("Identity").GetString()!);
	}
}
