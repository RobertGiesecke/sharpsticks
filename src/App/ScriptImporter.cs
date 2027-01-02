using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Gets the setup of a C# script: finds the .NET SDK, builds the script with SharpSticks.ScriptExport in place of
/// SharpSticks.Editor and SharpSticks.Console, checks that this has worked, and runs the program, which writes the setup.
/// </summary>
/// <remarks>
/// The danger is a script that starts instead of exporting: it would take the output devices of a running
/// game. Three things prevent that. The text has to call BuildAndRunAsConsole and must not start a runtime
/// itself. The program has to use the library that can't start one, and the one that can must not be there; this is read
/// from the files without running them. And the process is killed as soon as it says that it runs.
/// The build has folders of its own, so the script's own next build finds everything as it was.
/// </remarks>
internal sealed partial class ScriptImporter(IScriptProcessRunner processes, ScriptUpdater updater) : IScriptImporter
{
	/// <summary>The first SDK that builds a single .cs file.</summary>
	private const int FirstSdk = 10;

	/// <summary>Starts profiles.</summary>
	private const string Library = "SharpSticks.Console";

	/// <summary>Has the same surface, but only writes them.</summary>
	private const string ExportLibrary = "SharpSticks.ScriptExport";

	private const int ExportComplete = 0;

	/// <summary>Written, but with placeholders that the user has to replace.</summary>
	private const int ExportIncomplete = 3;

	private static readonly TimeSpan _SdkTimeout = TimeSpan.FromSeconds(30);

	// The first build may have to download packages.
	private static readonly TimeSpan _BuildTimeout = TimeSpan.FromMinutes(5);
	private static readonly TimeSpan _ExportTimeout = TimeSpan.FromSeconds(60);

