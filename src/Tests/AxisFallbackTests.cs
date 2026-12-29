using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SharpSticks.Generators;

namespace SharpSticks.Tests;

/// <summary>Where an axis rests, as the attributes of a script say it. Without the generator itself, which looks for the devices of this PC.</summary>
public sealed class AxisFallbackTests
{
	private static readonly ImmutableArray<MetadataReference> References =
	[
		..((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
			.Where(static path => !Path.GetFileName(path).StartsWith("SharpSticks.Tests", StringComparison.Ordinal))
			.Select(static path => MetadataReference.CreateFromFile(path)),
	];

	private static CSharpCompilation Compile(string attributes)
	{
		using var stream = typeof(AxisFallbackTests).Assembly.GetManifestResourceStream("GenerateDeviceInfosAttribute.cs")!;
		using var reader = new StreamReader(stream);
		return CSharpCompilation.Create("script",
		[
			CSharpSyntaxTree.ParseText(reader.ReadToEnd(), new(LanguageVersion.Preview), cancellationToken: TestContext.Current.CancellationToken),
			CSharpSyntaxTree.ParseText("using SharpSticks.InputAbstractions;\n" + attributes + "\npartial class Devices;", new(LanguageVersion.Preview), "script.cs",
				cancellationToken: TestContext.Current.CancellationToken),
		], References, new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
	}

	private static (ImmutableArray<AxisFallback> Fallbacks, Diagnostic[] Problems) Read(string attributes)
	{
		var compilation = Compile(attributes);
		var (fallbacks, problems) = AxisFallbacks.Read(compilation.GetTypeByMetadataName("Devices")!.GetAttributes(), compilation);
		return (fallbacks, [..problems.Select(static problem => problem.ToDiagnostic())]);
	}

	[Theory]
	[InlineData("""[AxisFallback("Stick", Axis.Z, AxisDefault.Center)]""", 0)]
	[InlineData("""[AxisFallback("Stick", Axis.Z, AxisDefault.Min)]""", -1)]
	[InlineData("""[AxisFallback("Stick", Axis.Z, AxisDefault.Max)]""", 1)]
	[InlineData("""[AxisFallback("Stick", Axis.Z, -0.8)]""", -0.8)]
	[InlineData("""[AxisFallback("Stick", Axis.Z, 0)]""", 0)]
	[InlineData("""[AxisFallback("Stick", Axis.Z, 1)]""", 1)]
	[InlineData("""[RenameAxis("Stick", Axis.Z, "Twist", FallbackTo = AxisDefault.Min)]""", -1)]
	[InlineData("""[RenameAxis("Stick", Axis.Z, "Twist", FallbackPosition = -0.8)]""", -0.8)]
	public void Position_IsReadFromEither(string attribute, double expected)
	{
		var (fallbacks, problems) = Read(attribute);

		Assert.Empty(problems);
		Assert.Equal(new("Stick", Axis.Z, expected), Assert.Single(fallbacks));
		Assert.Empty(Compile(attribute).GetDiagnostics(TestContext.Current.CancellationToken).Where(static problem => problem.Severity == DiagnosticSeverity.Error));
	}

	/// <summary>The generator runs before the constants with the names exist.</summary>
	[Fact]
	public void NameThatIsNotGeneratedYet_IsTheNameOfTheConstant()
	{
		var (fallbacks, problems) = Read("""
			[AxisFallback(DeviceNames.LeftStick, Axis.Slider1, -0.8)]
			[RenameAxis(DeviceNames.RightStick, Axis.Z, "Twist", FallbackTo = AxisDefault.Max)]
			""");

		Assert.Empty(problems);
		Assert.Equal([new("LeftStick", Axis.Slider1, -0.8), new("RightStick", Axis.Z, 1)], fallbacks);
		Assert.Equal(-0.8, AxisFallbacks.Of(fallbacks, Axis.Slider1, "Left Stick", "LeftStick"));
		Assert.Null(AxisFallbacks.Of(fallbacks, Axis.Slider1, "Right Stick", "RightStick"));
		Assert.Null(AxisFallbacks.Of(fallbacks, Axis.Slider2, "LeftStick"));
	}

	[Theory]
	[InlineData("""
		[RenameAxis("Stick", Axis.Z, "Twist")]
		[AxisFallback("Stick", Axis.Z, 0.5)]
		""")]
	[InlineData("""
		[RenameAxis("Stick", Axis.Z, "Twist", FallbackTo = AxisDefault.Center, FallbackPosition = 0)]
		[AxisFallback("Stick", Axis.Z, AxisDefault.Center)]
		[AxisFallback("Stick", Axis.Z, 0.0)]
		[AxisFallback("Stick", Axis.X, 0.5)]
		[AxisFallback("Other", Axis.Z, 0.5)]
		""")]
	public void Agreeing_OrNotSaid_IsNoProblem(string attributes) => Assert.Empty(Read(attributes).Problems);

	[Theory]
	[InlineData("""
		[RenameAxis("Stick", Axis.Z, "Twist", FallbackTo = AxisDefault.Center)]
		[AxisFallback("Stick", Axis.Z, /*here*/0.5)]
		""")]
	[InlineData("""
		[RenameAxis("Stick", Axis.Z, "Twist", FallbackTo = AxisDefault.Center, /*here*/FallbackPosition = 0.5)]
		""")]
	[InlineData("""
		[RenameDevice("VPC Stick", "Stick")]
		[AxisFallback("VPC Stick", Axis.Z, 0.0)]
		[AxisFallback(DeviceNames.Stick, Axis.Z, /*here*/0.5)]
		""")]
	[InlineData("""
		[AxisFallback(DeviceNames.VpcStick, Axis.Z, 0.0)]
		[AxisFallback("Stick", Axis.Z, /*here*/0.5)]
		[RenameDevice("VPC Stick", "Stick")]
		""")]
	public void Different_IsAnErrorAtTheSecond(string attributes)
	{
		var problem = Assert.Single(Read(attributes).Problems);

		Assert.Equal(("STICKS008", DiagnosticSeverity.Error), (problem.Id, problem.Severity));
		Assert.Equal("Axis Z of 'Stick' already rests at 0, and this says 0.5", problem.GetMessage());
		var line = problem.Location.GetLineSpan();
		Assert.Equal("script.cs", line.Path);
		Assert.StartsWith("/*here*/", attributes.Split('\n')[line.StartLinePosition.Line - 1][(line.StartLinePosition.Character - 8)..]);
	}

	[Fact]
	public void OutOfRange_IsAnError()
	{
		var (fallbacks, problems) = Read("""[AxisFallback("Stick", Axis.Z, 1.5)]""");

		Assert.Empty(fallbacks);
		Assert.Equal("STICKS009", Assert.Single(problems).Id);
	}

	[Fact]
	public void Initializer_IsCodeThatSetsIt()
	{
		Assert.Equal("", AxisFallbacks.Initializer(null));
		Assert.Equal(" { Neutral = -0.8 }", AxisFallbacks.Initializer(-0.8));
		Assert.Equal(new AxisBinding(0, Axis.X) { Neutral = -0.8 }, new AxisBinding(0, Axis.X).FallbackTo(-0.8));
	}

	[Fact]
	public void FallbackTo_OfAGroup_IsThatOfEachAxis()
	{
		var group = new AxisBinding(0, Axis.X).GroupWith(new AxisBinding(0, Axis.Y));

		Assert.Equal([-1.0, -1.0], group.FallbackTo(AxisDefault.Min).SourceAxes.Select(static axis => axis.Neutral!.Value));
		Assert.Equal([0.0, 0.0], group.FallbackTo(0).SourceAxes.Select(static axis => axis.Neutral!.Value));
	}
}
