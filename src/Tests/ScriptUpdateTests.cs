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

	private string Updated(string text)
	{
		File.WriteAllText(_Script, text);
		_Updater.Apply(_Script, New);
		return File.ReadAllText(_Script);
	}

	[Theory]
	[InlineData("\n")]
	[InlineData("\r\n")]
	public void Packages_BecomeCommentsWithTheNewLineBelow(string end)
	{
		var old = string.Join(end, "#!/usr/bin/env dotnet", "// My setup", "#:package SharpSticks.Editor@0.1.0-preview.3",
			"//#:package SharpSticks.Editor@0.1.0-debug05", "  #:package  sharpsticks.overlay.integration@0.1.0-preview.3 ", "#:package Other@1.0.0",
			"#:property Nullable=enable", "", Code, "var text = \"\"\"", "#:package SharpSticks.Editor@0.1.0-preview.3", "\"\"\";", "");

		Assert.Equal(string.Join(end, "#!/usr/bin/env dotnet", "// My setup", "//#:package SharpSticks.Editor@0.1.0-preview.3",
			"#:package SharpSticks.Editor@0.1.0-debug20", "//#:package SharpSticks.Editor@0.1.0-debug05",
			"//  #:package  sharpsticks.overlay.integration@0.1.0-preview.3 ", "#:package sharpsticks.overlay.integration@0.1.0-debug20", "#:package Other@1.0.0",
			"#:property Nullable=enable", "", Code, "var text = \"\"\"", "#:package SharpSticks.Editor@0.1.0-preview.3", "\"\"\";", ""), Updated(old));
		Assert.Equal([_Script], Directory.GetFiles(Path.GetDirectoryName(_Script)!));
	}

	[Fact]
	public void MixedLineEndings_StayMixed() =>
		Assert.Equal("//#:package SharpSticks.Editor@1\r\n#:package SharpSticks.Editor@0.1.0-debug20\r\n// a\n\n" + Code,
			Updated("#:package SharpSticks.Editor@1\r\n// a\n\n" + Code));

	[Fact]
	public void LastLineWithoutAnEnding_StaysWithoutOne() =>
		Assert.Equal("// a\n//#:package SharpSticks.Editor@1\n#:package SharpSticks.Editor@0.1.0-debug20", Updated("// a\n#:package SharpSticks.Editor@1"));

	[Fact]
	public void LinesInABlockComment_AreLeftAlone() =>
		Assert.Equal("/*\n#:package SharpSticks.Editor@1\n*/\n//#:package SharpSticks.Editor@2\n#:package SharpSticks.Editor@0.1.0-debug20\n",
			Updated("/*\n#:package SharpSticks.Editor@1\n*/\n#:package SharpSticks.Editor@2\n"));

	[Fact]
	public void Projects_OfTheLibrary_BecomePackages()
	{
		AddSource("Console", "Editor", "Testing");

		// Testing is no package.
		Assert.Equal("//#:project ../src/Editor/Editor.csproj\n#:package SharpSticks.Editor@0.1.0-debug20\n//#:project ..\\src\\Console\n"
		             + "#:package SharpSticks.Console@0.1.0-debug20\n#:project ../src/Testing/Testing.csproj\n",
			Updated("#:project ../src/Editor/Editor.csproj\n#:project ..\\src\\Console\n#:project ../src/Testing/Testing.csproj\n"));
	}

	[Fact]
	public void Projects_OfTheUser_AreLeftAlone()
	{
		// Shared is also the name of a package.
		AddSource("Shared", "Mine");
		const string text = "#:project ../src/Shared/Shared.csproj\n#:project ../src/Mine\n#:project ../src/Gone/Editor.csproj\n";
		File.WriteAllText(_Script, text);

		Assert.Null(_Updater.Find(_Script, out var isMissing));
		Assert.False(isMissing);
		Assert.Equal(text + "//#:package SharpSticks.Editor@1\n#:package SharpSticks.Editor@0.1.0-debug20\n", Updated(text + "#:package SharpSticks.Editor@1\n"));
	}

	[Theory]
	[InlineData("#:package SharpSticks.Editor@1\n", "//#:package SharpSticks.Editor@1\n")]
	[InlineData("#:package SharpSticks.Editor@0.1.0-debug20\n", "#:package SharpSticks.Editor@0.1.0-debug20\n", false)]
	public void APackage_IsNamedOnlyOnce(string second, string expected, bool isAdded = true)
	{
		AddSource("Console", "Editor");

		Assert.Equal("//#:project ../src/Editor/Editor.csproj\n" + (isAdded ? "#:package SharpSticks.Editor@0.1.0-debug20\n" : string.Empty) + expected,
			Updated("#:project ../src/Editor/Editor.csproj\n" + second));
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
	public void Encoding_AndItsMark_StayTheSame(byte[] mark, string name)
	{
		var encoding = Encoding.GetEncoding(name);
		File.WriteAllBytes(_Script, [..mark, ..encoding.GetBytes("#:package SharpSticks.Editor@1\r\n// Für später\r\n")]);

		_Updater.Apply(_Script, New);

		Assert.Equal([..mark, ..encoding.GetBytes("//#:package SharpSticks.Editor@1\r\n#:package SharpSticks.Editor@0.1.0-debug20\r\n// Für später\r\n")],
			File.ReadAllBytes(_Script));
	}

	[Fact]
	public void Find_NamesTheVersionAndTheLines()
	{
		File.WriteAllText(_Script, "#:package SharpSticks.Editor@0.1.0-preview.3\n" + Code);

		var update = _Updater.Find(_Script, out _)!;

		Assert.Equal(New, update.Version);
		Assert.Equal([new() { Old = "#:package SharpSticks.Editor@0.1.0-preview.3", New = "#:package SharpSticks.Editor@0.1.0-debug20" }], update.Lines);
		Assert.StartsWith("#:package SharpSticks.Editor@0.1.0-preview.3\n", File.ReadAllText(_Script));
	}

	[Fact]
	public void Version_IsTheNewestThatCanExportAndHasAllPackages()
	{
		// Newer than debug20 by time, although "debug03" sorts before it.
		Install("0.1.0-debug03", _Exporting, days: 0, "editor");
		Install("0.1.0-preview.9", _NotExporting, days: 0, "editor", "overlay.integration");

		File.WriteAllText(_Script, "#:package SharpSticks.Editor@1\n");
		Assert.Equal("0.1.0-debug03", _Updater.Find(_Script, out _)!.Version);

		File.WriteAllText(_Script, "#:package SharpSticks.Editor@1\n#:package SharpSticks.Overlay.Integration@1\n");
		Assert.Equal(New, _Updater.Find(_Script, out _)!.Version);

		File.WriteAllText(_Script, "#:package SharpSticks.Editor@1\n#:package SharpSticks.Unknown@1\n");
		Assert.Null(_Updater.Find(_Script, out var isMissing));
		Assert.True(isMissing);
	}

	[Theory]
	// The version is in another file.
	[InlineData("#:package SharpSticks.Editor\n")]
	[InlineData("#:package SharpSticks.Editor@0.1.0-debug20\n")]
	[InlineData("#:package Other@1\n")]
	public void WithoutALineToChange_ThereIsNoOffer(string text)
	{
		File.WriteAllText(_Script, text);

		Assert.Null(_Updater.Find(_Script, out var isMissing));
		Assert.False(isMissing);
	}

	[Theory]
	[InlineData("0.1.0-preview.3")]
	[InlineData("9.9.9")]
	[InlineData("../x")]
	public void Apply_OfAVersionThatWasNotOffered_ChangesNothing(string version)
	{
		const string text = "#:package SharpSticks.Editor@1\n";
		File.WriteAllText(_Script, text);

		Assert.Equal("script.update", Assert.Throws<ProfileException>(() => _Updater.Apply(_Script, version)).Problems[0].Code);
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
					var isNew = File.ReadLines(test._Script).Any(static line => line.StartsWith("#:package SharpSticks.Editor@0.1.0-debug20", StringComparison.Ordinal));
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

		Assert.EndsWith("No version that can export a setup is installed on this PC.", old.Message);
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
