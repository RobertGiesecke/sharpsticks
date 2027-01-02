using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>
/// While the app imports a script, SharpSticks.ScriptExport takes the place of SharpSticks.Console. Both are compiled here
/// from their sources, because one program can't refer to both.
/// </summary>
public sealed class ScriptExportTests
{
	private const string Usings =
		"""
		global using System;
		global using System.Collections.Generic;
		global using System.Diagnostics.CodeAnalysis;
		global using System.IO;
		global using System.Linq;
		global using System.Threading;
		global using SharpSticks.Config;
		global using SharpSticks.InputAbstractions;
		global using SharpSticks.InputSynthesis;
		global using SharpSticks.OutputAbstractions;
		""";

	/// <summary>A script with devices that aren't there, and an output that fails if somebody opens it.</summary>
	private const string Script =
		"""
		using System.Collections.Immutable;
		using SharpSticks.Console;

		public static class Script
		{
			private static ConsoleExtensions<Input, Output>.BuildOptions Options(bool isCustom) => new()
			{
				Name = "Test",
				Routes = [new AxisBinding(0, Axis.X).RouteTo(new OutputAxisBinding(1, Axis.X), modifier: isCustom ? new Mine() : null)],
				PauseUnless = isCustom ? ProcessEvents.For("Game.exe").Focused : null, WhilePaused = [new() { Output = new(1, Axis.X), Position = BlockedAxisOutput.Keep }],
			};

			CALL
		}

		internal sealed record Mine : IAxisModifier
		{
			public void FillDevices(ICollection<int> deviceIds) { }
			public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
				where TInputDevice : JoystickDevice => throw new NotSupportedException();
		}

		internal sealed class Input : JoystickDevice, IJoystickDeviceWithFactory<Input>
		{
			public static IJoystickDeviceFactory<Input> Factory { get; } = new Inputs();
			public override bool TryReadState(out JoystickState state, out string? error) => throw new NotSupportedException();
			public override double ReadNormalizedAxisValue(in JoystickState state, AxisBinding binding) => throw new NotSupportedException();
			public override AxisDebugSample ReadAxisDebugSample(in JoystickState state, AxisBinding binding) => throw new NotSupportedException();

			private sealed class Inputs : IJoystickDeviceFactory<Input>
			{
				public PooledList<Input> EnumerateConnectedInputDevices() => new();
			}
		}

		internal sealed class Output(uint id) : OutputDevice(id), IOutputDeviceWithFactory<Output>
		{
			public static IOutputDeviceFactory<Output> Factory { get; } = new Outputs();
			public static uint MaxButtonCount => 128;
			public override void SetAxisValue(Axis axis, double normalizedValue) => throw new NotSupportedException();
			public override void SetButtonState(int buttonNumber, bool pressed) => throw new NotSupportedException();
			protected override void OnDispose() { }

			private sealed class Outputs : IOutputDeviceFactory<Output>
			{
				public IInputSynthesizer? InputSynthesizer => null;
				public PooledList<Output> EnumerateConnectedOutputDevices(IReadOnlyCollection<OutputDeviceRequest> requests, IReadOnlyList<JoystickDevice> availableInputs) =>
					throw new InvalidOperationException("An output device was opened.");
			}
		}
		""";

