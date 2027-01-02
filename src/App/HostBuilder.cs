using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

internal sealed record HostBuildResult
{
	/// <summary>The folder of the finished program. Null if the build failed.</summary>
	public string? Folder { get; init; }

	/// <summary>Stands for what a build of the user's code has made.</summary>
	public string? Output { get; init; }

	public ImmutableArray<CustomBuildError> Errors { get; init; } = [];
}

/// <summary>
/// Runs the .NET SDK. It packs the user's code, and builds <see cref="HostProject"/>s and keeps the finished
/// programs by the hash of their content.
/// </summary>
/// <param name="project">Writes the project.</param>
/// <param name="cache">The folder for all of this. Everything in it can be deleted.</param>
/// <param name="customRoot">The files in errors are relative to it.</param>
/// <param name="processes">Runs dotnet.</param>
internal sealed partial class HostBuilder(HostProject project, string cache, string customRoot, IScriptProcessRunner processes)
{
	private const int ProgramsToKeep = 10;
	private const int MaxErrors = 50;
	private static readonly TimeSpan _BuildTimeout = TimeSpan.FromMinutes(5);

	/// <summary>Compiling ahead of time takes longer, and it has to share the PC.</summary>
	private static readonly TimeSpan _BackgroundTimeout = TimeSpan.FromMinutes(20);

	private static readonly TimeSpan _LockTimeout = TimeSpan.FromMinutes(5);

	/// <summary>How long a folder of builds stays without a build in it.</summary>
	private static readonly TimeSpan _WorkLifetime = TimeSpan.FromDays(7);

	public string FolderOf(string hash) => Path.Combine(cache, "programs", hash);

	/// <param name="packages">What to build in.</param>
	/// <param name="hash">Their <see cref="HostProject.ContentHash"/>.</param>
	/// <param name="cancellation">Leaves nothing half-finished behind.</param>
	public Task<HostBuildResult> BuildAsync(ImmutableArray<PackageDto> packages, string hash, CancellationToken cancellation) =>
		InAsync(HostProject.Key(packages), cancellation, async work =>
		{
			if (Directory.Exists(FolderOf(hash)))
			{
				// Another process of the app was faster.
				return new() { Folder = FolderOf(hash) };
			}

			foreach (var (name, text) in project.Files(packages))
			{
				WriteIfDifferent(Path.Combine(work, name), text);
			}

			if (await RunAsync(work, "build", HostProject.ProjectFile, [], cancellation).ConfigureAwait(false) is { } failed)
			{
				return failed;
			}

			Publish(Path.Combine(work, HostProject.OutputFolder), FolderOf(hash));
			DeleteOld(Path.Combine(cache, "programs"));
			return new() { Folder = FolderOf(hash) };
		});

	/// <summary>Makes a program with a profile in it. Nobody waits for it.</summary>
	/// <param name="packages">What to build in.</param>
	/// <param name="profile">The text of the whole profile.</param>
	/// <param name="isNative">See <see cref="HostProject.VersionFiles"/>.</param>
	/// <param name="takeAsync">Gets the folder with the program. It is gone afterwards.</param>
	/// <param name="cancellation">Leaves nothing half-finished behind.</param>
	public Task<HostBuildResult> BuildVersionAsync(ImmutableArray<PackageDto> packages, string profile, bool isNative, Func<string, Task> takeAsync,
		CancellationToken cancellation) =>
		InAsync($"version-{(isNative ? "native-" : string.Empty)}{HostProject.Key(packages)}", cancellation, async work =>
		{
			foreach (var (name, text) in project.VersionFiles(packages, profile, isNative))
			{
				WriteIfDifferent(Path.Combine(work, name), text);
			}

			var output = Path.Combine(work, $"program-{Guid.NewGuid():N}");
			try
			{
				if (await RunAsync(work, "publish", HostProject.ProjectFile, ["-o", output], cancellation, isBackground: true).ConfigureAwait(false) is { } failed)
				{
					return failed;
				}

				await takeAsync(output).ConfigureAwait(false);
				return new();
			}
			finally
			{
				if (Directory.Exists(output))
				{
					Directory.Delete(output, recursive: true);
				}
			}
		});

