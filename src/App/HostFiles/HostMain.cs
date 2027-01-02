using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// A program that the app builds, with the user's code in it. The app has this file as text, see <see cref="HostProject"/>.
/// </summary>
internal static class HostMain
{
	/// <summary>Next to the program. A line for each assembly of the profile's packages: its name, and the id and version of its package.</summary>
	public const string ExtensionList = "extensions.txt";

	public const char Separator = '|';

	/// <summary>The profile, in a program that was made for one.</summary>
	public const string ProfileResource = "profile.json";

	private const int WrongUsage = 2;

	/// <param name="args">What to do.</param>
	/// <param name="customTypes">The generated list, with those of all referenced assemblies.</param>
	public static int Run<TInputDevice, TOutputDevice>(string[] args, Func<CustomKinds> customTypes)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice, IOutputDeviceWithFactory<TOutputDevice>
	{
		// Also for an output that is only released.
		ConnectedInputDevices.Source = TInputDevice.Factory;

		// Whoever starts a program with a profile in it wants that one, whatever the file says by now.
		static LoadedProfile Load(string path) => OwnProfile() ?? LoadedProfile.Load(path).WithThisPc();

		CustomKinds LoadKinds() => InPackages(customTypes(), File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, ExtensionList)));

		switch (args)
		{
			case [HostRequest.ProxyVerb]:
				var (input, output) = (Console.OpenStandardInput(), Console.OpenStandardOutput());
				// The user's code may use the console, and stdin and stdout are for the app only.
				Console.SetIn(TextReader.Null);
				return HostProxyServer.Run(input, output, LoadKinds, static log =>
				{
					Console.SetOut(log);
					Console.SetError(log);
				});
			case [HostRequest.ReleaseOutputsVerb]:
				return ReleaseOutputs(LoadKinds(), TOutputDevice.Factory.InputSynthesizer);
			case [] when OwnProfile() is { } profile:
				var ownTerminal = new ConsoleRunnerHost();
				var exitCode = RunnerLoop.Run(() => ProfileRuntime.Build<TInputDevice, TOutputDevice>(profile, LoadKinds(), ownTerminal.Options), ownTerminal);
				if (exitCode != 0 && !Console.IsInputRedirected)
				{
					// Started with a double click, its window would close before anybody has read why it ended.
					Console.Error.WriteLine("Press Enter to close this.");
					Console.ReadLine();
				}

				return exitCode;
			// For "sharpsticks run" at a terminal.
			case ["run", var path]:
				var terminal = new ConsoleRunnerHost();
				return RunnerLoop.Run(() => ProfileRuntime.Build<TInputDevice, TOutputDevice>(Load(path), LoadKinds(), terminal.Options), terminal);
			// The kinds are loaded where an exception still becomes a message for the user.
			case ["run", var path, RunnerCommand.SupervisedOption, RunnerCommand.WatchOption]:
				return RunnerLoop.Run(() => ProfileRuntime.Watch<TInputDevice>(LoadedProfile.Load(path).WithThisPc(), LoadKinds()),
					SupervisedRunnerHost.OnConsole());
			case ["run", var path, RunnerCommand.SupervisedOption, .. var options] when RunSteering.FromOptions(options) is { } steering:
				var host = SupervisedRunnerHost.OnConsole(steering);
				// Kept open over the states of the profile, so that an Apply doesn't let go of anything.
				ProfileOutputs<TOutputDevice>? outputs = null;
				var isStart = true;
				return RunnerLoop.Run(
					() =>
					{
						// What comes after the start is a newer state, and only the file has that.
						var profile = isStart ? Load(path) : LoadedProfile.Load(path).WithThisPc();
						isStart = false;
						return ProfileRuntime.Build<TInputDevice, TOutputDevice>(profile, outputs ??= ProfileRuntime.KeepOutputs<TOutputDevice>(), LoadKinds(),
							new() { EnableLiveTuning = host.WantsTuning, KeepOutputValues = host.Handover is not null }, host.Options);
					},
					host, () => outputs);
			default:
				Console.Error.WriteLine("SharpSticks starts this program by itself.");
				return WrongUsage;
		}
	}

	private static int ReleaseOutputs(CustomKinds customTypes, IInputSynthesizer? synthesizer)
	{
		var exitCode = 0;
		// Not Console.In, which has the encoding of a terminal.
		using var reader = new StreamReader(Console.OpenStandardInput());
		foreach (var profile in reader.ReadToEnd().Split(HostRequest.ProfileSeparator))
		{
			ExtensionOutputRelease.Run(ProfileJson.Parse(profile), customTypes, synthesizer, exception =>
			{
				Console.Error.WriteLine(exception.Message);
				exitCode = 1;
			});
		}

		return exitCode;
	}

	/// <summary>Null in a program that runs the profiles that it is given.</summary>
	private static LoadedProfile? OwnProfile()
	{
		using var stream = typeof(HostMain).Assembly.GetManifestResourceStream(ProfileResource);
		if (stream is null)
		{
			return null;
		}

		using var reader = new StreamReader(stream);
		return LoadedProfile.FromDocument(ProfileJson.Parse(reader.ReadToEnd())).WithThisPc();
	}

	/// <summary>
	/// Names the package of each type that came with one of the profile's packages. The generated list only
	/// knows it if the package was made with our template, and the profile names it in any case.
	/// </summary>
	internal static CustomKinds InPackages(CustomKinds kinds, IEnumerable<string> extensionList)
	{
		var packages = new Dictionary<string, (string Id, string Version)>(StringComparer.OrdinalIgnoreCase);
		foreach (var line in extensionList)
		{
			if (line.Split(Separator) is [var assembly, { Length: > 0 } id, var version])
			{
				packages[assembly] = (id, version);
			}
		}

		return
		[
			..kinds.Select(kind => kind.RuntimeType?.Assembly.GetName().Name is { } name && packages.TryGetValue(name, out var package)
				? kind with { Schema = kind.Schema with { Package = package.Id }, PackageVersion = package.Version }
				: kind),
		];
	}
}