	public async Task<string> ExportAsync(string path, string? update, Action<string, string?> progress, CancellationToken cancellation)
	{
		CheckScript(path);
		progress(IScriptImporter.Building, null);
		var dotnet = await FindSdkAsync(path, cancellation).ConfigureAwait(false);
		if (update is null)
		{
			return await BuildAndExportAsync().ConfigureAwait(false);
		}

		await updater.ApplyAsync(path, update, cancellation).ConfigureAwait(false);

		// The page takes the first line as the sign that the script has been changed, for when the user cancels.
		progress(IScriptImporter.Building, $"The script uses SharpSticks {update} now.");
		try
		{
			return await BuildAndExportAsync().ConfigureAwait(false);
		}
		catch (ProfileException exception)
		{
			// It stays updated: the next try may only need a package that can't be downloaded right now.
			throw Failure(exception.Problems is [var first, ..] ? first.Code : "script.export",
				$"{exception.Reason}\n\n{Path.GetFileName(path)} was changed to SharpSticks {update} before this. To undo that, delete its new #: lines and remove the // in front of the old lines.");
		}

		async Task<string> BuildAndExportAsync()
		{
			// A short name: the SDK makes long paths of it.
			var folder = Directory.CreateTempSubdirectory("ss-").FullName;
			try
			{
				var program = await BuildAsync(dotnet, path, folder, update is null, BuildLines(progress), cancellation).ConfigureAwait(false);
				CheckProgram(program);
				progress(IScriptImporter.Exporting, null);
				return await RunExportAsync(dotnet, path, program, cancellation).ConfigureAwait(false);
			}
			finally
			{
				try
				{
					Directory.Delete(folder, recursive: true);
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
				{
					// Only files in the temporary folder.
				}
			}
		}
	}

	public string? ReadScript(string path) => ReadText(path);

	internal static string? ReadText(string path)
	{
		try
		{
			return File.Exists(path) ? File.ReadAllText(path) : null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	/// <summary>The path names a script that can export its setup, as far as its text tells.</summary>
	internal static void CheckScript(string path)
	{
		if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
		{
			throw Failure("script.path", @"This needs the whole path of a .cs file, such as C:\Scripts\my-setup.cs.");
		}

		if (!File.Exists(path))
		{
			throw Failure("script.missing", $"There is no file {path}.");
		}

		string text;
		try
		{
			text = File.ReadAllText(path);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Failure("script.missing", exception.Message);
		}

		if (!ExportingCall().IsMatch(text))
		{
			throw Failure("script.no-setup", "This script doesn’t call BuildAndRunAsConsole, so it can’t export its setup.");
		}

		if (StartingCall().IsMatch(text))
		{
			throw Failure("script.starts-itself",
				"This script starts its runtime itself (BuildRuntime or RunAsConsole). It would run instead of exporting its setup.");
		}
	}

	[GeneratedRegex(@"\bBuildAndRunAsConsole\b")]
	private static partial Regex ExportingCall();

	[GeneratedRegex(@"\b(BuildRuntime|RunAsConsole|RuntimeBuilder)\b")]
	private static partial Regex StartingCall();

	/// <returns>The path of the dotnet program.</returns>
	internal async Task<string> FindSdkAsync(string path, CancellationToken cancellation)
	{
		if (processes.FindDotnet() is not { } dotnet)
		{
			throw NoSdk();
		}

		// Asked in the script's folder: a global.json there can choose another SDK.
		var result = await processes.RunAsync(
			new() { File = dotnet, Arguments = ["--version"], Folder = Path.GetDirectoryName(path)!, Timeout = _SdkTimeout },
			cancellation).ConfigureAwait(false);
		var version = result.Output.FirstOrDefault()?.Trim() ?? string.Empty;
		if (result is not { End: ScriptProcessEnd.Exited, ExitCode: 0 }
		    || !int.TryParse(version.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major))
		{
			throw NoSdk();
		}

		return major >= FirstSdk
			? dotnet
			: throw Failure("sdk.old", $"Scripts need the .NET SDK {FirstSdk} or newer. For this folder it is {version}.");

		static ProfileException NoSdk() => Failure("sdk.missing",
			$"Importing a script needs the .NET SDK {FirstSdk} or newer. Install it from https://dotnet.microsoft.com.");
	}

	/// <summary>Passes on what the build prints, but not more often than a person can read.</summary>
	private static Action<string> BuildLines(Action<string, string?> progress)
	{
		var last = 0L;
		return line =>
		{
			var now = Environment.TickCount64;
			var text = ProjectSuffix().Replace(line, string.Empty).Trim();
			if (text.Length == 0 || now - Volatile.Read(ref last) < 150)
			{
				return;
			}

			Volatile.Write(ref last, now);
			progress(IScriptImporter.Building, text.Length > 300 ? text[..300] : text);
		};
	}

	/// <param name="folder">For everything that the build writes.</param>
	/// <param name="offers">Whether a script that doesn't compile is offered the version of this app.</param>
	/// <returns>The program's .dll.</returns>
	private async Task<string> BuildAsync(string dotnet, string path, string folder, bool offers, Action<string>? onLine, CancellationToken cancellation)
	{
		ScriptLibrary library;
		try
		{
			library = await updater.LibraryAsync(path, cancellation).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Failure("script.missing", exception.Message);
		}

		var targets = Path.Combine(folder, "import.targets");
		var report = Path.Combine(folder, "report.txt");
		await File.WriteAllTextAsync(targets, Targets(library, updater.FolderOf), cancellation).ConfigureAwait(false);
		var result = await processes.RunAsync(new()
		{
			File = dotnet,
			Arguments =
			[
				"build", path, "--nologo",
				// Without this, the build leaves a compiler process behind that waits for the next one.
				// Nothing for MSBuild's own switches here, such as -nodeReuse: with one of those the SDK
				// takes the script for a project file (MSB4025). The runner's environment turns node reuse off.
				"-p:UseSharedCompilation=false",
				$"-p:CustomAfterMicrosoftCommonTargets={targets}", $"-p:SharpSticksImportReport={report}",
				// Also for the projects that the script names.
				"-p:UseArtifactsOutput=true", $"-p:ArtifactsPath={Path.Combine(folder, "a")}",
			],
			Environment = OwnFolders(folder),
			Folder = Path.GetDirectoryName(path)!,
			Timeout = _BuildTimeout,
			OnLine = onLine,
		}, cancellation).ConfigureAwait(false);

		if (result.End == ScriptProcessEnd.TimedOut)
		{
			throw Failure("script.build-timeout", $"The script was not built within {_BuildTimeout.TotalMinutes:0} minutes.");
		}

		if (result.ExitCode != 0)
		{
			throw await NotBuiltAsync(path, result, offers, cancellation).ConfigureAwait(false);
		}

		return File.Exists(report) && (await File.ReadAllLinesAsync(report, cancellation).ConfigureAwait(false)) is [{ Length: > 0 } program, ..]
			? program
			: throw Failure("script.build", "The script was built, but the SDK didn’t say where, so it was not run.");
	}

	private async Task<ProfileException> NotBuiltAsync(string path, ScriptProcessResult result, bool offers, CancellationToken cancellation)
	{
		// Only a warning, but the compiler errors that follow from it say nothing about the reason.
		if (MixedVersions(result) is { Length: > 0 } mixed)
		{
			return Failure("script.versions", "The script’s SharpSticks packages resolve to different versions:\n" + mixed);
		}

		var errors = BuildErrors(result);
		if (errors.Contains(ExportLibrary, StringComparison.OrdinalIgnoreCase))
		{
			return Failure("script.library",
				$"To read a script, this app needs its package {ExportLibrary} {updater.Version}. It is neither in the app’s folder for packages nor on nuget.org.\n{errors}");
		}

		if (!errors.Contains("error CS", StringComparison.Ordinal))
		{
			return Failure("script.build", "The script can’t be built.\n" + errors);
		}

		// The script may still compile with the version it names, so the errors need an explanation.
		var problem = Failure("script.build", $"The script can’t be built with SharpSticks {updater.Version}, the version of this app.\n{errors}");
		try
		{
			return offers && await updater.FindAsync(path, cancellation).ConfigureAwait(false) is { } update ? new OldScriptException(problem.Problems[0], update) : problem;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProfileException)
		{
			// The errors are what matters. They only come without the offer.
			return problem;
		}
	}

	/// <summary>
	/// The SDK keeps what it needs to skip a build of a script next to the user's temporary files, and would mix up this
	/// build with the script's own. NuGet's folders stay where they are.
	/// </summary>
	private static ImmutableArray<(string Name, string Value)> OwnFolders(string folder) => OperatingSystem.IsWindows()
		? [("TEMP", folder), ("TMP", folder), Kept("NUGET_SCRATCH", Path.Combine(Path.GetTempPath(), "NuGetScratch"))]
		:
		[
			("XDG_DATA_HOME", folder),
			Kept("NUGET_HTTP_CACHE_PATH", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NuGet", "http-cache")),
		];

	private static (string Name, string Value) Kept(string name, string value) =>
		(name, Environment.GetEnvironmentVariable(name) is { Length: > 0 } other ? other : value);

	/// <summary>Read by MSBuild after everything that the script says, and by the projects that it names.</summary>
	/// <remarks>Whatever the script gets the other library from in spite of this, <see cref="CheckProgram"/> finds it.</remarks>
	internal static string Targets(ScriptLibrary library, Func<string, string, string?>? folderOf)
	{
		var version = $"[{library.Version}]";
		var items = new StringBuilder();
		foreach (var project in library.Projects)
		{
			items.Append($"\n    <ProjectReference Remove=\"{Escape(project.Path)}\"/>");
		}

		foreach (var id in library.Packages.Where(static id => !IsReplaced(id)))
		{
			if (LibraryPackages.FirstOwnVersion(id) is { } first)
			{
				items.Append($"\n    <PackageReference Update=\"{id}\" Version=\"[{first}]\" Condition=\"'$(ManagePackageVersionsCentrally)' != 'true'\"/>");
				items.Append($"\n    <PackageReference Update=\"{id}\" VersionOverride=\"[{first}]\" Condition=\"'$(ManagePackageVersionsCentrally)' == 'true'\"/>");
				continue;
			}

			items.Append(library.Projects.Any(project => project.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
				? $"\n    <PackageReference Include=\"{id}\" {Exactly}/>"
				: $"\n    <PackageReference Update=\"{id}\" {Exactly}/>");
		}

		string[] folders = [..library.Packages.Append(ExportLibrary).Select(id => folderOf?.Invoke(id, LibraryPackages.FirstOwnVersion(id) ?? library.Version)).OfType<string>().Distinct()];
		var isMissing = library.Projects.Any(static project => IsReplaced(project.Id)) ? "true" : "false";
		return
			$"""
			<Project>
			  <PropertyGroup>
			    <RestoreAdditionalProjectSources>$(RestoreAdditionalProjectSources){string.Concat(folders.Select(static folder => ";" + Escape(folder)))}</RestoreAdditionalProjectSources>
			    <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
			    <NoAutoProps>true</NoAutoProps>
			    <_SharpSticksVersion>{version}</_SharpSticksVersion>
			    <_SharpSticksOverride Condition="'$(ManagePackageVersionsCentrally)' == 'true'">$(_SharpSticksVersion)</_SharpSticksOverride>
			    <_SharpSticksVersion Condition="'$(ManagePackageVersionsCentrally)' == 'true'"></_SharpSticksVersion>
			    <_SharpSticksIsMissing Condition="'$(FileBasedProgram)' == 'true'">{isMissing}</_SharpSticksIsMissing>
			  </PropertyGroup>
			  <ItemGroup>
			    <_SharpSticksReplaced Include="@(PackageReference->WithMetadataValue('Identity', 'SharpSticks.Editor'));@(PackageReference->WithMetadataValue('Identity', '{Library}'))"/>
			    <PackageReference Remove="SharpSticks.Editor;{Library};{ExportLibrary}"/>{items}
			    <PackageReference Include="{ExportLibrary}" {Exactly} Condition="'@(_SharpSticksReplaced)' != '' or '$(_SharpSticksIsMissing)' == 'true'"/>
			  </ItemGroup>
			  <Target Name="SharpSticksImportReport" AfterTargets="Build" Condition="'$(FileBasedProgram)' == 'true'">
			    <WriteLinesToFile File="$(SharpSticksImportReport)" Lines="$(TargetPath)" Overwrite="true"/>
			  </Target>
			</Project>
			""";

		static bool IsReplaced(string id) => id.ToLowerInvariant() is "sharpsticks.editor" or "sharpsticks.console" or "sharpsticks.scriptexport";

		static string Escape(string text)
		{
			var escaped = new StringBuilder();
			foreach (var character in text)
			{
				escaped.Append("%$@'();?*".Contains(character) ? $"%{(int)character:X2}" : character);
			}

			return SecurityElement.Escape(escaped.ToString());
		}
	}

	private const string Exactly = "Version=\"$(_SharpSticksVersion)\" VersionOverride=\"$(_SharpSticksOverride)\"";

	/// <summary>NuGet's words about each SharpSticks package that it took in another version than asked for.</summary>
	private static string MixedVersions(ScriptProcessResult result) => string.Join('\n',
		result.Output.Concat(result.Errors)
			.Select(static line => OtherVersion().Match(ProjectSuffix().Replace(line, string.Empty)))
			.Where(static match => match.Success)
			.Select(static match => match.Groups[1].Value.Trim())
			.Distinct()
			.Take(8));

	[GeneratedRegex(@"\bNU1603: (.*\bdepends on SharpSticks\..*)", RegexOptions.IgnoreCase)]
	private static partial Regex OtherVersion();

	/// <summary>The compiler's errors, each once and without the project's path; everything if there are none.</summary>
	internal static string BuildErrors(ScriptProcessResult result)
	{
		const int most = 8;
		string[] all = [..result.Output, ..result.Errors];
		string[] errors =
		[
			..all.Where(static line => line.Contains(": error ", StringComparison.Ordinal) || line.StartsWith("error", StringComparison.OrdinalIgnoreCase))
				.Select(static line => ProjectSuffix().Replace(line, string.Empty).Trim())
				.Distinct(),
		];
		if (errors.Length == 0)
		{
			return string.Join('\n', all.Where(static line => line.Trim().Length > 0).TakeLast(most));
		}

		return string.Join('\n', errors.Take(most)) + (errors.Length > most ? $"\nand {errors.Length - most} more" : string.Empty);
	}

	[GeneratedRegex(@"\s*\[[^\[\]]*proj\]\s*$")]
	private static partial Regex ProjectSuffix();

	/// <summary>Also a .DLL on Linux, where the pattern would look at the case.</summary>
	private static readonly EnumerationOptions _AllLibraries = new() { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0, IgnoreInaccessible = false };

	/// <summary>Refuses a program that has the library with which it could start its profile, or not the one that writes it.</summary>
	/// <param name="program">Its .dll. Only read.</param>
	internal static void CheckProgram(string program)
	{
		try
		{
			var folder = Path.GetDirectoryName(program)!;
			var settings = Path.ChangeExtension(program, ".deps.json");
			var (_, used) = Read(program);
			if (Directory.EnumerateFiles(folder, "*.dll", _AllLibraries).Any(static file => Is(Path.GetFileNameWithoutExtension(file), Library))
			    || used.Any(static name => Is(name, Library))
			    || File.Exists(settings) && File.ReadAllText(settings).Contains($"\"{Library}/", StringComparison.OrdinalIgnoreCase))
			{
				throw Failure("script.library",
					$"The build of the script still has {Library}, with which it could start its profile, so it was not run. Another package or a file such as Directory.Build.targets brings it in.");
			}

			if (!used.Any(static name => Is(name, ExportLibrary)))
			{
				throw Failure("script.library", "The script doesn’t call BuildAndRunAsConsole of the SharpSticks library, so it can’t export its setup. It was not run.");
			}

			if (!Is(Read(Path.Combine(folder, ExportLibrary + ".dll")).Name, ExportLibrary))
			{
				throw Failure("script.library", $"The build of the script has another file in place of {ExportLibrary}, so it was not run.");
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BadImageFormatException)
		{
			throw Failure("script.library", $"The built script can’t be checked, so it was not run: {exception.Message}");
		}

		static bool Is(string name, string other) => name.Equals(other, StringComparison.OrdinalIgnoreCase);

		static (string Name, ImmutableArray<string> Used) Read(string file)
		{
			using var stream = File.OpenRead(file);
			using var image = new PEReader(stream);
			var metadata = image.GetMetadataReader();
			return (metadata.GetString(metadata.GetAssemblyDefinition().Name),
				[..metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))]);
		}
	}

	private async Task<string> RunExportAsync(string dotnet, string path, string program, CancellationToken cancellation)
	{
		// The program itself and not "dotnet run", which could build again: only what was checked may run.
		var result = await processes.RunAsync(new()
		{
			File = dotnet,
			// The words change nothing here. Should the other library run in spite of the check, it refuses to start with them.
			Arguments = [program, "export", "-"],
			Folder = Path.GetDirectoryName(path)!,
			Timeout = _ExportTimeout,
			StopWhen = IsRunningMessage,
		}, cancellation).ConfigureAwait(false);

		switch (result.End)
		{
			case ScriptProcessEnd.Stopped:
				throw Failure("script.started", "The script started its profile instead of exporting it. It was stopped at once.");
			case ScriptProcessEnd.TimedOut:
				throw Failure("script.export-timeout",
					$"The script did not finish within {_ExportTimeout.TotalSeconds:0} seconds and was stopped.");
		}

		if (result.ExitCode is not (ExportComplete or ExportIncomplete))
		{
			var why = string.Join('\n', result.Errors.Where(static line => line.Trim().Length > 0).TakeLast(8));
			throw Failure("script.export", "The script can’t export its setup.\n" + (why.Length > 0 ? why : $"It ended with code {result.ExitCode}."));
		}

		return FindProfile(result.Output)
		       ?? throw Failure("script.export", "The script ended without exporting a setup.");
	}

	/// <summary>What ConsoleExtensions.RunAsConsole prints when a profile starts.</summary>
	internal static bool IsRunningMessage(string line) =>
		line.StartsWith("Running ", StringComparison.Ordinal) && line.EndsWith("Press Ctrl+C to stop.", StringComparison.Ordinal);

	/// <summary>
	/// The profile in the output. The script may print something itself, before and after it. The
	/// profile is indented, so only its first and last line are a single brace.
	/// </summary>
	internal static string? FindProfile(ImmutableArray<string> output)
	{
		var start = output.LastIndexOf("{");
		var end = start < 0 ? -1 : output.IndexOf("}", start);
		return end < 0 ? null : string.Join('\n', output[start..(end + 1)]);
	}

	private static ProfileException Failure(string code, string message) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error,
		Code = code,
		Path = string.Empty,
		Message = message,
	});
}