	/// <summary>Builds the user's code, without the version that a package of it would get.</summary>
	/// <returns>With the <see cref="HostBuildResult.Output"/>.</returns>
	public Task<HostBuildResult> BuildSourceAsync(CodeSolution solution, CancellationToken cancellation) =>
		InAsync(WorkOf(solution), cancellation, async work =>
		{
			var bin = Path.Combine(work, "bin");
			if (Directory.Exists(bin))
			{
				// What an older build has left there would count as made by this one.
				Directory.Delete(bin, recursive: true);
			}

			// Another commit or another path of the symbols isn't other code.
			var failed = await RunAsync(work, "build", CustomCode.ProjectOf(solution.Folder),
				["-p:DebugType=none", "-p:IncludeSourceRevisionInInformationalVersion=false"], cancellation).ConfigureAwait(false);
			return failed ?? new() { Output = HostProject.OutputHash(bin, CustomCode.ProjectOf(solution.Folder)) };
		});

	/// <summary>Packs the user's code.</summary>
	/// <param name="solution">Where it is.</param>
	/// <param name="version">Of the package.</param>
	/// <param name="isDebug">For this PC only: the package knows the lines of the code, for the errors that the editor shows.</param>
	/// <param name="take">Gets the folder with the package. It is gone afterwards.</param>
	/// <param name="cancellation">Leaves nothing half-finished behind.</param>
	public Task<HostBuildResult> PackSourceAsync(CodeSolution solution, string version, bool isDebug, Action<string> take, CancellationToken cancellation) =>
		InAsync(WorkOf(solution), cancellation, async work =>
		{
			var output = Path.Combine(work, $"package-{Guid.NewGuid():N}");
			try
			{
				string[] symbols = isDebug ? ["-p:DebugType=embedded"] : [];
				if (await RunAsync(work, "pack", CustomCode.ProjectOf(solution.Folder),
					    [..symbols, $"-p:Version={version}", $"-p:PackageVersion={version}", "-o", output], cancellation).ConfigureAwait(false) is { } failed)
				{
					return failed;
				}

				take(output);
				return new();
			}
			finally
			{
				if (Directory.Exists(output))
				{
					Directory.Delete(output, recursive: true);
				}
			}
		});

	/// <summary>Packs a .cs file with nothing but classes.</summary>
	/// <param name="path">The file.</param>
	/// <param name="id">Of the package.</param>
	/// <param name="version">Of the package.</param>
	/// <param name="take">Gets the folder with the package. It is gone afterwards.</param>
	/// <param name="cancellation">Leaves nothing half-finished behind.</param>
	public Task<HostBuildResult> PackScriptAsync(string path, string id, string version, Action<string> take, CancellationToken cancellation) =>
		InAsync($"script-{HostProject.Key([new() { Id = id, Version = string.Empty }])}", cancellation, async work =>
		{
			if (processes.FindDotnet() is not { } dotnet)
			{
				return NoSdk();
			}

			var targets = Path.Combine(work, "script.targets");
			WriteIfDifferent(targets, ScriptTargets(Path.GetFileName(path)));
			var output = Path.Combine(work, $"package-{Guid.NewGuid():N}");
			try
			{
				var result = await processes.RunAsync(new()
				{
					File = dotnet,
					// Its global.json and NuGet.Config count.
					Folder = Path.GetDirectoryName(path)!,
					Timeout = _BuildTimeout,
					Arguments =
					[
						// No switches of MSBuild itself: with one of those, the SDK takes the script for a project file (see ScriptImporter).
						"pack", path, "-c", "Release", "--nologo", "-p:UseSharedCompilation=false", $"-p:CustomAfterMicrosoftCommonTargets={targets}",
						$"-p:ArtifactsPath={Path.Combine(work, "artifacts")}",
						"-p:OutputType=Library", "-p:PackAsTool=false", "-p:PublishAot=false", "-p:IsPackable=true", "-p:DebugType=none",
						"-p:IncludeSourceRevisionInInformationalVersion=false",
						$"-p:PackageId={id}", $"-p:AssemblyName={id}", $"-p:Version={version}", $"-p:PackageVersion={version}", "-o", output,
					],
				}, cancellation).ConfigureAwait(false);
				if (Failure(result, Path.GetDirectoryName(path)!, _BuildTimeout) is { } failed)
				{
					return failed;
				}

				take(output);
				return new();
			}
			finally
			{
				if (Directory.Exists(output))
				{
					Directory.Delete(output, recursive: true);
				}
			}
		});

