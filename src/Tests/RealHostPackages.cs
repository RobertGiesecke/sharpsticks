using System.Collections.Immutable;
using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>The tests that build real programs. They share the packages, and never run beside other tests, because they set NUGET_PACKAGES for the whole process.</summary>
[CollectionDefinition(nameof(RealBuildCollection), DisableParallelization = true)]
public sealed class RealBuildCollection : ICollectionFixture<RealHostPackages>;

/// <summary>This repository as packages, for all tests of <see cref="RealBuildCollection"/>. It is packed once, when the first of them asks.</summary>
/// <remarks>
/// SHARPSTICKS_TEST_PACKAGES names a folder to keep the packages in, to try something again in less time. If all of them
/// are there already, nothing is packed, also if the code has changed since: a run that counts goes without it.
/// </remarks>
public sealed class RealHostPackages : IDisposable
{
	public const string Version = "0.0.1-hosttest";
	private static readonly TimeSpan _Patience = FromMinutes(6);

	/// <summary>All that a program, the user's code or an example needs, each after those that it uses.</summary>
	private static readonly ImmutableArray<string> _Projects =
	[
		"Shared", "InputSynthesis", "InputAbstractions", "OutputAbstractions", "Config", "Profiles", "Generators",
		"InputSynthesis.Windows", "InputSynthesis.Linux", "LinuxNative", "LinuxInput", "LinuxOutput", "DirectInput", "VJoy",
		"PlatformInput", "PlatformOutput", "PlatformDefaults", "Console", "Editor", "ScriptExport",
		"Overlay.WireProtocol", "Overlay.WebSockets", "Overlay.Integration",
	];

	// A space and other characters that a user's folder can have.
	private readonly string _Home = Path.Combine(Path.GetTempPath(), $"sharpsticks packs ü {Guid.NewGuid():N}"[..30]);
	private readonly Lazy<Task> _Packed;

	public RealHostPackages()
	{
		Folder = Environment.GetEnvironmentVariable("SHARPSTICKS_TEST_PACKAGES") is { Length: > 0 } kept ? Path.GetFullPath(kept) : Path.Combine(_Home, "packages");
		_Packed = new(PackAllAsync);
	}

	/// <summary>A test that adds packages takes a copy of it.</summary>
	public string Folder { get; }

	/// <summary>For the tests that only read our packages.</summary>
	public string NuGetCache => Path.Combine(_Home, "nuget");

	public Task PackAsync() => _Packed.Value;

	public void Dispose()
	{
		if (Directory.Exists(_Home))
		{
			Directory.Delete(_Home, recursive: true);
		}
	}

	private async Task PackAllAsync()
	{
		if (_Projects.All(name => File.Exists(Path.Combine(Folder, $"SharpSticks.{name}.{Version}.nupkg"))))
		{
			return;
		}

		Directory.CreateDirectory(Folder);
		// Before the first restore, or that would use the package folder of whoever runs this.
		Environment.SetEnvironmentVariable("NUGET_PACKAGES", NuGetCache);
		var processes = new ScriptProcessRunner();
		var dotnet = processes.FindDotnet()!;
		var artifacts = Path.Combine(_Home, "artifacts");
		foreach (var name in _Projects)
		{
			var project = Path.Combine(RepositoryFolder.Path, "src", name, name + ".csproj");
			if (name is "Console" or "Editor" or "ScriptExport" or "Overlay.Integration")
			{
				// Its global usings come from a file that a build writes, for the next one. A new checkout doesn't have it, and another one can have an old one.
				await RunAsync(name, "msbuild", project, "-restore", "-t:GenerateBuildTransitiveProps", "-p:TargetFramework=net11.0", "-p:BuildProjectReferences=false",
					"-p:Configuration=Release", "-nologo", "-v:q", "-tl:off", "-nodeReuse:false", $"-p:ArtifactsPath={artifacts}");
			}

			// One at a time: the two frameworks of a project write the same props file.
			await RunAsync(name, "pack", project, "-c", "Release", "--nologo", "-v:q", "-tl:off", "-nodeReuse:false", "-m:1",
				"-p:UseSharedCompilation=false", $"-p:MinVerVersionOverride={Version}", "--artifacts-path", artifacts, "-o", Folder);
		}

		async Task RunAsync(string name, params ImmutableArray<string> arguments)
		{
			var result = await processes.RunAsync(new() { File = dotnet, Folder = RepositoryFolder.Path, Timeout = _Patience, Arguments = arguments }, CancellationToken.None);
			Assert.True(result.ExitCode == 0, name + Environment.NewLine + string.Join(Environment.NewLine, result.Output.TakeLast(15)));
		}
	}
}
