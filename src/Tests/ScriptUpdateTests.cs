using System.Text;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Changing a script to a library that can export. The packages are folders made here, and nothing is built or run.</summary>
public sealed class ScriptUpdateTests : IDisposable
{
	private const string New = "0.1.0-debug20";
	private const string Code = "ConsoleExtensions.BuildAndRunAsConsole(new() { });";

	private static readonly string _Exporting = typeof(ScriptUpdateTests).Assembly.Location;
	private static readonly string _NotExporting = typeof(ProfileDocument).Assembly.Location;

	private readonly string _Root = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _Packages;
	private readonly string _Script;
	private readonly ScriptUpdater _Updater;

	public ScriptUpdateTests()
	{
		_Packages = Path.Combine(_Root, "packages");
		_Script = Path.Combine(_Root, "scripts", "my setup.cs");
		Directory.CreateDirectory(Path.GetDirectoryName(_Script)!);
		_Updater = new(_Packages);
		Install("0.1.0-preview.3", _NotExporting, days: 5, "editor", "overlay.integration");
		Install(New, _Exporting, days: 1, "editor", "overlay.integration", "shared");
	}

	public void Dispose() => Directory.Delete(_Root, recursive: true);

	private void Install(string version, string library, int days, params string[] others)
	{
		var folder = Path.Combine(_Packages, "sharpsticks.console", version);
		var lib = Directory.CreateDirectory(Path.Combine(folder, "lib", "net11.0")).FullName;
		File.Copy(library, Path.Combine(lib, "SharpSticks.Console.dll"));
		foreach (var other in others)
		{
			Directory.CreateDirectory(Path.Combine(_Packages, "sharpsticks." + other, version));
		}

		Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddDays(-days));
	}

	/// <summary>The library's source next to the scripts, as in its repository.</summary>
	private void AddSource(params string[] projects)
	{
		foreach (var project in projects)
		{
			var folder = Directory.CreateDirectory(Path.Combine(_Root, "src", project)).FullName;
			File.WriteAllText(Path.Combine(folder, project + ".csproj"), "<Project/>");
		}
	}

	private static CancellationToken Stop => TestContext.Current.CancellationToken;
	private const string NoneInstalled = "No version that can export a setup is installed on this PC.";
	private Task<FoundScriptUpdate> FindAsync() => _Updater.FindAsync(_Script, Stop);

	private async Task<string> Updated(string text)
	{
		File.WriteAllText(_Script, text);
		await _Updater.ApplyAsync(_Script, New, Stop);
		return File.ReadAllText(_Script);
	}

	[Theory]
	[InlineData("\n")]
	[InlineData("\r\n")]
	public async Task Packages_BecomeCommentsWithTheNewLineBelow(string end)
	{
		var old = string.Join(end, "#!/usr/bin/env dotnet", "// My setup", "#:package SharpSticks.Editor@0.1.0-preview.3",
			"//#:package SharpSticks.Editor@0.1.0-debug05", "  #:package  sharpsticks.overlay.integration@0.1.0-preview.3 ", "#:package Other@1.0.0",
			"#:property Nullable=enable", "", Code, "var text = \"\"\"", "#:package SharpSticks.Editor@0.1.0-preview.3", "\"\"\";", "");

		Assert.Equal(string.Join(end, "#!/usr/bin/env dotnet", "// My setup", "//#:package SharpSticks.Editor@0.1.0-preview.3",
			"#:package SharpSticks.Editor@[0.1.0-debug20]", "//#:package SharpSticks.Editor@0.1.0-debug05",
			"//  #:package  sharpsticks.overlay.integration@0.1.0-preview.3 ", "#:package sharpsticks.overlay.integration@[0.1.0-debug20]", "#:package Other@1.0.0",
			"#:property Nullable=enable", "", Code, "var text = \"\"\"", "#:package SharpSticks.Editor@0.1.0-preview.3", "\"\"\";", ""), await Updated(old));
		Assert.Equal([_Script], Directory.GetFiles(Path.GetDirectoryName(_Script)!));
	}

	[Fact]
	public async Task MixedLineEndings_StayMixed() =>
		Assert.Equal("//#:package SharpSticks.Editor@1\r\n#:package SharpSticks.Editor@[0.1.0-debug20]\r\n// a\n\n" + Code,
			await Updated("#:package SharpSticks.Editor@1\r\n// a\n\n" + Code));

	[Fact]
	public async Task LastLineWithoutAnEnding_StaysWithoutOne() =>
		Assert.Equal("// a\n//#:package SharpSticks.Editor@1\n#:package SharpSticks.Editor@[0.1.0-debug20]", await Updated("// a\n#:package SharpSticks.Editor@1"));

	[Fact]
	public async Task LinesInABlockComment_AreLeftAlone() =>
		Assert.Equal("/*\n#:package SharpSticks.Editor@1\n*/\n//#:package SharpSticks.Editor@2\n#:package SharpSticks.Editor@[0.1.0-debug20]\n",
			await Updated("/*\n#:package SharpSticks.Editor@1\n*/\n#:package SharpSticks.Editor@2\n"));

	[Fact]
	public async Task Projects_OfTheLibrary_BecomePackages()
	{
		AddSource("Console", "Editor", "Testing");

		// Testing is no package.
		Assert.Equal("//#:project ../src/Editor/Editor.csproj\n#:package SharpSticks.Editor@[0.1.0-debug20]\n//#:project ..\\src\\Console\n"
		             + "#:package SharpSticks.Console@[0.1.0-debug20]\n#:project ../src/Testing/Testing.csproj\n",
			await Updated("#:project ../src/Editor/Editor.csproj\n#:project ..\\src\\Console\n#:project ../src/Testing/Testing.csproj\n"));
	}

	[Fact]
	public async Task Projects_OfTheUser_AreLeftAlone()
	{
		// Shared is also the name of a package.
		AddSource("Shared", "Mine");
		const string text = "#:project ../src/Shared/Shared.csproj\n#:project ../src/Mine\n#:project ../src/Gone/Editor.csproj\n";
		File.WriteAllText(_Script, text);

		Assert.Equal(new(), await FindAsync());
		Assert.Equal(text + "//#:package SharpSticks.Editor@1\n#:package SharpSticks.Editor@[0.1.0-debug20]\n", await Updated(text + "#:package SharpSticks.Editor@1\n"));
	}

	[Theory]
	[InlineData("#:package SharpSticks.Editor@1\n", "//#:package SharpSticks.Editor@1\n")]
	[InlineData("#:package SharpSticks.Editor@0.1.0-debug20\n", "#:package SharpSticks.Editor@0.1.0-debug20\n", false)]
	public async Task APackage_IsNamedOnlyOnce(string second, string expected, bool isAdded = true)
	{
		AddSource("Console", "Editor");

		Assert.Equal("//#:project ../src/Editor/Editor.csproj\n" + (isAdded ? "#:package SharpSticks.Editor@[0.1.0-debug20]\n" : string.Empty) + expected,
			await Updated("#:project ../src/Editor/Editor.csproj\n" + second));
	}

	public static TheoryData<byte[], string> Encodings => new()
	{
		{ Encoding.UTF8.GetPreamble(), "utf-8" },
		{ Encoding.Unicode.GetPreamble(), "utf-16" },
		{ Encoding.BigEndianUnicode.GetPreamble(), "utf-16BE" },
		{ [], "utf-8" },
		// "ü" and "ä" are no UTF-8 here.
		{ [], "iso-8859-1" },
	};

	[Theory]
	[MemberData(nameof(Encodings))]
	public async Task Encoding_AndItsMark_StayTheSame(byte[] mark, string name)
	{
		var encoding = Encoding.GetEncoding(name);
		File.WriteAllBytes(_Script, [..mark, ..encoding.GetBytes("#:package SharpSticks.Editor@1\r\n// Für später\r\n")]);

		await _Updater.ApplyAsync(_Script, New, Stop);

		Assert.Equal([..mark, ..encoding.GetBytes("//#:package SharpSticks.Editor@1\r\n#:package SharpSticks.Editor@[0.1.0-debug20]\r\n// Für später\r\n")],
			File.ReadAllBytes(_Script));
	}

	[Fact]
	public async Task Find_NamesTheVersionAndTheLines()
	{
		File.WriteAllText(_Script, "#:package SharpSticks.Editor@0.1.0-preview.3\n" + Code);

		var update = (await FindAsync()).Update!;

		Assert.Equal(New, update.Version);
		Assert.Equal([new() { Old = "#:package SharpSticks.Editor@0.1.0-preview.3", New = "#:package SharpSticks.Editor@[0.1.0-debug20]" }], update.Lines);
		Assert.StartsWith("#:package SharpSticks.Editor@0.1.0-preview.3\n", File.ReadAllText(_Script));
	}

	[Theory]
	[InlineData("#:package SharpSticks.Editor@[0.1.0-debug20]\n")]
	[InlineData("#:package SharpSticks.Editor@[0.1.0-DEBUG20]\n")]
	public async Task ALineWithExactlyTheVersion_StaysAsItIs(string text)
	{
		File.WriteAllText(_Script, text);
		Assert.Null((await FindAsync()).Update);
	}

	/// <summary>A test build of the app has its packages in a folder that NuGet doesn't know.</summary>
	[Fact]
	public async Task AVersionThatOnlyTheAppHas_GetsItsFolder()
	{
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		var updater = new ScriptUpdater(_Packages) { FolderOf = (_, version) => version == New ? Path.Combine(home, "sharpsticks", "packages") : null };
		const string folder = "$([System.Environment]::GetFolderPath(SpecialFolder.UserProfile))/sharpsticks/packages";
		const string about = $"// Not on nuget.org: SharpSticks.Editor {New}. The SharpSticks app keeps that in the folder below, and only a PC that has it there can build this script.";

		File.WriteAllText(_Script, "#:package Other@1\r\n#:package SharpSticks.Editor@1\r\n" + Code);
		var change = Assert.Single((await updater.FindAsync(_Script, Stop)).Update!.Lines);
		Assert.Equal($"{about}\n#:property RestoreAdditionalProjectSources={folder}\n#:package SharpSticks.Editor@[{New}]", change.New);
		await updater.ApplyAsync(_Script, New, Stop);
		Assert.Equal($"#:package Other@1\r\n//#:package SharpSticks.Editor@1\r\n{about}\r\n#:property RestoreAdditionalProjectSources={folder}\r\n#:package SharpSticks.Editor@[{New}]\r\n{Code}",
			File.ReadAllText(_Script));

		// The build tool takes a property only once, so a folder that is there already is kept in the same line.
		File.WriteAllText(_Script, "#:property RestoreAdditionalProjectSources=/mine\n#:package SharpSticks.Editor@1\n");
		await updater.ApplyAsync(_Script, New, Stop);
		Assert.Equal($"//#:property RestoreAdditionalProjectSources=/mine\n{about}\n#:property RestoreAdditionalProjectSources=/mine;{folder}\n//#:package SharpSticks.Editor@1\n#:package SharpSticks.Editor@[{New}]\n",
			File.ReadAllText(_Script));

		File.WriteAllText(_Script, $"#:property RestoreAdditionalProjectSources={folder}\n#:package SharpSticks.Editor@1\n");
		await updater.ApplyAsync(_Script, New, Stop);
		Assert.Equal($"#:property RestoreAdditionalProjectSources={folder}\n//#:package SharpSticks.Editor@1\n#:package SharpSticks.Editor@[{New}]\n", File.ReadAllText(_Script));
	}

	[Fact]
	public async Task Version_IsTheNewestThatCanExportAndHasAllPackages()
	{
		// Newer than debug20 by time, although "debug03" sorts before it.
		Install("0.1.0-debug03", _Exporting, days: 0, "editor");
		Install("0.1.0-preview.9", _NotExporting, days: 0, "editor", "overlay.integration");

		File.WriteAllText(_Script, "#:package SharpSticks.Editor@1\n");
		Assert.Equal("0.1.0-debug03", (await FindAsync()).Update!.Version);

		File.WriteAllText(_Script, "#:package SharpSticks.Editor@1\n#:package SharpSticks.Overlay.Integration@1\n");
		Assert.Equal(New, (await FindAsync()).Update!.Version);

		File.WriteAllText(_Script, "#:package SharpSticks.Editor@1\n#:package SharpSticks.Unknown@1\n");
		Assert.Equal(new() { Missing = NoneInstalled }, await FindAsync());
	}

	[Fact]
	public async Task TheVersionOfThisApp_ComesFirst_IfItIsInstalledWithAllPackages()
	{
		Install("0.1.0-debug28", _Exporting, days: 9, "editor");
		var updater = new ScriptUpdater(_Packages) { Own = "0.1.0-DEBUG28", IsOnline = static (_, _, _) => throw new InvalidOperationException("Nothing has to be asked.") };

		File.WriteAllText(_Script, "#:package SharpSticks.Editor@1\n");
		Assert.Equal("0.1.0-debug28", (await updater.FindAsync(_Script, Stop)).Update!.Version);

		File.WriteAllText(_Script, "#:package SharpSticks.Editor@1\n#:package SharpSticks.Overlay.Integration@1\n");
		Assert.Equal(New, (await updater.FindAsync(_Script, Stop)).Update!.Version);
	}

	/// <summary>An updater on a PC without any packages.</summary>
	private ScriptUpdater Online(List<string> asked, params string[] packages) => new(Path.Combine(_Root, "none"))
	{
		Own = New,
		IsOnline = (id, version, _) =>
		{
			asked.Add($"{id}@{version}");
			return Task.FromResult(packages.Contains(id, StringComparer.OrdinalIgnoreCase));
		},
	};

	[Fact]
	public async Task WithoutAnInstalledVersion_TheOneOfThisAppIsTakenFromOnline()
	{
		AddSource("Console", "Overlay", "Testing");
		const string text = "#:package SharpSticks.Editor@1\n#:project ../src/Overlay\n#:project ../src/Testing\n";
		File.WriteAllText(_Script, text);
		var asked = new List<string>();
		var updater = Online(asked, "SharpSticks.Editor", "SharpSticks.Console", "SharpSticks.Overlay");

		var update = (await updater.FindAsync(_Script, Stop)).Update!;

		Assert.Equal(New, update.Version);
		Assert.Equal([$"#:package SharpSticks.Editor@[{New}]", $"#:package SharpSticks.Overlay@[{New}]"], update.Lines.Select(static line => line.New));
		Assert.Equal([$"SharpSticks.Editor@{New}", $"SharpSticks.Console@{New}", $"SharpSticks.Overlay@{New}", $"SharpSticks.Testing@{New}"], asked);
		Assert.Equal(text, File.ReadAllText(_Script));

		await updater.ApplyAsync(_Script, New, Stop);
		Assert.Equal($"//#:package SharpSticks.Editor@1\n#:package SharpSticks.Editor@[{New}]\n//#:project ../src/Overlay\n#:package SharpSticks.Overlay@[{New}]\n#:project ../src/Testing\n",
			File.ReadAllText(_Script));
	}

	[Fact]
	public async Task WhatIsNotOnline_IsNotOffered_AndTheTextSaysWhy()
	{
		const string text = "#:package SharpSticks.Editor@1\n";
		File.WriteAllText(_Script, text);

		foreach (var packages in (string[][])[[], ["SharpSticks.Editor"], ["SharpSticks.Console"]])
		{
			var updater = Online([], packages);
			Assert.Equal(new() { Missing = $"{NoneInstalled[..^1]}, and nuget.org doesn’t have the one of this app, {New}." }, await updater.FindAsync(_Script, Stop));
			await Assert.ThrowsAsync<ProfileException>(() => updater.ApplyAsync(_Script, New, Stop));
		}

		// Nobody may choose another version online.
		await Assert.ThrowsAsync<ProfileException>(() => Online([], "SharpSticks.Editor", "SharpSticks.Console").ApplyAsync(_Script, "9.9.9", Stop));

		var offline = new ScriptUpdater(Path.Combine(_Root, "none"))
		{
			Own = New,
			IsOnline = static (_, _, _) => throw new ProfileException(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "feed.unavailable", Path = "", Message = "nuget.org doesn’t answer." }),
		};
		Assert.Equal(new() { Missing = NoneInstalled + " nuget.org doesn’t answer." }, await offline.FindAsync(_Script, Stop));
		var problem = Assert.Single((await Assert.ThrowsAsync<ProfileException>(() => offline.ApplyAsync(_Script, New, Stop))).Problems);
		Assert.Equal(("script.update", true), (problem.Code, problem.Message.EndsWith("so it was not changed: nuget.org doesn’t answer.", StringComparison.Ordinal)));
		Assert.Equal(text, File.ReadAllText(_Script));
	}

	[Fact]
	public async Task AScriptWithoutTheLibrary_AsksNobody()
	{
		File.WriteAllText(_Script, "#:package Other@1\n");
		var asked = new List<string>();
		Assert.Null((await Online(asked, "SharpSticks.Console").FindAsync(_Script, Stop)).Update);
		Assert.Empty(asked);
	}

	[Theory]
	// The version is in another file.
	[InlineData("#:package SharpSticks.Editor\n")]
	[InlineData("#:package SharpSticks.Editor@0.1.0-debug20\n")]
	[InlineData("#:package Other@1\n")]
	public async Task WithoutALineToChange_ThereIsNoOffer(string text)
	{
		File.WriteAllText(_Script, text);

		Assert.Equal(new(), await FindAsync());
	}

	[Theory]
	[InlineData("0.1.0-preview.3")]
	[InlineData("9.9.9")]
	[InlineData("../x")]
	public async Task Apply_OfAVersionThatWasNotOffered_ChangesNothing(string version)
	{
		const string text = "#:package SharpSticks.Editor@1\n";
		File.WriteAllText(_Script, text);

		Assert.Equal("script.update", (await Assert.ThrowsAsync<ProfileException>(() => _Updater.ApplyAsync(_Script, version, Stop))).Problems[0].Code);
		Assert.Equal(text, File.ReadAllText(_Script));
	}

	/// <summary>Builds what the script names, as far as the importer can see.</summary>
	private sealed class Processes(ScriptUpdateTests test) : IScriptProcessRunner
	{
		public List<ScriptProcessCommand> Commands { get; } = [];
		public ScriptProcessResult Build { get; init; } = new();
		public ScriptProcessResult Export { get; init; } = new() { Output = ["{", "}"] };

		public string FindDotnet() => "/sdk/dotnet";

		public Task<ScriptProcessResult> RunAsync(ScriptProcessCommand command, CancellationToken cancellation)
		{
			Commands.Add(command);
			switch (command.Arguments[0])
			{
				case "--version":
					return Task.FromResult(new ScriptProcessResult { Output = ["11.0.101"] });
				case "build":
					var output = Directory.CreateDirectory(Path.Combine(test._Root, "bin")).FullName;
					var isNew = File.ReadLines(test._Script).Any(static line => line.StartsWith("#:package SharpSticks.Editor@[0.1.0-debug20]", StringComparison.Ordinal));
					File.WriteAllText(Path.Combine(output, "project.assets.json"), """{ "libraries": { "SharpSticks.Console/0.1.0-preview.3": { "type": "package" } } }""");
					File.Copy(isNew ? _Exporting : _NotExporting, Path.Combine(output, "SharpSticks.Console.dll"), overwrite: true);
					var report = command.Arguments.Single(static argument => argument.StartsWith("-p:SharpSticksImportReport=", StringComparison.Ordinal)).Split('=', 2)[1];
					File.WriteAllLines(report, [Path.Combine(output, "project.assets.json"), Path.Combine(output, "my setup.dll")]);
					return Task.FromResult(Build);
				default:
					return Task.FromResult(Export);
			}
		}
	}

	private Task<string> Import(Processes processes, string? update = null) =>
		new ScriptImporter(processes, _Updater).ExportAsync(_Script, update, static (_, _) => { }, TestContext.Current.CancellationToken);

	[Fact]
	public async Task OldScript_IsOfferedTheUpdate_AndImportedWithIt()
	{
		File.WriteAllText(_Script, "#:package SharpSticks.Editor@0.1.0-preview.3\n" + Code);
		var processes = new Processes(this);

		var old = await Assert.ThrowsAsync<OldScriptException>(() => Import(processes));

		Assert.Equal("script.library-old", old.Problems[0].Code);
		Assert.Equal(2, processes.Commands.Count);
		Assert.DoesNotContain("-p:RestoreForce=true", processes.Commands[1].Arguments);

		Assert.Equal("{\n}", await Import(processes, old.Update.Version));
		Assert.Contains("-p:RestoreForce=true", processes.Commands[3].Arguments);
		Assert.Equal("export", processes.Commands[4].Arguments[1]);
	}

	[Fact]
	public async Task WithoutANewVersion_TheTextSaysSo()
	{
		Directory.Delete(Path.Combine(_Packages, "sharpsticks.console", New), recursive: true);
		File.WriteAllText(_Script, "#:package SharpSticks.Editor@0.1.0-preview.3\n" + Code);

		var old = await Assert.ThrowsAsync<ProfileException>(() => Import(new(this)));

		Assert.EndsWith(NoneInstalled, old.Message);
	}

	[Theory]
	[InlineData(true, "script.build")]
	[InlineData(false, "script.export")]
	public async Task FailureAfterTheUpdate_SaysHowToUndoIt(bool inBuild, string code)
	{
		File.WriteAllText(_Script, "#:package SharpSticks.Editor@0.1.0-preview.3\n" + Code);
		var failed = new ScriptProcessResult { ExitCode = 1 };

		var exception = await Assert.ThrowsAsync<ProfileException>(() =>
			Import(inBuild ? new(this) { Build = failed } : new(this) { Export = failed }, New));

		Assert.Equal(code, exception.Problems[0].Code);
		Assert.Contains("my setup.cs was changed to SharpSticks 0.1.0-debug20", exception.Message);
		Assert.Contains("remove the // in front of the old lines", exception.Message);
		Assert.StartsWith("//#:package SharpSticks.Editor@0.1.0-preview.3\n#:package", File.ReadAllText(_Script));
	}

	[Fact]
	public async Task ScriptThatCanNotBeWritten_IsNotImported()
	{
		const string text = "#:package SharpSticks.Editor@0.1.0-preview.3\n" + Code;
		File.WriteAllText(_Script, text);
		File.SetAttributes(_Script, FileAttributes.ReadOnly);
		var processes = new Processes(this);
		try
		{
			var exception = await Assert.ThrowsAsync<ProfileException>(() => Import(processes, New));

			Assert.Equal("script.update", exception.Problems[0].Code);
			Assert.Contains("nothing was imported", exception.Message);
			Assert.Single(processes.Commands);
			Assert.Equal(text, File.ReadAllText(_Script));
			Assert.Equal([_Script], Directory.GetFiles(Path.GetDirectoryName(_Script)!));
		}
		finally
		{
			File.SetAttributes(_Script, FileAttributes.Normal);
		}
	}

	[Fact]
	public async Task MixedVersions_AreNamedInsteadOfTheErrorsTheyCause()
	{
		const string mixed = "SharpSticks.Editor 0.1.0-debug20 depends on SharpSticks.Overlay.Integration (>= 0.1.0-debug20) but SharpSticks.Overlay.Integration 0.1.0-debug20 was not found. SharpSticks.Overlay.Integration 0.1.0-preview.1 was resolved instead.";
		const string other = @"C:\s\my setup.csproj : warning NU1603: SharpSticks.Editor 1 depends on Other (>= 1.0.0) but Other 1.0.0 was not found. Other 1.0.1 was resolved instead. [C:\s\my setup.csproj]";
		const string error = @"C:\s\a.g.cs(1,1): error CS0234: The type or namespace name 'X' does not exist [C:\s\my setup.csproj]";
		File.WriteAllText(_Script, Code);
		var line = $@"C:\s\my setup.csproj : warning NU1603: {mixed} [C:\s\my setup.csproj]";

		var versions = await Assert.ThrowsAsync<ProfileException>(() => Import(new(this) { Build = new() { ExitCode = 1, Output = [line, other, error, line] } }));
		var build = await Assert.ThrowsAsync<ProfileException>(() => Import(new(this) { Build = new() { ExitCode = 1, Output = [other, error] } }));

		Assert.Equal("script.versions", versions.Problems[0].Code);
		Assert.Equal("The script’s SharpSticks packages resolve to different versions:\n" + mixed, versions.Message);
		Assert.Equal("script.build", build.Problems[0].Code);
	}
}