	/// <summary>Says in the package what the Extensions project of a solution says itself, see <see cref="CustomCodeTemplate"/>.</summary>
	private static string ScriptTargets(string file) =>
		$"""
		 <Project>
		   <PropertyGroup>
		     <SharpSticksExtensionPackageId>$(PackageId)</SharpSticksExtensionPackageId>
		     <SharpSticksExtensionPackageVersion>$(PackageVersion)</SharpSticksExtensionPackageVersion>
		   </PropertyGroup>
		   <ItemGroup>
		     <CompilerVisibleProperty Include="SharpSticksExtensionPackageId" />
		     <CompilerVisibleProperty Include="SharpSticksExtensionPackageVersion" />
		   </ItemGroup>
		   <Target Name="DescribeScriptPackage" BeforeTargets="GenerateNuspec">
		     <PropertyGroup>
		       <PackageDescription>Packed from {string.Concat(file.Select(static c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ' ? c : '_'))}.</PackageDescription>
		       <PackageTags>$(PackageTags) {NuGetFeed.Tag}</PackageTags>
		     </PropertyGroup>
		   </Target>
		 </Project>

		 """;

	private static string WorkOf(CodeSolution solution) => $"source-{HostProject.Key([new() { Id = solution.Id, Version = string.Empty }])}";

	/// <returns>Null if it went well.</returns>
	private async Task<HostBuildResult?> RunAsync(string work, string verb, string projectFile, ImmutableArray<string> more, CancellationToken cancellation,
		bool isBackground = false)
	{
		if (processes.FindDotnet() is not { } dotnet)
		{
			return NoSdk();
		}

		// Nothing is written into the user's folder.
		var redirect = Path.Combine(work, HostProject.RedirectFile);
		WriteIfDifferent(redirect, HostProject.Redirect);
		var result = await processes.RunAsync(new()
		{
			File = dotnet,
			Folder = work,
			Timeout = isBackground ? _BackgroundTimeout : _BuildTimeout,
			IsBackground = isBackground,
			Arguments =
			[
				verb, projectFile, "-c", "Release", "--nologo", "-v:q", "-tl:off", "-nodeReuse:false",
				"-p:UseSharedCompilation=false", $"-p:CustomBeforeDirectoryBuildProps={redirect}", ..more,
			],
		}, cancellation).ConfigureAwait(false);
		return Failure(result, customRoot, isBackground ? _BackgroundTimeout : _BuildTimeout);
	}

	private static HostBuildResult NoSdk() => Failed("custom.sdk", "This needs the .NET 11 SDK. Install it from https://dotnet.microsoft.com and try again.");

	/// <param name="result">What dotnet has said.</param>
	/// <param name="root">The files in errors are relative to it.</param>
	/// <param name="timeout">How long it had.</param>
	/// <returns>Null if it went well.</returns>
	private static HostBuildResult? Failure(ScriptProcessResult result, string root, TimeSpan timeout) =>
		result.End == ScriptProcessEnd.TimedOut ? Failed("custom.timeout", $"The build took longer than {timeout.TotalMinutes:0} minutes.")
		: result.ExitCode != 0 ? new() { Errors = ReadErrors([..result.Output, ..result.Errors], root) }
		: null;

	/// <summary>Does something in a folder of the cache while no other process of the app does.</summary>
	private async Task<HostBuildResult> InAsync(string name, CancellationToken cancellation, Func<string, Task<HostBuildResult>> build)
	{
		try
		{
			var work = Path.Combine(cache, "work", name);
			Directory.CreateDirectory(work);
			HostBuildResult built;
			await using (var used = await LockAsync(Path.Combine(work, ".lock"), cancellation).ConfigureAwait(false))
			{
				File.SetLastWriteTimeUtc(used.SafeFileHandle, DateTime.UtcNow);
				built = await build(work).ConfigureAwait(false);
			}

			DeleteUnused(Path.Combine(cache, "work"), DateTime.UtcNow - _WorkLifetime);
			return built;
		}
		catch (ProfileException exception)
		{
			return Failed(exception.Problems[0].Code, exception.Problems[0].Message);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return Failed("custom.folder", $"The program for your own code can’t be stored: {exception.Message}");
		}
	}

	/// <summary>Those used last are deleted last.</summary>
	public void Touch(string hash)
	{
		try
		{
			Directory.SetLastWriteTimeUtc(FolderOf(hash), DateTime.UtcNow);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Then it is only built again sooner than needed.
		}
	}

	private static HostBuildResult Failed(string code, string message) => new() { Errors = [new() { Code = code, Message = message }] };

	/// <summary>Also keeps other processes of the app away, such as <c>sharpsticks editor</c> next to the tray.</summary>
	private static async Task<FileStream> LockAsync(string path, CancellationToken cancellation)
	{
		var since = Stopwatch.GetTimestamp();
		while (true)
		{
			try
			{
				// Another process can have deleted it as unused in between.
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
			}
			catch (IOException) when (Stopwatch.GetElapsedTime(since) < _LockTimeout)
			{
				await Task.Delay(200, cancellation).ConfigureAwait(false);
			}
		}
	}

