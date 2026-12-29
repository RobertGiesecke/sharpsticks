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

	private const int WrongUsage = 2;

	/// <param name="args">What to do.</param>
	/// <param name="customTypes">The generated list, with those of all referenced assemblies.</param>
	public static int Run<TInputDevice, TOutputDevice>(string[] args, Func<CustomKinds> customTypes)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice, IOutputDeviceWithFactory<TOutputDevice>
	{
		CustomKinds LoadKinds() => InPackages(customTypes(), File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, ExtensionList)));

		switch (args)
		{
			case [HostRequest.ProxyVerb]:
				var (input, output) = (Console.In, Console.OpenStandardOutput());
				// The user's code may use the console, and stdin and stdout are for the app only.
				Console.SetIn(TextReader.Null);
				return HostProxyServer.Run(input, output, LoadKinds, static log =>
				{
					Console.SetOut(log);
					Console.SetError(log);
				});
			// The kinds are loaded where an exception still becomes a message for the user.
			case ["run", var path, RunnerCommand.SupervisedOption, RunnerCommand.WatchOption]:
				return RunnerLoop.Run(() => ProfileRuntime.Watch<TInputDevice>(LoadedProfile.Load(path), LoadKinds()),
					SupervisedRunnerHost.OnConsole());
			case ["run", var path, RunnerCommand.SupervisedOption, .. var options] when RunSteering.FromOptions(options) is { } steering:
				var host = SupervisedRunnerHost.OnConsole(steering);
				// Kept open over the states of the profile, so that an Apply doesn't let go of anything.
				ProfileOutputs<TOutputDevice>? outputs = null;
				return RunnerLoop.Run(
					() => ProfileRuntime.Build<TInputDevice, TOutputDevice>(LoadedProfile.Load(path), outputs ??= ProfileRuntime.KeepOutputs<TOutputDevice>(),
						LoadKinds(), options: host.Options),
					host, () => outputs);
			default:
				Console.Error.WriteLine("SharpSticks starts this program by itself.");
				return WrongUsage;
		}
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
