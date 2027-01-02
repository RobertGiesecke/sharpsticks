using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SharpSticks.App;
using SharpSticks.InputSynthesis;
using SharpSticks.Profiles;
using SharpSticks.Shared;

namespace SharpSticks.Tests;

/// <summary>The solutions for the user's own code. Nothing is built here, and no program is started.</summary>
public sealed partial class CustomCodeTests : IDisposable
{
	private const string Version = "1.2.3-test";
	private const string Id = "Globals.Extensions";

	private readonly string _Home = Path.Combine(Path.GetTempPath(), $"sharpsticks-custom-{Guid.NewGuid():N}");
	private readonly List<(string Program, string Argument)> _Started = [];

	private string Root => Path.Combine(_Home, "custom");

	private CustomCode Custom(string version = Version) => new(Root, version,
		static () =>
		[
			new() { Id = "vscode", Name = "VS Code", Path = "code-path" },
			new() { Id = "rider", Name = "Rider", Path = "rider-path", OpensSolution = true },
		],
		(program, argument) => _Started.Add((program, argument)));

	public void Dispose()
	{
		if (Directory.Exists(_Home))
		{
			Directory.Delete(_Home, recursive: true);
		}
	}

	private static Dictionary<string, string> Content(string folder) =>
		Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
			.ToDictionary(file => Path.GetRelativePath(folder, file).Replace('\\', '/'), File.ReadAllText);

	private static string Readme(string id = Id) =>
		CustomCodeTemplate.Files(id, Version).Single(static file => file.Name == "README.md").Text;

	[Fact]
	public void ANewSolution_IsComplete()
	{
		var solution = Custom().Create(Id);
		var folder = solution.Folder;

		Assert.Equal((Id, "1.0.0", true, false), (solution.Id, solution.Version, solution.IsTrusted, solution.IsOld));
		Assert.Equal(Path.Combine(Root, "globals.extensions"), folder);
		Assert.Equal(
			[
				"Directory.Build.props", "Directory.Packages.props", "Extensions/BothPressed.cs", "Extensions/ButtonAxis.cs",
				"Extensions/Chord.cs", "Extensions/Exports.cs", "Extensions/Extensions.csproj",
				"Extensions/MouseAssist.cs", "Extensions/WordInFile.cs", "Globals.Extensions.slnx", "NuGet.Config", "README.md", "SharpSticks.Packages.props",
				"Tests/BothPressedTests.cs", "Tests/ButtonAxisTests.cs", "Tests/ChordTests.cs", "Tests/MouseAssistTests.cs", "Tests/Tests.csproj",
				"Tests/WordInFileTests.cs",
			],
			Content(folder).Keys.Order(StringComparer.Ordinal));
		Assert.True(Directory.Exists(Path.Combine(_Home, "packages")));
		Assert.Equal([folder], Directory.GetFileSystemEntries(Root));
	}

	[Fact]
	public void EveryPackage_HasACentralVersionAndNoneInAProject()
	{
		var files = Content(Custom().Create(Id).Folder);
		foreach (var (name, text) in files.Where(static file => Path.GetExtension(file.Key) is ".props" or ".csproj" or ".slnx" or ".Config"))
		{
			Assert.True(XDocument.Parse(text).Root is not null, name);
		}

		var versions = new[] { "Directory.Packages.props", "SharpSticks.Packages.props" }
			.SelectMany(name => XDocument.Parse(files[name]).Descendants("PackageVersion"))
			.ToDictionary(static item => item.Attribute("Include")!.Value, static item => item.Attribute("Version")!.Value);
		var references = files.Where(static file => file.Key.EndsWith(".csproj", StringComparison.Ordinal))
			.SelectMany(static file => XDocument.Parse(file.Value).Descendants("PackageReference")).ToArray();

		Assert.NotEmpty(references);
		Assert.All(references, reference =>
		{
			Assert.Null(reference.Attribute("Version"));
			Assert.Contains(reference.Attribute("Include")!.Value, versions.Keys);
		});
		Assert.All(versions, static version => Assert.Equal(version.Key.StartsWith("SharpSticks.", StringComparison.Ordinal), version.Value == Version));
		Assert.DoesNotContain("Tests", files["Extensions/Extensions.csproj"]);
	}

	[Fact]
	public void AfterItWasCreated_NothingIsWrittenAgain()
	{
		var folder = Custom().Create(Id).Folder;
		File.WriteAllText(Path.Combine(folder, "README.md"), "mine");
		File.Delete(Path.Combine(folder, "Extensions", "MouseAssist.cs"));
		var before = Content(folder);
		var written = File.GetLastWriteTimeUtc(Path.Combine(folder, CustomCodeTemplate.OurVersionsFile));

		Custom().KeepVersions(folder);
		Assert.Equal("package.id", Assert.Throws<ProfileException>(() => Custom().Create(Id)).Problems[0].Code);

		Assert.Equal(before, Content(folder));
		Assert.Equal(written, File.GetLastWriteTimeUtc(Path.Combine(folder, CustomCodeTemplate.OurVersionsFile)));
	}