	// An unchanged file keeps its time, and MSBuild does less.
	private static void WriteIfDifferent(string path, string text)
	{
		if (!File.Exists(path) || File.ReadAllText(path) != text)
		{
			File.WriteAllText(path, text);
		}
	}

	private static void Publish(string from, string to)
	{
		// Copied elsewhere and then moved: a folder that exists is taken as complete.
		var temporary = $"{to}.new-{Guid.NewGuid():N}";
		foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
		{
			var target = Path.Combine(temporary, Path.GetRelativePath(from, file));
			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			File.Copy(file, target);
		}

		Directory.Move(temporary, to);
	}

	/// <summary>
	/// Deletes the folders that nothing was built in for a while. They only make the next build faster, and each list of packages has
	/// one of its own, with more than 100 MB for a native program.
	/// </summary>
	internal static void DeleteUnused(string works, DateTime before)
	{
		foreach (var folder in new DirectoryInfo(works).EnumerateDirectories())
		{
			try
			{
				var key = new FileInfo(Path.Combine(folder.FullName, ".lock"));
				if ((key.Exists ? key.LastWriteTimeUtc : folder.LastWriteTimeUtc) >= before)
				{
					continue;
				}

				// Fails while somebody builds in it.
				using (new FileStream(key.FullName, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
				{
					foreach (var inside in folder.EnumerateFileSystemInfos().Where(static inside => inside.Name != ".lock"))
					{
						if (inside is DirectoryInfo directory)
						{
							directory.Delete(recursive: true);
						}
						else
						{
							inside.Delete();
						}
					}
				}

				folder.Delete(recursive: true);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// Next time.
			}
		}
	}

	private static void DeleteOld(string programs)
	{
		foreach (var folder in new DirectoryInfo(programs).EnumerateDirectories().OrderByDescending(static folder => folder.LastWriteTimeUtc).Skip(ProgramsToKeep))
		{
			try
			{
				// Fails on Windows while the program runs, before anything of it is gone.
				var old = folder.FullName.Contains(".old-", StringComparison.Ordinal) ? folder.FullName : $"{folder.FullName}.old-{Guid.NewGuid():N}";
				if (old != folder.FullName)
				{
					folder.MoveTo(old);
				}

				Directory.Delete(old, recursive: true);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// Next time.
			}
		}
	}

	/// <summary>The errors in the output of a build that failed. At least one.</summary>
	internal static ImmutableArray<CustomBuildError> ReadErrors(IEnumerable<string> output, string customRoot)
	{
		var lines = output.Where(static line => !string.IsNullOrWhiteSpace(line)).ToArray();
		var errors = lines.Select(static line => ErrorLine().Match(line)).Where(static match => match.Success)
			.Select(match => new CustomBuildError
			{
				File = RelativeFile(match.Groups["file"].Value.Trim(), customRoot),
				Line = Number(match.Groups["line"]),
				Column = Number(match.Groups["column"]),
				Code = match.Groups["code"].Value,
				Message = match.Groups["message"].Value.Trim(),
			})
			// A place in a file that isn't the user's helps nobody.
			.Select(static error => error.File is null ? error with { Line = null, Column = null } : error)
			.Distinct().Take(MaxErrors).ToImmutableArray();
		return errors.IsEmpty
			? [new() { Code = CustomBuildReport.FailedCode, Message = $"The build failed. {string.Join(' ', lines.TakeLast(3)).Trim()}" }]
			: errors;
	}

	/// <summary>With slashes. Null for a file that isn't the user's.</summary>
	internal static string? RelativeFile(string file, string customRoot)
	{
		if (!Path.IsPathFullyQualified(file))
		{
			return null;
		}

		var relative = Path.GetRelativePath(customRoot, file);
		return Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal) ? null : relative.Replace('\\', '/');
	}

	private static int? Number(Group group) => int.TryParse(group.Value, CultureInfo.InvariantCulture, out var number) ? number : null;

	// "C:\a\File.cs(12,9): error CS0103: Text [C:\a\a.csproj]", "C:\a\a.csproj : error NU1101: Text" and "MSBUILD : error MSB1009: Text".
	[GeneratedRegex(@"^\s*(?<file>[^|]*?)\s*(\((?<line>\d+)(,(?<column>\d+))?(,\d+,\d+)?\))?\s*:\s*error\s+(?<code>[A-Za-z]+\d+)\s*:\s*(?<message>.*?)(\s*\[[^\[\]]*proj[^\[\]]*\])?\s*$")]
	private static partial Regex ErrorLine();
}
