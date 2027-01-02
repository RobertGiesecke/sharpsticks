using SharpSticks.App.Windows;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// The parts with this app's own folders and programs.
internal static partial class CustomCommand
{
	/// <summary>One for all of the app, so that what the Settings page finds can be used everywhere.</summary>
	public static CodeSearch Programs { get; } = new(OperatingSystem.IsWindows() ? new WindowsPrograms() : null, CodePrograms.Find);

	public static CustomCode Create()
	{
		var settings = new HostSettingsFile(new ProfileCatalog(ProfileCatalog.DefaultFolder));
		return new(CustomCode.DefaultRoot, LibraryVersion.Current, () => Programs.All(settings.Current), CodePrograms.Start, CodePrograms.Start);
	}

	/// <summary>The packages that the app has on this PC.</summary>
	public static PackageFiles Packages()
	{
		var settings = new HostSettingsFile(new ProfileCatalog(ProfileCatalog.DefaultFolder));
		return new(PackageFiles.DefaultFolder, PackageFiles.DefaultNuGetCache) { Others = () => settings.Current.PackageFolders };
	}

	/// <summary>Builds the user's code into packages and programs. See <see cref="CustomBuilds"/>.</summary>
	/// <param name="custom">The user's code.</param>
	/// <param name="howToAllow">See <see cref="CustomBuilds.HowToAllow"/>. Null for an app with the editor.</param>
	public static CustomBuilds CreateBuilds(ICustomCode custom, Func<string, string>? howToAllow = null)
	{
		var packages = Packages();
		return new(new(LibraryVersion.Current, packages.Folder, packages.DebugFolder) { MoreFolders = () => packages.FoundOthers, IsHere = package => packages.PathOf(package.Id, package.Version) is not null }, CustomBuilds.DefaultCache, CustomCode.DefaultRoot, packages, custom,
			new ScriptProcessRunner(static () => OperatingSystem.IsWindows() ? ScriptJob.Create() : null),
			static program => RunnerProcess.Start(program, [HostRequest.ProxyVerb], static process =>
			{
				var job = OperatingSystem.IsWindows() ? ScriptJob.Create() : null;
				job?.Add(process);
				return job;
			}), ProfileCatalog.DefaultFolder) { HowToAllow = howToAllow ?? (static _ => "Allow it in the editor first.") };
	}

	/// <param name="arguments">What follows the verb.</param>
	/// <returns>Null if they are wrong.</returns>
	public static int? Run(IReadOnlyList<string> arguments) =>
		Parse(arguments) is { Id: { } id } options
			? Run(Create(), new(Path.GetFullPath(Path.Combine(CustomCode.DefaultRoot, "..", ExtensionFile.Name))), id, options.ProfilePath, options.IsGlobal,
				Console.Out, Console.Error)
			: null;
}
