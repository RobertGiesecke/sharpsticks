using SharpSticks.Profiles;

namespace SharpSticks.App;

// The parts with this app's own folders and programs.
internal static partial class CustomCommand
{
	public static CustomCode Create()
	{
		var settings = new HostSettingsFile(new ProfileCatalog(ProfileCatalog.DefaultFolder));
		return new(CustomCode.DefaultRoot, LibraryVersion.Current, () => CodePrograms.Find(settings.Current.CodeCommand), CodePrograms.Start, CodePrograms.Start);
	}

	/// <summary>Builds the user's code into packages and programs. See <see cref="CustomBuilds"/>.</summary>
	public static CustomBuilds CreateBuilds(ICustomCode custom)
	{
		// Next to the solutions, whose NuGet.Config names it too.
		var packages = new PackageFiles(Path.GetFullPath(Path.Combine(CustomCode.DefaultRoot, "..", "packages")), PackageFiles.DefaultNuGetCache);
		return new(new(LibraryVersion.Current, packages.Folder, packages.DebugFolder), CustomBuilds.DefaultCache, CustomCode.DefaultRoot, packages, custom,
			new ScriptProcessRunner(ScriptJob.Create),
			static program => RunnerProcess.Start(program, [HostRequest.ProxyVerb], static process =>
			{
				var job = ScriptJob.Create();
				job?.Add(process);
				return job;
			}), ProfileCatalog.DefaultFolder);
	}

	/// <param name="arguments">What follows the verb.</param>
	/// <returns>Null if they are wrong.</returns>
	public static int? Run(IReadOnlyList<string> arguments) =>
		Parse(arguments) is { Id: { } id } options
			? Run(Create(), new(Path.GetFullPath(Path.Combine(CustomCode.DefaultRoot, "..", ExtensionFile.Name))), id, options.ProfilePath, options.IsGlobal,
				Console.Out, Console.Error)
			: null;
}