	[Fact]
	public void AnUpdate_RewritesOnlyOurVersions()
	{
		var folder = Custom().Create(Id).Folder;
		var central = Path.Combine(folder, CustomCodeTemplate.CentralVersionsFile);
		File.WriteAllText(central, File.ReadAllText(central) + "<!-- mine -->");
		var before = Content(folder);

		Custom("2.0.0").KeepVersions(folder);

		var after = Content(folder);
		Assert.Contains("Version=\"2.0.0\"", after[CustomCodeTemplate.OurVersionsFile]);
		Assert.DoesNotContain(Version, after[CustomCodeTemplate.OurVersionsFile]);
		before.Remove(CustomCodeTemplate.OurVersionsFile);
		after.Remove(CustomCodeTemplate.OurVersionsFile);
		Assert.Equal(before, after);
	}

	[Fact]
	public void AllNames_ComeFromTheId()
	{
		var custom = Custom();
		var files = Content(custom.Create("InTheBlack.Extensions").Folder);

		Assert.Contains("InTheBlack.Extensions.slnx", files.Keys);
		Assert.Contains("namespace InTheBlack.Extensions;", files["Extensions/MouseAssist.cs"]);
		Assert.Contains("\"intheblack.mouseAssist\"", files["Extensions/MouseAssist.cs"]);
		Assert.Contains("namespace InTheBlack.Extensions.Tests;", files["Tests/MouseAssistTests.cs"]);
		Assert.All(files.Values, static text => Assert.DoesNotContain("Globals", text));
		var project = XDocument.Parse(files["Extensions/Extensions.csproj"]);
		Assert.Equal(["InTheBlack.Extensions", "1.0.0", "InTheBlack.Extensions", "InTheBlack.Extensions"],
			new[] { "PackageId", "Version", "AssemblyName", "RootNamespace" }.Select(name => project.Descendants(name).Single().Value));

		// Several of them side by side.
		custom.Create("My-tools.4x");
		Assert.Equal(["InTheBlack.Extensions", "My-tools.4x"], Custom().Solutions().Select(static solution => solution.Id));
		Assert.Contains("namespace My_tools._4x;", File.ReadAllText(Path.Combine(Root, "my-tools.4x", "Extensions", "Chord.cs")));
	}

	[Theory]
	[InlineData("In The Black", "InTheBlack")]
	[InlineData(@"..\..\evil", "Evil")]
	[InlineData("  4 axes  ", "4Axes")]
	[InlineData("😀", "Extensions")]
	[InlineData("Cafe\u0301 1", "Cafe1")]
	[InlineData("Ünï", "Uni")]
	[InlineData("CON", "CON")]
	[InlineData("SharpSticks", "SharpSticks")]
	[InlineData(null, "Extensions")]
	public void AName_GivesAnId(string? name, string thing) => Assert.Equal($"YourName.SharpSticks.{thing}", Custom().Suggest(name));

	/// <summary>Who has said once who they are isn't asked for it again.</summary>
	[Fact]
	public void TheNameOfTheMaker_IsTakenFromTheirOtherCode()
	{
		var folder = Custom().Create("Acme.SharpSticks.ButtonBox").Folder;
		Assert.Equal("Acme.SharpSticks.Pedals", Custom().Suggest("pedals"));
		Assert.Equal("Acme.SharpSticks.ButtonBox2", Custom().Suggest("button box"));

		var files = Content(folder);
		Assert.Contains("namespace Acme.SharpSticks.ButtonBox;", files["Extensions/MouseAssist.cs"]);
		Assert.Contains("\"acme.buttonbox.mouseAssist\"", files["Extensions/MouseAssist.cs"]);
	}

	[Theory]
	[InlineData("Acme.SharpSticks.Mouse", "Acme.SharpSticks.Mouse_")]
	[InlineData("System.SharpSticks.4axes", "System_.SharpSticks._4axes")]
	public void ANamespace_HidesNothingThatTheCodeNeeds(string id, string expected) =>
		Assert.Contains($"namespace {expected};", Content(Custom().Create(id).Folder)["Extensions/Chord.cs"]);

	[Fact]
	public void AnIdLikeOurs_IsRefused_AndTheAnswerSaysWhatToTake() =>
		Assert.Equal("Ids that start with SharpSticks are for the packages of SharpSticks itself. Put a name of yours before it, such as YourName.SharpSticks.ButtonBox.", Custom().WhyNot("SharpSticks.ButtonBox"));

	[Fact]
	public void AnIdInUse_GetsANumber()
	{
		Custom().Create("YourName.SharpSticks.Mine");
		Assert.Equal("YourName.SharpSticks.Mine2", Custom().Suggest("mine"));
		Directory.CreateDirectory(Path.Combine(_Home, "packages"));
		File.WriteAllText(Path.Combine(_Home, "packages", "yourname.sharpsticks.mine2.1.0.0.nupkg"), string.Empty);
		Assert.Equal("YourName.SharpSticks.Mine3", Custom().Suggest("mine"));
		Assert.Equal("There is an extension with this id already.", Custom().WhyNot("yourname.SharpSticks.MINE"));
	}

