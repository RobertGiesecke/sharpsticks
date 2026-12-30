using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>What a build has made of a script.</summary>
/// <param name="AssetsFile">NuGet's list of the packages it was built with (project.assets.json).</param>
/// <param name="Program">The program's .dll.</param>
internal sealed record BuiltScript(string AssetsFile, string Program);

/// <summary>
/// Gets the setup of a C# script: finds the .NET SDK, builds the script, checks that its library knows
/// the export, and runs the export.
/// </summary>
/// <remarks>
/// The danger is a script that starts instead of exporting: it would take the output devices of a running
/// game. Three things prevent that. The text has to call BuildAndRunAsConsole and must not start a runtime
/// itself. The library that was built in has to have the export; this is read from the .dll without running
/// it. And the process is killed as soon as it says that it runs.
/// </remarks>
internal sealed partial class ScriptImporter(IScriptProcessRunner processes, ScriptUpdater updater) : IScriptImporter
{
	/// <summary>The first SDK that builds a single .cs file.</summary>
	private const int FirstSdk = 10;

	private const string Library = "SharpSticks.Console";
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
				$"{exception.Message}\n\n{Path.GetFileName(path)} was changed to SharpSticks {update} before this. To undo that, delete its new #: lines and remove the // in front of the old lines.");
		}

		async Task<string> BuildAndExportAsync()
		{
			var built = await BuildAsync(dotnet, path, update is not null, BuildLines(progress), cancellation).ConfigureAwait(false);
			await CheckLibraryAsync(built, path, cancellation).ConfigureAwait(false);
			progress(IScriptImporter.Exporting, null);
			return await RunExportAsync(dotnet, path, built, cancellation).ConfigureAwait(false);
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
			$"Importing a script needs the .NET SDK {FirstSdk} or newer. Install it from https://dotnet.microsoft.com, or export the script on another PC and import the JSON file.");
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

	/// <param name="restoreAgain">After an update. NuGet can otherwise keep some of the old versions.</param>
	internal async Task<BuiltScript> BuildAsync(string dotnet, string path, bool restoreAgain, Action<string>? onLine, CancellationToken cancellation)
	{
		var folder = Directory.CreateTempSubdirectory("sharpsticks-import-").FullName;
		try
		{
			// The SDK chooses the folder it builds a script in. This target makes the build tell where that is.
			var targets = Path.Combine(folder, "report.targets");
			var report = Path.Combine(folder, "report.txt");
			await File.WriteAllTextAsync(targets,
				"""
				<Project>
				  <Target Name="SharpSticksImportReport" AfterTargets="Build">
				    <WriteLinesToFile File="$(SharpSticksImportReport)" Lines="$(ProjectAssetsFile);$(TargetPath)" Overwrite="true"/>
				  </Target>
				</Project>
				""", cancellation).ConfigureAwait(false);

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
					..restoreAgain ? ["-p:RestoreForce=true"] : (ReadOnlySpan<string>)[],
				],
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
				// Only a warning, but the compiler errors that follow from it say nothing about the reason.
				if (MixedVersions(result) is { Length: > 0 } mixed)
				{
					throw Failure("script.versions", "The script’s SharpSticks packages resolve to different versions:\n" + mixed);
				}

				throw Failure("script.build", "The script can’t be built.\n" + BuildErrors(result));
			}

			var lines = File.Exists(report) ? await File.ReadAllLinesAsync(report, cancellation).ConfigureAwait(false) : [];
			return lines is [{ Length: > 0 } assets, { Length: > 0 } program, ..]
				? new(assets, program)
				: throw Failure("script.build", "The script was built, but the SDK didn’t say where. Export it by hand and import the JSON file.");
		}
		finally
		{
			try
			{
				Directory.Delete(folder, recursive: true);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// Only a small file in the temporary folder.
			}
		}
	}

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

	/// <summary>Refuses a library without the export: it would ignore the word and start the profile.</summary>
	/// <exception cref="OldScriptException">As above, and there is a version that has it.</exception>
	private async Task CheckLibraryAsync(BuiltScript built, string path, CancellationToken cancellation)
	{
		string? version;
		try
		{
			version = LibraryVersion(File.ReadAllText(built.AssetsFile));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw Failure("script.library", $"The packages of the script can’t be read: {exception.Message}");
		}

		if (version is null)
		{
			throw Failure("script.library", $"The script doesn’t use the package {Library}, so it can’t export its setup.");
		}

		// Not decided by the version: no release has the export yet, and the versions of test builds
		// ("debug19", "preview.3") don't sort by age. The .dll is exactly what is going to run.
		if (!KnowsExport(Path.Combine(Path.GetDirectoryName(built.Program)!, Library + ".dll")))
		{
			var message = IsProject(built.AssetsFile)
				? $"The script uses the library’s source through a #:project line, and that source can’t export a setup yet. It would start the profile instead, so it was not run. Replace the #:project line by a #:package line with a version that can export, or update that source."
				: $"The script uses {Library} {version}, which can’t export a setup yet. It would start the profile instead, so it was not run. Use a newer version in the script.";
			throw await OldLibraryAsync(path, message, cancellation).ConfigureAwait(false);
		}
	}

	private async Task<ProfileException> OldLibraryAsync(string path, string message, CancellationToken cancellation)
	{
		const string code = "script.library-old";
		try
		{
			var found = await updater.FindAsync(path, cancellation).ConfigureAwait(false);
			return found.Update is { } update
				? new OldScriptException(Failure(code, message).Problems[0], update)
				: Failure(code, found.Missing is { } missing ? $"{message} {missing}" : message);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// The refusal is what matters. It only comes without the offer.
			return Failure(code, message);
		}
	}

	/// <summary>Whether the library comes from a project next to the script and not from a package.</summary>
	private static bool IsProject(string assetsFile)
	{
		try
		{
			using var document = JsonDocument.Parse(File.ReadAllText(assetsFile));
			return document.RootElement.GetProperty("libraries").EnumerateObject().Any(static library =>
				library.Name.StartsWith(Library + "/", StringComparison.OrdinalIgnoreCase)
				&& library.Value.TryGetProperty("type", out var type) && type.ValueEquals("project"));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
		{
			return false;
		}
	}

	/// <summary>The version of the library in a project.assets.json, or null if it isn't there.</summary>
	internal static string? LibraryVersion(string assets)
	{
		using var document = JsonDocument.Parse(assets);
		if (document.RootElement.ValueKind != JsonValueKind.Object
		    || !document.RootElement.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		foreach (var library in libraries.EnumerateObject())
		{
			if (library.Name.Split('/') is [var name, var version] && name.Equals(Library, StringComparison.OrdinalIgnoreCase))
			{
				return version;
			}
		}

		return null;
	}

	/// <summary>Whether the .dll calls ExportCommand.Run, as BuildAndRunAsConsole does since it knows the export. Only reads the file.</summary>
	internal static bool KnowsExport(string library)
	{
		try
		{
			using var stream = File.OpenRead(library);
			using var file = new PEReader(stream);
			if (!file.HasMetadata)
			{
				return false;
			}

			var metadata = file.GetMetadataReader();
			foreach (var handle in metadata.MemberReferences)
			{
				var member = metadata.GetMemberReference(handle);
				if (member.Parent.Kind != HandleKind.TypeReference || !metadata.StringComparer.Equals(member.Name, "Run"))
				{
					continue;
				}

				var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
				if (metadata.StringComparer.Equals(type.Name, "ExportCommand")
				    && metadata.StringComparer.Equals(type.Namespace, "SharpSticks.Profiles"))
				{
					return true;
				}
			}

			return false;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BadImageFormatException)
		{
			return false;
		}
	}

	internal async Task<string> RunExportAsync(string dotnet, string path, BuiltScript built, CancellationToken cancellation)
	{
		// The program itself and not "dotnet run", which could build again: only what was checked may run.
		var result = await processes.RunAsync(new()
		{
			File = dotnet,
			Arguments = [built.Program, "export", "-"],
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