	private static CSharpCompilation Library(string name, string? call = null)
	{
		var source = Path.Combine(RepositoryFolder.Path, "src");
		string[] files =
		[
			..Directory.GetFiles(Path.Combine(source, name), "*.cs"),
			..name == "Console" ? [] : (string[])[Path.Combine(source, "Console", "ConsoleExtensions.cs"), Path.Combine(source, "Console", "GlobalUsings.cs")],
		];
		var options = new CSharpParseOptions(LanguageVersion.Preview);
		var compilation = CSharpCompilation.Create("SharpSticks." + name,
			[
				CSharpSyntaxTree.ParseText(Usings, options),
				..files.Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), options, file)),
				..call is null ? [] : (SyntaxTree[])[CSharpSyntaxTree.ParseText(Script.Replace("CALL", call), options)],
			],
			// Console must not need the profiles: they would be in every published script.
			((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
				.Where(path => Path.GetFileName(path) is var dll && !dll.StartsWith("SharpSticks.Tests", StringComparison.Ordinal)
				                                                && (name != "Console" || dll is not ("SharpSticks.Profiles.dll" or "SharpSticks.ProfileEditor.dll" or "sharpsticks.dll")))
				.Select(static path => MetadataReference.CreateFromFile(path)),
			new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
		Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
		return compilation;
	}

	private static MethodInfo Compiled(string library, string call)
	{
		using var file = new MemoryStream();
		Assert.True(Library(library, call).Emit(file, cancellationToken: TestContext.Current.CancellationToken).Success);
		return Assembly.Load(file.ToArray()).GetType("Script")!.GetMethod("Call")!;
	}

	/// <summary>A script compiles against the one or the other without a change.</summary>
	[Fact]
	public void Both_HaveTheSameSurface()
	{
		var console = Surface("Console");

		Assert.Contains(console, static member => member.Contains("BuildAndRunAsConsole", StringComparison.Ordinal));
		Assert.Contains(console, static member => member.Contains("RunAsConsole", StringComparison.Ordinal) && !member.Contains("Build", StringComparison.Ordinal));
		Assert.Equal(console, Surface("ScriptExport"));

		static string[] Surface(string name)
		{
			var format = SymbolDisplayFormat.CSharpErrorMessageFormat
				.WithGenericsOptions((SymbolDisplayGenericsOptions)~0)
				.WithMemberOptions((SymbolDisplayMemberOptions)~0)
				.WithParameterOptions((SymbolDisplayParameterOptions)~0);
			var found = new List<string>();
			Add(Library(name).Assembly.GlobalNamespace);
			return [..found.Order(StringComparer.Ordinal)];

			void Add(INamespaceOrTypeSymbol container)
			{
				foreach (var member in container.GetMembers())
				{
					if (member is INamespaceSymbol inner)
					{
						Add(inner);
					}
					else if (member.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal)
					{
						var attributes = member.GetAttributes().Select(static attribute => attribute.ToString()).Order(StringComparer.Ordinal);
						found.Add($"{member.Kind} {member.ToDisplayString(format)} {string.Join(' ', attributes)}");
						if (member is INamedTypeSymbol type)
						{
							Add(type);
						}
					}
				}
			}
		}
	}

	[Theory]
	[InlineData("export", true)]
	[InlineData("EXPORT", true)]
	[InlineData("other", false)]
	[InlineData(null, false)]
	public void Console_RefusesTheExport_InsteadOfStarting(string? first, bool isRefused)
	{
		var call = Compiled("Console", "public static bool Call(string[] args, TextWriter errors) => FactoryExtensions.RefusesExport(args, errors);");
		using var errors = new StringWriter();
		var before = Environment.ExitCode;
		try
		{
			Assert.Equal(isRefused, call.Invoke(null, [(string[])(first is null ? ["program"] : ["program", first, "-"]), errors]));
			Assert.Equal(isRefused ? 1 : before, Environment.ExitCode);
			Assert.Equal(isRefused ? "This program can't export its setup. Import the script in the SharpSticks editor." : "", errors.ToString().Trim());
		}
		finally
		{
			Environment.ExitCode = before;
		}
	}

	[Theory]
	[InlineData(false, 0)]
	[InlineData(true, 3)]
	public void ScriptExport_WritesTheSetup_AndOpensNoOutput(bool isCustom, int code)
	{
		var call = Compiled("ScriptExport",
			"public static int Call(bool isCustom, TextWriter output, TextWriter messages) => FactoryExtensions.Export<Input, Output>(Options(isCustom), output, messages);");
		using var output = new StringWriter();
		using var messages = new StringWriter();

		Assert.Equal(code, call.Invoke(null, [isCustom, output, messages]));

		var document = ProfileJson.Parse(output.ToString());
		Assert.Equal("Test", document.Name);
		Assert.Single(document.Routes!.Value);
		Assert.Equal(isCustom, messages.ToString().Contains("Mine", StringComparison.Ordinal));
		Assert.Equal(BlockedAxisBehavior.Keep, document.Outputs!.Single().Value.WhilePaused!["x"].Output);
		// Which programs pause a profile is set in the app, and somebody who has that in a script has to be told.
		Assert.Equal(isCustom, document.Origin?.Notes?.Any(static note => note.Code == "options.pause") == true);
	}

	/// <summary>A companion in pure code: its sentence is printed, and one that is needed keeps the script from starting.</summary>
	[Fact]
	public void AScript_SaysWhatIsWrongWithItsCompanions()
	{
		var call = Compiled("Console",
			"""
			public static void Call(bool isNeeded, TextWriter messages) => ConsoleCompanions.Start("Mine", [new Broken { IsNeeded = isNeeded }], [], [], messages).Dispose();

			private sealed class Broken : IProfileCompanion
			{
				public bool IsNeeded { get; init; }
				public CompanionAnswer Start(CompanionRequest request) => CompanionAnswer.Failed($"{request.ProfileName} has no driver.");
			}
			""");
		using var messages = new StringWriter();

		call.Invoke(null, [false, messages]);

		Assert.Equal($"Broken: Mine has no driver.{Environment.NewLine}", messages.ToString());
		Assert.Equal("Broken: Mine has no driver.", Assert.Throws<TargetInvocationException>(() => call.Invoke(null, [true, messages])).InnerException!.Message);
	}

	[Theory]
	[InlineData("ConsoleExtensions<Input, Output>.BuildRuntime(Options(false))")]
	[InlineData("FactoryExtensions.Build<Input, Output>(Options(false))")]
	[InlineData("FactoryExtensions.BuildFromConfig<Input, Output>(null!)")]
	[InlineData("((IOutputRuntimeContext<Input, Output>)null!).RunAsConsole()")]
	public void ScriptExport_StartsNothing(string code)
	{
		var call = Compiled("ScriptExport", $"public static void Call() => {code};");

		Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => call.Invoke(null, null)).InnerException);
	}
}