	[Theory]
	[InlineData("")]
	[InlineData("a b")]
	[InlineData("../a")]
	[InlineData("a..b")]
	[InlineData(".a")]
	[InlineData("a.")]
	[InlineData("ä.Extensions")]
	[InlineData("a\n")]
	[InlineData("SharpSticks.Mine")]
	[InlineData("sharpsticks")]
	[InlineData("nul.Extensions")]
	[InlineData("LPT1.Extensions")]
	public void AnIdThatCantBeUsed_IsRefused(string id)
	{
		Assert.NotNull(Custom().WhyNot(id));
		Assert.Equal("package.id", Assert.Throws<ProfileException>(() => Custom().Create(id)).Problems[0].Code);
		Assert.False(Directory.Exists(Root) && Directory.EnumerateFileSystemEntries(Root).Any());
	}

	[Fact]
	public void ALongId_IsRefusedAndALongNameCut()
	{
		Assert.NotNull(Custom().WhyNot(new('a', 101)));
		Assert.Null(Custom().WhyNot(new('a', 100)));
		Assert.Equal("YourName.SharpSticks.".Length + 40, Custom().Suggest(new('a', 300)).Length);
	}

	[Fact]
	public void AFolderFromElsewhere_IsNotTrusted()
	{
		var folder = Custom().Create("Mine.Extensions").Folder;
		var copy = folder + "-copy";
		foreach (var (name, text) in Content(folder))
		{
			Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(copy, name))!);
			File.WriteAllText(Path.Combine(copy, name), text);
		}

		var solutions = Custom().Solutions();
		Assert.Equal([(folder, true), (copy, false)], solutions.Select(static solution => (solution.Folder, solution.IsTrusted)));
		Assert.All(solutions, static solution => Assert.False(solution.IsOld));
	}

	private string WriteScript(string classes)
	{
		Directory.CreateDirectory(_Home);
		var path = Path.Combine(_Home, "my setup.cs");
		File.WriteAllText(path, $"#:package Contoso.Math@2.0.0\nusing System.Numerics;\nRun();\n[DeriveConfig(\"my.{classes}\")]\nrecord {classes};\n");
		return path;
	}

	private static ScriptClasses ClassesOf(string path) => ScriptClasses.Read(path, File.ReadAllText(path))!;

	[Fact]
	public void TheTypesOfAScript_BecomeASolution_ThatKnowsWhenTheScriptHasChanged()
	{
		var path = WriteScript("First");
		var custom = Custom();
		var solution = custom.CreateFrom("Mine.Extensions", ClassesOf(path), isCopy: false);

		Assert.Equal((path, false, ScriptState.Same), (solution.Script!.Path, solution.Script.IsCopy, solution.Script.State));
		var files = Content(solution.Folder);
		Assert.Contains("namespace Mine.Extensions;", files["Extensions/my setup.cs"]);
		Assert.Contains("using System.Numerics;", files["Extensions/my setup.cs"]);
		Assert.DoesNotContain("Run();", files["Extensions/my setup.cs"]);
		Assert.Contains("""Include="Contoso.Math" VersionOverride="2.0.0" """.Trim(), files["Extensions/Script.props"]);
		Assert.All(files.Where(static file => Path.GetExtension(file.Key) is ".props" or ".csproj" or ".slnx"), static file => XDocument.Parse(file.Value));

		WriteScript("Second");
		solution = Assert.Single(custom.Solutions());
		Assert.Equal(ScriptState.Changed, solution.Script!.State);
		custom.TakeScript(solution, ClassesOf(path));
		Assert.Equal(ScriptState.Same, Assert.Single(custom.Solutions()).Script!.State);
		Assert.Contains("record Second", Content(solution.Folder)["Extensions/my setup.cs"]);
	}

	[Fact]
	public void ACopyOfAScriptsTypes_IsTheUsers()
	{
		var path = WriteScript("First");
		var solution = Custom().CreateFrom("Mine.Extensions", ClassesOf(path), isCopy: true);
		WriteScript("Second");
		Assert.Equal((true, ScriptState.Same), (solution.Script!.IsCopy, Assert.Single(Custom().Solutions()).Script!.State));
	}

	[Fact]
	public void TheCommand_CreatesOrUsesCode()
	{
		var record = new ExtensionFile(Path.Combine(_Home, ExtensionFile.Name));
		var profile = Path.Combine(_Home, "a.sharpsticks.json");
		Directory.CreateDirectory(_Home);
		File.WriteAllText(profile, ProfileTestData.Json());
		var output = new StringWriter();
		var errors = new StringWriter();

		Assert.Equal(0, CustomCommand.Run(Custom(), record, "Mine.Extensions", profile, isGlobal: false, output, errors));
		var folder = Path.Combine(Root, "mine.extensions");
		Assert.Equal(folder, output.ToString().Trim());
		var entry = Assert.Single(ProfileJson.Parse(File.ReadAllText(profile)).Packages!.Value);
		Assert.Equal(("Mine.Extensions", true), (entry.Id, entry.Follow));
		Assert.Empty(record.Read().Global);

		var before = Content(folder);
		Assert.Equal(0, CustomCommand.Run(Custom(), record, "mine.extensions", profile, isGlobal: true, output, errors));
		Assert.Equal(before, Content(folder));
		Assert.Single(ProfileJson.Parse(File.ReadAllText(profile)).Packages!.Value);
		Assert.Equal("Mine.Extensions", Assert.Single(record.Read().Global).Id);
		Assert.Empty(errors.ToString());

		Assert.Equal(1, CustomCommand.Run(Custom(), record, "a b", null, isGlobal: true, output, errors));
		Assert.Contains("letters", errors.ToString());
		Assert.Equal(1, CustomCommand.Run(Custom(), record, "New.Extensions", Path.Combine(_Home, "missing.json"), isGlobal: true, output, errors));
		Assert.False(Directory.Exists(Path.Combine(Root, "new.extensions")));

		Assert.Equal(new CustomCommand.Options { Id = "A.B", ProfilePath = "x.json", IsGlobal = true }, CustomCommand.Parse(["--profile", "x.json", "--global", "--id", "A.B"]));
		Assert.Null(CustomCommand.Parse([])!.Id);
		Assert.Null(CustomCommand.Parse(["--id"]));
		Assert.Null(CustomCommand.Parse(["--id", "--global"]));
		Assert.Null(CustomCommand.Parse(["x"]));
	}

	/// <summary>To create the code takes a moment, and the app can save an edit of the profile in it.</summary>
	[Fact]
	public void TheCommand_KeepsAnEditThatIsSavedWhileItCreatesTheCode()
	{
		var record = new ExtensionFile(Path.Combine(_Home, ExtensionFile.Name));
		var profile = Path.Combine(_Home, "a.sharpsticks.json");
		var other = new PackageDto { Id = "Other.Extensions", Version = "1.0.0" };
		Directory.CreateDirectory(_Home);
		var before = ProfileTestData.Json();

		Assert.Equal((0, string.Empty), RunWhile("One.Extensions", static path => Change(path, static document => document with { Name = "Edited" })));
		Assert.Equal("Edited", Now().Name);
		Assert.Equal(["One.Extensions"], Now().Packages!.Value.Select(static package => package.Id));

		// Another package, or the same one.
		Assert.Equal((0, string.Empty), RunWhile("Two.Extensions", path => Change(path, document => document with { Packages = [other] })));
		Assert.Equal(["Other.Extensions", "Two.Extensions"], Now().Packages!.Value.Select(static package => package.Id));
		Assert.Equal((0, string.Empty), RunWhile("Three.Extensions", path => Change(path, document => document with { Packages = [other with { Id = "three.extensions" }] })));
		Assert.Equal(["three.extensions"], Now().Packages!.Value.Select(static package => package.Id));
		Assert.Equal(["One.Extensions", "Two.Extensions", "Three.Extensions"], record.Read().Global.Select(static package => package.Id));

		// Broken by hand, or deleted: the code is there, but nobody uses it.
		var (code, said) = RunWhile("Four.Extensions", static path => File.WriteAllText(path, "{"));
		Assert.Equal(1, code);
		Assert.StartsWith($"The code is in {Path.Combine(Root, "four.extensions")}, but the profile wasn’t changed: ", said);
		Assert.Equal("{", File.ReadAllText(profile));
		(code, said) = RunWhile("Five.Extensions", File.Delete);
		Assert.Equal(1, code);
		Assert.Contains("the profile wasn’t changed", said);
		Assert.False(File.Exists(profile));
		Assert.Equal(3, record.Read().Global.Length);

		ProfileDocument Now() => ProfileJson.Parse(File.ReadAllText(profile));

		static void Change(string path, Func<ProfileDocument, ProfileDocument> change) =>
			File.WriteAllText(path, ProfileJson.Write(change(ProfileJson.Parse(File.ReadAllText(path)))));

		(int Code, string Said) RunWhile(string id, Action<string> save)
		{
			File.WriteAllText(profile, before);
			var custom = DispatchProxy.Create<ICustomCode, SavedMeanwhile>();
			((SavedMeanwhile)custom).Real = Custom();
			((SavedMeanwhile)custom).Save = () => save(profile);
			var errors = new StringWriter();
			return (CustomCommand.Run(custom, record, id, profile, isGlobal: true, TextWriter.Null, errors), errors.ToString());
		}
	}

	/// <summary>Creates code as always, and something else happens meanwhile.</summary>
	public class SavedMeanwhile : DispatchProxy
	{
		internal ICustomCode? Real { get; set; }
		internal Action? Save { get; set; }

		protected override object? Invoke(MethodInfo? method, object?[]? arguments)
		{
			var result = method!.Invoke(Real, arguments);
			if (method.Name == nameof(ICustomCode.Create))
			{
				Save!();
			}

			return result;
		}
	}

	[Fact]
	public void Open_GivesTheSolutionOrTheFolder_AndRemembersTheProgram()
	{
		var custom = Custom();
		var folder = custom.Create(Id).Folder;
		Assert.Equal(["vscode", "rider"], custom.Programs().Select(static program => program.Id));

		custom.Open(folder, "vscode");
		custom.Open(folder, "rider");

		Assert.Equal([("code-path", folder), ("rider-path", Path.Combine(folder, "Globals.Extensions.slnx"))], _Started);
		Assert.Equal(["rider", "vscode"], Custom().Programs().Select(static program => program.Id));
		Assert.Throws<ProfileException>(() => custom.Open(folder, "cmd"));
		Assert.Equal(2, _Started.Count);
	}

	/// <summary>A program that can't be told the line gets as much as it can take, and the user gets the place.</summary>
	[Fact]
	public void APlace_IsShownOrTold()
	{
		var tool = Path.Combine(_Home, "my ide.exe");
		Directory.CreateDirectory(_Home);
		File.WriteAllText(tool, string.Empty);
		var own = CodePrograms.FromCommand($"\"{tool}\" --open {{solution}} \"{{file}}:{{line}}\"")!;
		Assert.Equal(("my ide", tool), (own.Name, own.Path));
		Assert.Null(CodePrograms.FromCommand(""));
		Assert.Null(CodePrograms.FromCommand("ide.exe {file}"));
		Assert.Null(CodePrograms.FromCommand($"\"{tool}x\" {{file}}"));

		List<string> started = [];
		var custom = new CustomCode(Root, Version, () =>
			[
				own, new() { Id = "rider", Name = "Rider", Path = "rider", OpensSolution = true }, new() { Id = "passenger", Name = "Passenger", Path = "passenger", OpensSolution = true },
				new() { Id = CodePrograms.Files, Name = "Files", Path = "files" }, new() { Id = CodePrograms.Default, Name = "Default", Path = "default", OpensSolution = true },
			],
			(program, argument) => started.Add($"{program}|{argument}"), (program, arguments) => started.Add($"{program}|{string.Join('|', arguments)}"));
		var folder = custom.Create(Id).Folder;
		var file = Path.Combine(folder, "Extensions", "Chord.cs");
		var solution = Path.Combine(folder, "Globals.Extensions.slnx");
		var untold = $"{file}:7";

		Assert.Null(Open("own"));
		Assert.Null(Open("rider"));
		Assert.Null(Open("passenger"));
		Assert.Equal(untold, Open(CodePrograms.Files));
		Assert.Equal(untold, Open(CodePrograms.Default));
		// The system could run such a file.
		File.WriteAllText(Path.Combine(folder, "Extensions", "x.bat"), string.Empty);
		custom.Open(folder, CodePrograms.Default, new() { File = "globals.extensions/Extensions/x.bat" });
		// Without a place there is nothing to tell.
		Assert.Null(custom.Open(folder, CodePrograms.Files));

		Assert.Equal(
			[
				$"{tool}|--open|{solution}|{file}:7", $"rider|{solution}|--line|7|{file}", $"passenger|{folder}|--file|{Path.Combine("Extensions", "Chord.cs")}|--caret|7:1", $"files|{Path.GetDirectoryName(file)}", $"default|{file}",
				$"default|{solution}", $"files|{folder}",
			], started);

		string? Open(string program) => custom.Open(folder, program, new() { File = "globals.extensions/Extensions/Chord.cs", Line = 7 });
	}

	[Fact]
	public void Requests_NameAScopeAndAProgram()
	{
		var catalog = new ProfileCatalog(Path.Combine(_Home, "profiles"));
		var store = new ProfileStore(catalog, static () => null);
		store.Create("Test", ProfileTestData.Json());
		var custom = Custom();
		using var session = new EditorSession(store, "secret") { Services = new() { Custom = custom } };
		session.Handle(EditorHello.Text);

		var get = Ask("""{ "type": "custom.get", "profile": "test" }""");
		Assert.Null(get["folders"]!["global"]);
		Assert.Null(get["folders"]!["profile"]);
		Assert.Equal(["vscode", "rider"], get["programs"]!.AsArray().Select(static program => program!["id"]!.GetValue<string>()));
		Assert.False(Directory.Exists(Root));

		Assert.Equal("custom.program", Code("""{ "type": "custom.open", "package": "x", "with": "C:\\evil.exe" }"""));
		Assert.Equal("request.invalid", Code("""{ "type": "custom.open", "with": "rider" }"""));
		Assert.False(Directory.Exists(Root));
		Assert.Empty(_Started);

		custom.Create("TestProfile.Extensions");
		var open = Ask("""{ "type": "custom.open", "package": "testprofile.extensions", "with": "rider" }""");
		var folder = Path.Combine(Root, "testprofile.extensions");
		Assert.Equal(folder, open["folder"]!.GetValue<string>());
		Assert.Equal([("rider-path", Path.Combine(folder, "TestProfile.Extensions.slnx"))], _Started);
		// By a file in it.
		Ask("""{ "type": "custom.open", "file": "testprofile.extensions/Extensions/Chord.cs", "line": 3, "with": "rider" }""");
		Assert.Equal(2, _Started.Count);
		Assert.Single(_Started.Distinct());
		Assert.Equal("custom.file", Code("""{ "type": "custom.open", "file": "../x.cs", "with": "rider" }"""));
		Assert.Equal("extension.unknown", Code("""{ "type": "custom.open", "package": "nope", "with": "rider" }"""));
		// Nothing uses it yet.
		Assert.Null(Ask("""{ "type": "custom.get", "profile": "test" }""")["folders"]!["profile"]);

		JsonNode Ask(string request) => JsonNode.Parse(session.Handle(request))!;
		string Code(string request) => Ask(request)["code"]!.GetValue<string>();
	}

	[Fact]
	public void WithoutTheService_RequestsSaySo()
	{
		var store = new ProfileStore(new(Path.Combine(_Home, "profiles")), static () => null);
		using var session = new EditorSession(store, "secret");
		session.Handle(EditorHello.Text);

		Assert.Contains("custom.unavailable", session.Handle("""{ "type": "custom.get" }"""));
	}

	// The README has to be enough to write a modifier, so what it names must exist.

	[Fact]
	public void Readme_ShowsOnlyCodeThatIsCompiledHere()
	{
		// The files in CustomCodeFiles are part of this project, and their tests run with the others.
		var files = Assembly.GetExecutingAssembly().GetManifestResourceNames()
			.Where(static name => name.StartsWith("CustomCodeFiles/", StringComparison.Ordinal) && name.EndsWith(".cs", StringComparison.Ordinal))
			.Select(static name =>
			{
				using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!);
				return reader.ReadToEnd().ReplaceLineEndings("\n").Trim();
			}).ToArray();

		var blocks = Blocks("csharp");

		Assert.Equal(files.Order(), blocks.Order());
		Assert.DoesNotContain("{{", Readme());
		Assert.Contains(Version, Readme());
	}

	[Theory]
	[InlineData(CustomClassKind.Modifier, ": IAxisModifier")]
	[InlineData(CustomClassKind.MacroAction, ": IMacroAction")]
	[InlineData(CustomClassKind.AxisSource, ": IComputedAxisSource")]
	[InlineData(CustomClassKind.ButtonSource, ": IComputedButtonSource")]
	[InlineData(CustomClassKind.ValueOutput, ": OutputTarget<SoftCentreValue>")]
	public void ANewClass_HasItsNameAndATest(CustomClassKind kind, string type)
	{
		var custom = Custom();
		var folder = custom.Create("InTheBlack.Extensions").Folder;

		Assert.Null(custom.WhyNotClass(folder, kind, "soft centre"));
		var place = custom.AddClass(folder, kind, "soft centre");

		Assert.Equal("intheblack.extensions/Extensions/SoftCentre.cs", place.File);
		var files = Content(folder);
		var code = files["Extensions/SoftCentre.cs"];
		Assert.Contains("namespace InTheBlack.Extensions;", code);
		Assert.Contains($"[DeriveConfig(\"intheblack.softCentre\")]", code);
		Assert.Contains($"record SoftCentre {type}", code);
		Assert.Contains("class SoftCentreTests", files["Tests/SoftCentreTests.cs"]);
		Assert.Contains("new SoftCentre", files["Tests/SoftCentreTests.cs"]);
		// Nothing of the example is left that could be a second class of its name.
		Assert.All([code, files["Tests/SoftCentreTests.cs"]], static text => Assert.DoesNotMatch(@"\b(Smooth|RandomWait|ButtonAxis|BothPressed)(Tests)?\b", text));

		Assert.Equal("custom.class", Assert.Throws<ProfileException>(() => custom.AddClass(folder, kind, "Soft Centre")).Problems[0].Code);
	}

	[Theory]
	[InlineData("")]
	[InlineData("4 axes")]
	[InlineData("…")]
	// An example, a setting of the class itself, and what an example calculates with.
	[InlineData("Chord")]
	[InlineData("Delay")]
	[InlineData("Math")]
	public void ANameThatBreaksTheCode_IsRefused(string name)
	{
		var custom = Custom();
		Assert.NotNull(custom.WhyNotClass(null, CustomClassKind.Modifier, name));
		Assert.NotNull(custom.WhyNotClass(custom.Create(Id).Folder, CustomClassKind.Modifier, name));
	}

	[Fact]
	public void WithoutTests_OnlyTheClassIsAdded()
	{
		var custom = Custom();
		var folder = custom.Create(Id).Folder;
		Directory.Delete(Path.Combine(folder, "Tests"), recursive: true);

		custom.AddClass(folder, CustomClassKind.MacroAction, "Pause");

		Assert.True(File.Exists(Path.Combine(folder, "Extensions", "Pause.cs")));
		Assert.False(Directory.Exists(Path.Combine(folder, "Tests")));
	}

	/// <summary>Whoever publishes a package is found by it, so the project and the README have to say what the search asks for.</summary>
	[Fact]
	public void TheTag_IsTheSameEverywhere()
	{
		var project = CustomCodeTemplate.Files(Id, Version).Single(static file => file.Name == "Extensions/Extensions.csproj").Text;
		Assert.Contains($"<PackageTags>{NuGetFeed.Tag}</PackageTags>", project);
		Assert.Contains("SharpSticksExtensionPackageTags", project);
		Assert.All([NuGetFeed.Tag, ExtensionTags.Import], static tag => Assert.Contains($"`{tag}`", Readme()));
		Assert.All([ExtensionTags.Vendor, ExtensionTags.Device, ExtensionTags.Game], tag =>
		{
			Assert.Contains($"`{tag}<", Readme());
			Assert.Contains(tag, project);
		});
		Assert.All(ExtensionTags.SharedVendors, static vendor => Assert.Contains($"`{vendor:x4}`", Readme()));
	}

	[Fact]
	public void Readme_NamesEveryFile() =>
		Assert.All(CustomCodeTemplate.Files(Id, Version), static file => Assert.Contains($"`{file.Name}`", Readme()));

	[Fact]
	public void Readme_NamesOnlyWhatTheLibraryHas()
	{
		// Names of .NET, of the solution, of messages, and of the examples.
		string[] others =
		[
			"Extensions", "Tests", "Steps", "MouseAssist", "ButtonAxis", "NowRunning", "StickCurve", "StatusColor", "Delay", "Device", "NaN", "TState", "TValue", "TimeSpan",
			"ImmutableArray", "KeyNotFoundException", "IDisposable", "Assert.Equal", "Globals.Extensions", "NuGet.Config",
			"SharpSticks.Testing", "System.ComponentModel", "Ms", "All", "Thread.Sleep", "Console.WriteLine", "PackageId", "PackageTags", "Version", "IsAotCompatible", "Title", "Description",
			// What an importer writes into the profile.
			"Origin", "Differences", "Route",
			"SharpSticks", "Acme.SharpSticks.ButtonBox",
			// Generated, and in SharpSticks.Console, which this project doesn't use.
			"CustomTypes", "CustomTypes.All", "CustomTypes.TryGet", "CustomTypes.Exports", "BuildAndRunAsConsole",
		];
		Assembly[] library =
		[
			typeof(IAxisModifier).Assembly, typeof(OutputDevice).Assembly, typeof(FakeDeviceManager).Assembly, typeof(NamedKey).Assembly,
			typeof(ITimeSource).Assembly, typeof(BlendedAxisCurve).Assembly, typeof(LoadedProfile).Assembly,
		];
		var types = library.Distinct().SelectMany(static assembly => assembly.GetExportedTypes())
			.ToLookup(static type => type.Name.Split('`')[0]);
		var members = types.SelectMany(static group => group).SelectMany(static type => type.GetMembers()).Select(static member => member.Name).ToHashSet();

		var text = Fence().Replace(Readme(), string.Empty);
		var unknown = new List<string>();

		// The attributes, and that each has its line.
		string[] elsewhere = ["DisplayName", "Description", "assembly"];
		Assert.Contains($"`[assembly: {nameof(GenerateExtensionExportAttribute)[..^"Attribute".Length]}]`", text);
		var named = AttributeName().Matches(text).Select(static match => match.Groups["name"].Value).Except(elsewhere).ToHashSet();
		var existing = typeof(DeriveConfigAttribute).Assembly.GetExportedTypes()
			.Where(static type => type is { IsAbstract: false } && typeof(Attribute).IsAssignableFrom(type)
			                                                   && (typeof(SettingAttribute).IsAssignableFrom(type)
			                                                       || type.Name.StartsWith("Config", StringComparison.Ordinal) || type == typeof(DeriveConfigAttribute) || type == typeof(AdvancedSettingAttribute) || type == typeof(ChoosesOnlyAttribute) || type == typeof(PreviewAttribute) || type == typeof(ChoiceGridAttribute) || type == typeof(TestValueAttribute) || type == typeof(ShownWithoutRuleAttribute) || type == typeof(FollowsAxisAttribute) || type == typeof(OfferEachValueAttribute) || type == typeof(OfferedEntriesAttribute) || type == typeof(OfferedForAttribute) || type == typeof(ImportsFilesAttribute) || type == typeof(InPlaceOfAttribute) || type == typeof(ProfileSwitchAttribute)))
			.Select(static type => type.Name[..^"Attribute".Length]);
		Assert.Equal(existing.Order(), named.Order());

		foreach (Match match in ApiName().Matches(text))
		{
			var (first, second) = (match.Groups["first"].Value, match.Groups["second"].Value);
			var name = second.Length > 0 ? $"{first}.{second}" : first;
			if (others.Contains(name) || Regex.IsMatch(name, @"^[A-Z]{2,6}\d+$") || Regex.IsMatch(name, @"\.(props|csproj|slnx|cs|md)$"))
			{
				continue;
			}

			var isKnown = second.Length > 0
				? types[first].Any(type => type.GetMembers().Any(member => member.Name == second)
				                           || type.GetInterfaces().Any(parent => parent.GetMembers().Any(member => member.Name == second)))
				  // Such as context.TimeSource: the variable has no type here.
				  || char.IsLower(first[0]) && members.Contains(second)
				  // Such as HostInput.Mouse: a property and one of its members.
				  || !types.Contains(first) && members.Contains(first) && members.Contains(second)
				: types.Contains(first) || types.Contains(first + "Attribute") || members.Contains(first);
			if (!isKnown)
			{
				unknown.Add(name);
			}
		}

		Assert.Empty(unknown.Distinct());
	}

	[Fact]
	public void Readme_HasTheRealSignatures()
	{
		Assert.Equal("Double Apply(Double, SharpSticks.InputAbstractions.InputFrame, SharpSticks.InputAbstractions.ApplyMode)",
			typeof(IRuntimeInputModifier<double>).GetMethod("Apply")!.ToString());
		Assert.Contains("double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)", Readme());
		var core = typeof(StatefulRuntimeInputModifier<double, double>)
			.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic).Single(static method => method.Name == "Apply");
		Assert.True(core is { IsFamily: true, IsAbstract: true });
		Assert.Equal(["input", "frame", "state", "applyMode"], core.GetParameters().Select(static parameter => parameter.Name));
		Assert.Contains("protected override double Apply(double input, InputFrame frame, ref TState state, ApplyMode applyMode)", Readme());

		Assert.Equal("SharpSticks.InputAbstractions.MacroStatus Step(SharpSticks.InputAbstractions.MacroContext)",
			Assert.Single(typeof(IRuntimeMacroAction).GetMethods()).ToString());
		Assert.Contains("MacroStatus Step(MacroContext ctx)", Readme());
		Assert.Equal(["FillOutputs", "FillTargets", "FillAxes", "CreateRuntimeAction"], typeof(IMacroAction).GetMethods().Select(static method => method.Name));
		Assert.Equal(typeof(ICollection<ButtonTarget>), typeof(IMacroAction).GetMethod("FillTargets")!.GetParameters()[0].ParameterType);
		Assert.Contains("`void FillTargets(ICollection<ButtonTarget> targets)`", Readme());
		Assert.Equal(typeof(ICollection<OutputAxisBinding>), typeof(IMacroAction).GetMethod("FillAxes")!.GetParameters()[0].ParameterType);
		Assert.Contains("`void FillAxes(ICollection<OutputAxisBinding> axes)`", Readme());
		Assert.Equal(typeof(ICollection<OutputButtonBinding>), typeof(IMacroAction).GetMethod("FillOutputs")!.GetParameters()[0].ParameterType);
		Assert.Contains("`void FillOutputs(ICollection<OutputButtonBinding> outputs)`", Readme());
		Assert.Contains("`IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext)`", Readme());

		Assert.Equal("Double GetValue(SharpSticks.InputAbstractions.InputFrame)", Assert.Single(typeof(IRuntimeAxisSource).GetMethods()).ToString());
		Assert.Contains("double GetValue(InputFrame frame)", Readme());
		Assert.Equal("SharpSticks.InputAbstractions.IButtonStateSink CreateRuntimeSink(SharpSticks.InputAbstractions.IButtonSinkContext)", typeof(ButtonTarget).GetMethod("CreateRuntimeSink")!.ToString());
		Assert.Contains("`IButtonStateSink CreateRuntimeSink(IButtonSinkContext context)`", Readme());
		Assert.Equal("Void SetButtonState(Boolean)", Assert.Single(typeof(IButtonStateSink).GetMethods()).ToString());
		Assert.Contains("`void SetButtonState(bool pressed)`", Readme());
		Assert.Equal("Boolean IsPressed(SharpSticks.InputAbstractions.InputFrame)", Assert.Single(typeof(IRuntimeButtonSource).GetMethods()).ToString());
		Assert.Contains("bool IsPressed(InputFrame frame)", Readme());
		Assert.Equal(typeof(IRuntimeAxisSource), Assert.Single(typeof(IComputedAxisSource).GetMethods()).ReturnType);
		Assert.Equal(typeof(IRuntimeButtonSource), Assert.Single(typeof(IComputedButtonSource).GetMethods()).ReturnType);
		Assert.All([typeof(IComputedAxisSource), typeof(IComputedButtonSource)], static type => Assert.Equal("CreateRuntimeSource", type.GetMethods()[0].Name));
	}

	[Fact]
	public void Readme_HasEntriesThatAProfileCanHold()
	{
		var entries = Blocks("json");
		Assert.Equal(4, entries.Length);
		var macro = $$"""
		              { "kind": "macro", "id": "m", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 },
		                "onPress": [ {{entries[1]}} ] }
		              """;

		// Checked against the settings that the generator found in the examples.
		var output = $$"""
		               { "kind": "button", "id": "o", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 }, "target": {{entries[2]}} }
		               """;

		var profile = ProfileTestData.Load(ProfileTestData.Json($"{ProfileTestData.AxisRoute(extra: $", \"modifier\": {entries[0]}")}, {macro}, {output}"));
		var kinds = CustomTypes.All.InPackage(Id);

		Assert.Empty(ProfileValidator.Validate(profile, kinds));
		Assert.Equal(["The package 'Contoso.Extensions' is missing. This modifier needs it.", "The package 'Contoso.Extensions' is missing. This step needs it.", "The package 'Contoso.Extensions' is missing. This output needs it."],
			ProfileValidator.Validate(profile, CustomKinds.Empty).Select(static problem => problem.Message.Replace(Id, "Contoso.Extensions", StringComparison.Ordinal)));

		// This one is two parts of a profile.
		var json = JsonNode.Parse(ProfileTestData.Json())!.AsObject();
		foreach (var (name, part) in JsonNode.Parse(entries[3])!.AsObject())
		{
			json[name] = part!.DeepClone();
		}

		profile = ProfileTestData.Load(json.ToJsonString());
		Assert.Empty(ProfileValidator.Validate(profile, kinds));
		Assert.Contains(ProfileValidator.Validate(profile, CustomKinds.Empty), static problem => problem.Message.EndsWith("This input needs it.", StringComparison.Ordinal));
	}

	private static string[] Blocks(string language) =>
		[..Fence().Matches(Readme().ReplaceLineEndings("\n")).Where(match => match.Groups["language"].Value == language).Select(static match => match.Groups["text"].Value.Trim())];

	[GeneratedRegex(@"^```(?<language>\w*)\r?\n(?<text>.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline)]
	private static partial Regex Fence();

	[GeneratedRegex(@"`\[(?<name>\w+)")]
	private static partial Regex AttributeName();

	/// <summary>Inline code that starts with a type, a member, or a variable and a member.</summary>
	[GeneratedRegex(@"(?<=`)(?<first>[A-Z]\w+|[a-z]\w+(?=\.[A-Z]))(\.(?<second>[A-Za-z]\w*))?(?=[`(<\s])")]
	private static partial Regex ApiName();
}
