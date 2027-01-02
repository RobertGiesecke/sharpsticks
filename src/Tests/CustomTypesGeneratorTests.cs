using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using SharpSticks.Config;
using SharpSticks.Generators.CustomTypes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What the generator for [DeriveConfig] refuses, and where it puts its code.</summary>
public sealed class CustomTypesGeneratorTests
{
	private const string Usings =
		"""
		using System;
		using System.Collections.Generic;
		using System.Collections.Immutable;
		using SharpSticks.InputAbstractions;

		""";

	private const string ModifierBody =
		"""
			public void FillDevices(ICollection<int> deviceIds) { }
			public IRuntimeAxisModifier CreateModifierRuntimeContext<T>(IRuntimeContext<T> context) where T : JoystickDevice => null!;
		""";

	private const string ActionBody =
		"""
			public void FillOutputs(ICollection<OutputButtonBinding> outputs) { }
			public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext context) => null!;
		""";

	private static readonly ImmutableArray<MetadataReference> References =
	[
		..((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
			.Where(static path => !Path.GetFileName(path).StartsWith("SharpSticks.Tests", StringComparison.Ordinal))
			.Select(static path => MetadataReference.CreateFromFile(path)),
	];

	private static string Modifier(string settings, string name = "test.a", string type = "A") =>
		$$"""
		[DeriveConfig("{{name}}")]
		public sealed record {{type}} : IAxisModifier
		{
			{{settings}}
		{{ModifierBody}}
		}

		""";

	private static CSharpCompilation Compilation(string code, OutputKind kind = OutputKind.DynamicallyLinkedLibrary,
		IEnumerable<MetadataReference>? references = null, LanguageVersion version = LanguageVersion.Preview) => CSharpCompilation.Create("My-Assembly.2nd.class",
		[CSharpSyntaxTree.ParseText(Usings + code, new(version), "code.cs", cancellationToken: TestContext.Current.CancellationToken)],
		references ?? References, new(kind, nullableContextOptions: NullableContextOptions.Enable));

	private static (string[] Ids, string? Code, string[] Errors) Run(CSharpCompilation compilation, AnalyzerConfigOptionsProvider? options = null,
		LanguageVersion version = LanguageVersion.Preview, IIncrementalGenerator? generator = null)
	{
		var driver = CSharpGeneratorDriver.Create([(generator ?? new CustomTypesGenerator()).AsSourceGenerator()], optionsProvider: options,
			parseOptions: new(version));
		var result = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken).GetRunResult();
		Assert.Null(Assert.Single(result.Results).Exception);
		return
		(
			[..result.Diagnostics.Select(static diagnostic => diagnostic.Id)],
			result.GeneratedTrees.SingleOrDefault()?.ToString(),
			[..output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
				.Select(static diagnostic => diagnostic.ToString())]
		);
	}

	[Theory]
	[InlineData("public object? Thing { get; init; }", "STICKS026")]
	[InlineData("public float Number { get; init; }", "STICKS026")]
	[InlineData("public ImmutableArray<int?> Numbers { get; init; } = [];", "STICKS026")]
	[InlineData("[ConfigIgnore] public required int Number { get; init; }", "STICKS027")]
	[InlineData("[Ratio] public int Number { get; init; }", "STICKS028")]
	[InlineData("[Ratio, Factor] public double Number { get; init; }", "STICKS028")]
	[InlineData("[Ratio] public double Number => 1;", "STICKS028")]
	[InlineData("[LayerName] public bool Flag { get; init; }", "STICKS028")]
	[InlineData("[OutputDevice] public int Device { get; init; }", "STICKS028")]
	[InlineData("[AxisInput] public IButtonSource? Source { get; init; }", "STICKS028")]
	[InlineData("[Ratio(Max = 2)] public double Number { get; init; }", "STICKS029")]
	[InlineData("[Factor(Min = 2, Max = 1)] public double Number { get; init; } = 2;", "STICKS029")]
	[InlineData("[Factor(Step = 0)] public double Number { get; init; }", "STICKS029")]
	[InlineData("[Exponent] public double Number { get; init; }", "STICKS030")]
	[InlineData("[Ratio(Min = 0.5)] public double Number { get; init; } = 0.4;", "STICKS030")]
	[InlineData("[ButtonNumber(\"Nothing\")] public int Button { get; init; }", "STICKS031")]
	[InlineData("public int One { get; init; } [ConfigName(\"one\")] public int Two { get; init; }", "STICKS032")]
	[InlineData("public int StickDeviceId { get; init; }", "STICKS033")]
	[InlineData("public string StickDeviceName { get; init; } = \"\";", "STICKS033")]
	[InlineData("[AdvancedSetting] public required int Number { get; init; }", "STICKS038")]
	public void BadSettings_AreCompileErrors(string setting, string id)
	{
		var (ids, _, errors) = Run(Compilation(Modifier(setting)));

		Assert.Equal([id], ids);
		// Nothing else is wrong, neither with the test nor with the generated code.
		Assert.Empty(errors);
	}

	[Theory]
	[InlineData("[OfferEachValue] public E One { get; init; }", null)]
	[InlineData("[OfferedEntries] public static ImmutableArray<OfferedEntry<A>> All => [];", null)]
	[InlineData("[OfferedEntries] public static IEnumerable<OfferedEntry<A>> All => [];", null)]
	[InlineData("[OfferEachValue] public int One { get; init; }", "STICKS042")]
	[InlineData("[OfferEachValue] public E One { get; init; } [OfferEachValue] public E Two { get; init; }", "STICKS042")]
	[InlineData("[OfferEachValue] public E One { get; init; } [OfferedEntries] public static ImmutableArray<OfferedEntry<A>> All => [];", "STICKS042")]
	[InlineData("[OfferedEntries] public static ImmutableArray<string> All => [];", "STICKS042")]
	[InlineData("[OfferedEntries] public static ImmutableArray<OfferedEntry<string>> All => [];", "STICKS042")]
	[InlineData("[OfferedEntries, ConfigIgnore] public ImmutableArray<OfferedEntry<A>> All => [];", "STICKS042")]
	[InlineData("[OfferedEntries] private static ImmutableArray<OfferedEntry<A>> All => [];", "STICKS042")]
	[InlineData("[InputDevice] public required string Device { get; init; } [OfferedFor] public static IEnumerable<OfferedEntry<A>> For(DeviceDescription device) => [];", null)]
	[InlineData("[InputDevice] public required InputDeviceRef Device { get; init; } [OfferedEntries] public static ImmutableArray<OfferedEntry<A>> All => []; [OfferedFor] public static ImmutableArray<OfferedEntry<A>> For(DeviceDescription device) => [];", null)]
	[InlineData("[OfferedFor] public static IEnumerable<OfferedEntry<A>> For(DeviceDescription device) => [];", "STICKS042")]
	[InlineData("[InputDevice(Vendor = 7, Products = [1, 2])] public required string Device { get; init; }", null)]
	[InlineData("[InputDevice(Products = [1, 2])] public required string Device { get; init; }", "STICKS049")]
	[InlineData("[InputDevice] public required string Device { get; init; } [OfferedFor] public static IEnumerable<OfferedEntry<A>> For() => [];", "STICKS042")]
	[InlineData("[InputDevice] public required string Device { get; init; } [OfferedFor] public static IEnumerable<string> For(DeviceDescription device) => [];", "STICKS042")]
	[InlineData("[InputDevice] public required string Device { get; init; } [OfferedFor] public IEnumerable<OfferedEntry<A>> For(DeviceDescription device) => [];", "STICKS042")]
	[InlineData("[InputDevice] public required string Device { get; init; } [OfferedFor] private static IEnumerable<OfferedEntry<A>> For(DeviceDescription device) => [];", "STICKS042")]
	public void WhatIsOfferedByName_IsChecked(string settings, string? id)
	{
		var (ids, _, errors) = Run(Compilation(Modifier(settings) + "public enum E { One, Two }"));

		Assert.Equal(id is null ? [] : [id], ids);
		Assert.Empty(errors);
	}

	/// <summary>What an output shows, and the previews of it.</summary>
	[Theory]
	[InlineData("public readonly record struct V { public E Red { get; init; } [Preview(PreviewAs.Color)] public string? P => null; }", null)]
	[InlineData("public enum V { One, Two }", null)]
	[InlineData("public readonly record struct V { public E Red { get; init; } [Preview] public string? P { get; init; } }", "STICKS040")]
	[InlineData("public readonly record struct V { public E Red { get; init; } [Preview] public int P => 1; }", "STICKS040")]
	[InlineData("public readonly record struct V { public double Red { get; init; } [Preview] public string? P => null; }", null)]
	[InlineData("public readonly record struct V { public E A { get; init; } public E B { get; init; } public E C { get; init; } public E D { get; init; } public E F { get; init; } public E G { get; init; } [Preview] public string? P => null; }", null)]
	[InlineData("public readonly record struct V { public string Red { get; init; } }", "STICKS026")]
	[InlineData("public readonly record struct V { public W Red { get; init; } } public readonly record struct W { public E Red { get; init; } }", "STICKS026")]
	public void WhatAnOutputShows_HasToBeStorable(string value, string? id)
	{
		var (ids, _, errors) = Run(Compilation(value +
			"""
			 public enum E { A, B, C, D }
			[DeriveConfig("test.lamp")]
			public sealed record Lamp : OutputTarget<V>
			{
				public override IOutputSink<V> CreateRuntimeSink(IOutputSinkContext context) => null!;
			}
			"""));

		Assert.Equal(id is null ? [] : [id], ids);
		Assert.Empty(errors);
	}

	private const string Rgb = "[InRange(0, 65535)] public ushort Red { get; init; } [InRange(0, 65535)] public ushort Green { get; init; } public ushort Plain { get; init; } public E Kind { get; init; } [Preview(PreviewAs.Color)] public System.Drawing.Color Color => default; public string? None => null; ";

	/// <summary>What says what a grid is made of has to be right, or nobody would know why there is none.</summary>
	[Theory]
	[InlineData("Across = [\"Red\", \"Kind\"], Down = [\"Green\"], Show = \"Color\"", null)]
	[InlineData("Down = [\"Kind\"]", null)]
	[InlineData("Across = [\"Blue\"]", "it has no setting 'Blue'")]
	[InlineData("Across = [\"Red\"], Down = [\"Red\"], Show = \"Color\"", "'Red' is in it twice")]
	[InlineData("Across = [\"Plain\"], Show = \"Color\"", "'Plain' needs a range or a set, so add [InRange] or [ChooseFrom]")]
	[InlineData("Across = [\"Red\"], Show = \"None\"", "'None' has no [Preview]")]
	[InlineData("Show = \"Color\"", "it needs a property in Across or Down")]
	[InlineData("Across = [\"Red\"]", "it has text on its tiles, so there can be at most 8 from left to right, and not 65536")]
	public void AGrid_IsMadeOfSettingsWithAnEnd(string grid, string? problem)
	{
		var compilation = Compilation($"[ChoiceGrid({grid})] public readonly record struct V {{ {Rgb} }}" +
			"""
			 public enum E { A, B, C, D }
			[DeriveConfig("test.lamp")]
			public sealed record Lamp : OutputTarget<V>
			{
				public override IOutputSink<V> CreateRuntimeSink(IOutputSinkContext context) => null!;
			}
			""");
		var (ids, _, errors) = Run(compilation);

		Assert.Equal(problem is null ? [] : ["STICKS044"], ids);
		Assert.Empty(errors);
		if (problem is not null)
		{
			var driver = CSharpGeneratorDriver.Create(new CustomTypesGenerator()).RunGenerators(compilation, TestContext.Current.CancellationToken);
			Assert.Contains(problem, Assert.Single(driver.GetRunResult().Diagnostics).GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
		}
	}

	[Theory]
	[InlineData("[InRange(0, 65535)] public ushort Amount { get; init; }", null)]
	[InlineData("[InRange(-5, 5, Step = 0.5)] public double Amount { get; init; }", null)]
	[InlineData("public byte Amount { get; init; } public short B { get; init; } = -3;", null)]
	[InlineData("[ChooseFrom(nameof(All))] public ushort Amount { get; init; } public static System.ReadOnlySpan<ushort> All => [1, 2];", null)]
	[InlineData("[ChooseFrom(nameof(All))] public int Amount { get; init; } public static int[] All => [1, 2];", null)]
	[InlineData("[ChooseFrom(nameof(All))] public double Amount { get; init; } public static ImmutableArray<double> All => [1, 2];", null)]
	[InlineData("[InRange(5, 0)] public int Amount { get; init; }", "STICKS029")]
	[InlineData("[InRange(0, 300)] public byte Amount { get; init; }", "STICKS029")]
	[InlineData("[InRange(0, 1.5)] public int Amount { get; init; }", "STICKS029")]
	[InlineData("[InRange(1, 5)] public int Amount { get; init; }", "STICKS030")]
	[InlineData("[InRange(0, 5)] public string Amount { get; init; } = \"\";", "STICKS028")]
	[InlineData("[ChooseFrom(\"All\")] public int Amount { get; init; }", "STICKS028")]
	[InlineData("[ChooseFrom(nameof(All))] public int Amount { get; init; } public static long[] All => [1, 2];", "STICKS028")]
	[InlineData("[ChooseFrom(nameof(All))] public int Amount { get; init; } [ConfigIgnore] public int[] All => [1, 2];", "STICKS028")]
	public void ANumber_HasARangeOrASet(string settings, string? id)
	{
		var (ids, _, errors) = Run(Compilation(Modifier(settings)));

		Assert.Equal(id is null ? [] : [id], ids);
		Assert.Empty(errors);
	}

	[Theory]
	[InlineData("[Secret] public string? A { get; init; }", null)]
	[InlineData("public int Port { get; init; } = 80; public System.TimeSpan Wait { get; init; }", null)]
	[InlineData("[Secret] public int A { get; init; }", "STICKS028")]
	[InlineData("[InputDevice] public int A { get; init; }", "STICKS026")]
	[InlineData("public IButtonSource? A { get; init; }", "STICKS026")]
	[InlineData("public Other? A { get; init; }", "STICKS026")]
	public void AConnection_HasNothingOfAProfile(string setting, string? id)
	{
		const string client = "public override System.IO.MemoryStream CreateRuntimeClient(IConnectionContext context) => null!;";
		var (ids, _, errors) = Run(Compilation($$"""
			[DeriveConfig("test.other")] public sealed record Other : Connection<System.IO.MemoryStream> { {{client}} }
			[DeriveConfig("test.server")] public sealed record Server : Connection<System.IO.MemoryStream> { {{setting}} {{client}} }
			"""));
		Assert.Equal(id is null ? [] : [id], ids);
		Assert.Empty(errors);
	}

	[Theory]
	[InlineData("public Server S { get; init; } = new();", null)]
	[InlineData("public Server? S { get; init; }", null)]
	[InlineData("public required Server S { get; init; }", null)]
	[InlineData("public ImmutableArray<Server> S { get; init; }", "STICKS026")]
	[InlineData("public Unnamed? S { get; init; }", "STICKS026")]
	[InlineData("[Secret] public string? S { get; init; }", "STICKS043")]
	public void AType_TakesAConnection_ButNoSecret(string setting, string? id)
	{
		const string client = "public override System.IO.MemoryStream CreateRuntimeClient(IConnectionContext context) => null!;";
		var (ids, _, errors) = Run(Compilation($$"""
			[DeriveConfig("test.server")] public sealed record Server : Connection<System.IO.MemoryStream> { {{client}} }
			public sealed record Unnamed : Connection<System.IO.MemoryStream> { {{client}} }
			""" + Modifier(setting)));
		Assert.Equal(id is null ? [] : [id], ids);
		Assert.Empty(errors);
	}

	[Theory]
	[InlineData("public double A { get; init; } = 1; [Duration] public double B { get; init; } = 5; public E C { get; init; } public string D { get; init; } = \"\"; public int F { get; init; } public TimeSpan G { get; init; }", null)]
	[InlineData("public double? A { get; init; }", "STICKS053")]
	[InlineData("public ImmutableArray<int> A { get; init; } = [];", "STICKS053")]
	[InlineData("public IButtonSource? A { get; init; }", "STICKS053")]
	public void SharedSettings_HaveValuesWithUsualOnes(string settings, string? id)
	{
		var (ids, _, errors) = Run(Compilation($"[DeriveConfig(\"test.pace\")] public sealed record Pace : SharedSettings<Pace> {{ {settings} }} public enum E {{ One, Two }}"));
		Assert.Equal(id is null ? [] : [id], ids);
		Assert.Empty(errors);
	}

	[Theory]
	[InlineData("public TapTimes? Times { get; init; } [Duration, InPlaceOf(nameof(Times), nameof(TapTimes.LongestMs))] public double? WithinMs { get; init; }", null)]
	[InlineData("public TapTimes? Times { get; init; } [InPlaceOf(nameof(Times), nameof(TapTimes.LongestMs))] public double WithinMs { get; init; }", "STICKS052")]
	[InlineData("public TapTimes? Times { get; init; } [InPlaceOf(nameof(Times), nameof(TapTimes.LongestMs))] public int? WithinMs { get; init; }", "STICKS052")]
	[InlineData("public TapTimes? Times { get; init; } [InPlaceOf(nameof(Times), \"Longest\")] public double? WithinMs { get; init; }", "STICKS052")]
	[InlineData("public double? Times { get; init; } [InPlaceOf(nameof(Times), nameof(TapTimes.LongestMs))] public double? WithinMs { get; init; }", "STICKS052")]
	public void InPlaceOf_NamesAValueOfSharedSettings(string settings, string? id)
	{
		var (ids, code, errors) = Run(Compilation(Modifier(settings)));
		Assert.Equal(id is null ? [] : [id], ids);
		Assert.Empty(errors);
		if (id is null)
		{
			Assert.Contains("InPlaceOf = \"longestMs\"", code);
			Assert.Contains("SharedSettings = \"tapTimes\"", code);
		}
	}

	/// <summary>In the value, or in the output.</summary>
	[Theory]
	[InlineData("[TestValue] public static V Test => new() { Red = 1 };", "", null)]
	[InlineData("", "[TestValue] public static V Test => new() { Red = 1 };", null)]
	[InlineData("[TestValue] internal static V Test { get; } = new() { Red = 1 };", "", null)]
	[InlineData("[TestValue] public V Test => new() { Red = 1 };", "", "it has to be static")]
	[InlineData("[TestValue] private static V Test => new() { Red = 1 };", "", "can't read it")]
	[InlineData("[TestValue] public static int Test => 1;", "", "'Lamp' shows a 'V'")]
	[InlineData("[TestValue] public static V? Test => null;", "", "'Lamp' shows a 'V'")]
	[InlineData("[TestValue] public static V A => default; [TestValue] public static V B => default;", "", "'A' is the test value already")]
	[InlineData("[TestValue] public static V A => default;", "[TestValue] public static V B => default;", "'B' is the test value already")]
	public void ATestValue_IsOneOfWhatTheOutputShows(string value, string output, string? problem) => CheckTestValue(
		$$"""
		public readonly record struct V { public int Red { get; init; } {{value}} }
		[DeriveConfig("test.lamp")] public sealed record Lamp : OutputTarget<V> { {{output}} public override IOutputSink<V> CreateRuntimeSink(IOutputSinkContext context) => null!; }
		""", problem);

	[Theory]
	[InlineData("public static V Test => V.Two;", null)]
	[InlineData("public static int Test => 1;", "'Lamp' shows a 'V'")]
	public void ATestValue_OfAnEnum_IsInTheOutput(string property, string? problem) => CheckTestValue(
		$$"""
		public enum V { One, Two }
		[DeriveConfig("test.lamp")] public sealed record Lamp : OutputTarget<V> { [TestValue] {{property}} public override IOutputSink<V> CreateRuntimeSink(IOutputSinkContext context) => null!; }
		""", problem);

	[Fact]
	public void ATestValue_IsOnlyForAnOutputWithValues() => CheckTestValue(Modifier("[TestValue] public static A Test => new();"), "only an output with values");

	private static void CheckTestValue(string code, string? problem)
	{
		var compilation = Compilation(code);
		var (ids, _, errors) = Run(compilation);

		Assert.Equal(problem is null ? [] : ["STICKS045"], ids);
		Assert.Empty(errors);
		if (problem is not null)
		{
			var driver = CSharpGeneratorDriver.Create(new CustomTypesGenerator()).RunGenerators(compilation, TestContext.Current.CancellationToken);
			Assert.Contains(problem, Assert.Single(driver.GetRunResult().Diagnostics).GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
		}
	}

	private const string Output = " public override IOutputSink<V> CreateRuntimeSink(IOutputSinkContext context) => null!; }";

	private static (string[] Defaults, string[] Messages) PartDefaults(string value)
	{
		var compilation = Compilation(value + " public enum E { Off, Half, Full } [DeriveConfig(\"test.lamp\")] public sealed record Lamp : OutputTarget<V> {" + Output);
		var (_, code, errors) = Run(compilation);
		Assert.Empty(errors);
		var found = CSharpGeneratorDriver.Create(new CustomTypesGenerator()).RunGenerators(compilation, TestContext.Current.CancellationToken).GetRunResult().Diagnostics;
		return ([..System.Text.RegularExpressions.Regex.Matches(code ?? "", "DefaultJson = \"((?:[^\"\\\\]|\\\\.)*)\"").Select(static match => match.Groups[1].Value.Replace("\\\"", "\""))],
			[..found.Select(static one => $"{one.Id} {one.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")]);
	}

	/// <summary>A struct only has the defaults in its code with a constructor, and an empty one changes nothing about them.</summary>
	[Theory]
	[InlineData("public readonly record struct V { public V() { } public int A { get; init; } = 3; public E B { get; init; } = E.Full; }", "3", "\"full\"")]
	[InlineData("public readonly record struct V { public V() { } public int A { get; init; } public bool B { get; init; } = true; }", "0", "true")]
	[InlineData("public readonly record struct V { public int A { get; init; } public E B { get; init; } }", "0", "\"off\"")]
	[InlineData("public readonly record struct V(int A, E B) { public V() : this(4, B: E.Half) { } }", "4", "\"half\"")]
	[InlineData("public readonly record struct V(int A, E B = E.Half) { public V() : this(5) { } }", "5", "\"half\"")]
	[InlineData("public readonly record struct V(int A, E B);", "0", "\"off\"")]
	public void TheDefaultsOfAStruct_AreRead(string value, string first, string second)
	{
		var (defaults, messages) = PartDefaults(value);
		Assert.Empty(messages);
		Assert.Equal([first, second], defaults);
	}

	[Theory]
	[InlineData("public readonly record struct V { public V() => A = 3; public int A { get; init; } = 2; }", "because the constructor of 'V' has code")]
	[InlineData("public readonly record struct V { public V() { A = 3; } public int A { get; init; } }", "because the constructor of 'V' has code")]
	[InlineData("public readonly record struct V { public V() { } public int A { get; init; } = System.Environment.ProcessorCount; }", "because it isn't a fixed value")]
	[InlineData("public readonly record struct V(int A) { public V() : this(System.Environment.ProcessorCount) { } }", "because the constructor of 'V' doesn't give it a fixed value")]
	public void ADefaultOfAStruct_ThatCantBeRead_IsSaid(string value, string why)
	{
		var message = Assert.Single(PartDefaults(value).Messages);
		Assert.StartsWith("STICKS046 The editor can't read the default of 'A', ", message, StringComparison.Ordinal);
		Assert.Contains(why, message, StringComparison.Ordinal);
	}

	/// <summary>Nobody has written the 0 that is out of range.</summary>
	[Theory]
	[InlineData("public readonly record struct V { [InRange(1, 7)] public int A { get; init; } }", "'= 1;', and add 'public V() { }'")]
	[InlineData("public readonly record struct V { public V() { } [InRange(2, 7)] public int A { get; init; } }", "'= 2;'")]
	[InlineData("public readonly record struct V([property: InRange(1, 7)] int A);", "'public V() : this(1) { }'")]
	[InlineData("public readonly record struct V { public V() { } [InRange(1, 7)] public int A { get; init; } = 9; }", "The default of 'A' is 9, which its own range doesn't allow")]
	public void ADefaultOutOfRange_SaysHowToGiveOne(string value, string says)
	{
		var message = Assert.Single(PartDefaults(value).Messages);
		Assert.StartsWith("STICKS030 ", message, StringComparison.Ordinal);
		Assert.Contains(says, message, StringComparison.Ordinal);
	}

	private static string WithRest(string setting) =>
		"public readonly record struct V(int A, E B) { public static V Dim => new(1, E.Half); } public enum E { Off, Half, Full } [DeriveConfig(\"test.lamp\")] public sealed record Lamp : OutputTarget<V> { " + setting + Output;

	[Theory]
	[InlineData("[ShownWithoutRule] public V Rest { get; init; }", "{\"a\":0,\"b\":\"off\"}")]
	[InlineData("[ShownWithoutRule] public V Rest { get; init; } = new(2, E.Full);", "{\"a\":2,\"b\":\"full\"}")]
	[InlineData("[ShownWithoutRule] public V Rest { get; init; } = new() { B = E.Full };", "{\"a\":0,\"b\":\"full\"}")]
	[InlineData("[ShownWithoutRule] public V Rest { get; init; } = V.Dim;", "{\"a\":1,\"b\":\"half\"}")]
	public void WhatIsShownWithoutARule_HasItsDefault(string setting, string json)
	{
		var (ids, code, errors) = Run(Compilation(WithRest(setting)));
		Assert.Empty(ids);
		Assert.Empty(errors);
		Assert.Contains("ShownWithoutRule = true", code);
		Assert.Contains(json.Replace("\"", "\\\""), code);
	}

	[Theory]
	[InlineData("[ShownWithoutRule] public int Rest { get; init; }", "it has to be a 'V', like what the rules show")]
	[InlineData("[ShownWithoutRule] public V? Rest { get; init; }", "it has to be a 'V', like what the rules show")]
	[InlineData("[ShownWithoutRule] public V One { get; init; } [ShownWithoutRule] public V Two { get; init; }", "'One' has it already")]
	[InlineData("[ShownWithoutRule] public V Rest { get; init; } = new(System.Environment.ProcessorCount, E.Off);", "the editor can't read its default")]
	[InlineData("[ShownWithoutRule] public required V Rest { get; init; }", null)]
	public void WhatIsShownWithoutARule_HasToBeWhatTheRulesShow(string setting, string? problem) => CheckRest(WithRest(setting), problem);

	[Fact]
	public void OnlyAnOutputWithValues_ShowsSomethingWithoutARule() => CheckRest(Modifier("[ShownWithoutRule] public int Rest { get; init; }"), "only an output with values has rules");

	private const string Shows = " [DeriveConfig(\"test.lamp\")] public sealed record Lamp : OutputTarget<V> {" + Output;

	[Theory]
	[InlineData("public readonly record struct V([property: FollowsAxis] int A, [property: FollowsAxis] E B, bool C); public enum E { Off, Half, Full }" + Shows, null)]
	[InlineData("public readonly record struct V([property: FollowsAxis] bool A);" + Shows, "there is nothing between on and off")]
	[InlineData("public readonly record struct V(int A); [FollowsAxis]" + Shows, "what it shows has parts, so put it on those of 'V' that can go along")]
	public void OnlyNumbersAndChoicesInOrder_FollowAnAxis(string code, string? problem) => CheckRest(code, problem, "STICKS048");

	private static void CheckRest(string code, string? problem, string id = "STICKS047")
	{
		var found = CSharpGeneratorDriver.Create(new CustomTypesGenerator()).RunGenerators(Compilation(code), TestContext.Current.CancellationToken).GetRunResult().Diagnostics;
		if (problem is null)
		{
			Assert.Empty(found);
			return;
		}

		var one = Assert.Single(found);
		Assert.Equal(id, one.Id);
		Assert.Contains(problem, one.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
	}

	[Fact]
	public void AnOutputThatIsOnlyOnOrOff_IsAButtonTarget()
	{
		var (ids, _, errors) = Run(Compilation("""[DeriveConfig("test.lamp")] public sealed record Lamp : OutputTarget<bool> { public override IOutputSink<bool> CreateRuntimeSink(IOutputSinkContext context) => null!; }"""));
		Assert.Equal(["STICKS041"], ids);
		Assert.Empty(errors);
	}

	[Theory]
	[InlineData("[DeriveConfig(\"a\")] public sealed class A : IAxisModifier {{{0}}}", "STICKS020")]
	[InlineData("[DeriveConfig(\"a\")] public abstract record A : IAxisModifier {{{0}}}", "STICKS020")]
	[InlineData("[DeriveConfig(\"a\")] public sealed record A<X> : IAxisModifier {{{0}}}", "STICKS020")]
	[InlineData("[DeriveConfig(\"a\")] public sealed record A(int B) : IAxisModifier {{{0}}}", "STICKS020")]
	[InlineData("[DeriveConfig(\"a\")] public sealed record A;", "STICKS021")]
	[InlineData("[DeriveConfig(\"a\")] public sealed record A : IAxisModifier, IMacroAction {{{0}{1}}}", "STICKS021")]
	[InlineData("static class B {{ [DeriveConfig(\"a\")] private sealed record A : IAxisModifier {{{0}}} }}", "STICKS023")]
	[InlineData("[DeriveConfig(\"a\")] file sealed record A : IAxisModifier {{{0}}}", "STICKS023")]
	[InlineData("[DeriveConfig(\"\")] public sealed record A : IAxisModifier {{{0}}}", "STICKS024")]
	[InlineData("[DeriveConfig(\"my modifier\")] public sealed record A : IAxisModifier {{{0}}}", "STICKS024")]
	[InlineData("[DeriveConfig(\"axisZone\")] public sealed record A : IAxisModifier {{{0}}}", "STICKS037")]
	[InlineData("[DeriveConfig(\"program\")] public sealed record A : IAxisModifier {{{0}}}", "STICKS037")]
	[InlineData("[DeriveConfig(\"buttonState\")] public sealed record A : IAxisModifier {{{0}}}", "STICKS037")]
	[InlineData("[DeriveConfig(\"a\")] public sealed record A : IMacroAction {{ public IAxisModifier? M {{ get; init; }} {1}}}", "STICKS026")]
	[InlineData("[DeriveConfig(\"a\")] public sealed record A : IAxisModifier, IComputedAxisSource {{{0}{2}}}", "STICKS021")]
	[InlineData("[DeriveConfig(\"a\")] public sealed record A : IUncenteredComputedAxisSource {{ public IMacroAction? M {{ get; init; }} {2} {3}}}", "STICKS026")]
	public void BadTypes_AreCompileErrors(string code, string id)
	{
		const string fillDevices = "public void FillDevices(ICollection<int> deviceIds) { }";
		const string sourceBody =
			"public IRuntimeAxisSource CreateRuntimeSource<T>(IRuntimeContext<T> context) where T : JoystickDevice => null!;";
		var (ids, _, errors) = Run(Compilation(string.Format(code, ModifierBody, ActionBody, sourceBody, fillDevices)));

		Assert.Equal([id], ids);
		Assert.Empty(errors);
	}

	[Theory]
	[InlineData("IAxisSource")]
	[InlineData("IButtonSource")]
	public void WhatTheRuntimeCantRunYet_IsRefusedByName(string type)
	{
		// The members are missing, which is not what this is about.
		var compilation = Compilation($"[DeriveConfig(\"a\")] public sealed record A : {type};");
		var result = CSharpGeneratorDriver.Create(new CustomTypesGenerator())
			.RunGenerators(compilation, TestContext.Current.CancellationToken).GetRunResult();

		var diagnostic = Assert.Single(result.Diagnostics);
		Assert.Equal("STICKS022", diagnostic.Id);
		Assert.Contains(type, diagnostic.GetMessage());
		Assert.Equal("code.cs", diagnostic.Location.GetLineSpan().Path);
	}

	/// <summary>Every type that the README names. The first ones are values, which can go wrong as nullable ones.</summary>
	[Theory]
	[InlineData("double")]
	[InlineData("int")]
	[InlineData("uint")]
	[InlineData("bool")]
	[InlineData("DayOfWeek")]
	[InlineData("TimeSpan")]
	[InlineData("InputDeviceRef")]
	[InlineData("OutputDeviceRef")]
	[InlineData("LayerReference")]
	[InlineData("SharpSticks.InputSynthesis.Keyboard.Key")]
	[InlineData("SharpSticks.InputSynthesis.Mouse.MouseButton")]
	[InlineData("string")]
	[InlineData("IAxisSource")]
	[InlineData("AxisBinding")]
	[InlineData("MouseAxisBinding")]
	[InlineData("IButtonSource")]
	[InlineData("ButtonBinding")]
	[InlineData("KeyBinding")]
	[InlineData("MouseButtonBinding")]
	[InlineData("ProcessCondition")]
	[InlineData("ButtonTarget")]
	[InlineData("OutputButtonBinding")]
	[InlineData("KeyTarget")]
	[InlineData("MouseButtonTarget")]
	[InlineData("ScrollTarget")]
	[InlineData("IAxisModifier")]
	[InlineData("AxisCurve")]
	[InlineData("AxisBindingWithModifier")]
	[InlineData("ModifierChain")]
	[InlineData("SharpSticks.Config.BlendedAxisCurve")]
	[InlineData("SharpSticks.Config.WhenButtonPressedAxisModifier")]
	[InlineData("IMacroAction")]
	public void EveryType_WorksInEveryForm(string type)
	{
		var (ids, _, errors) = Run(Compilation(Modifier(
			$$"""
			public required {{type}} Plain { get; init; }
			public {{type}}? Nullable { get; init; }
			public required {{type}}? Both { get; init; }
			public ImmutableArray<{{type}}> List { get; init; } = [];
			public ImmutableArray<{{type}}>? NullableList { get; init; }
			""")));

		Assert.Empty(ids);
		Assert.Empty(errors);
	}

	[Theory]
	[InlineData("[InputDevice] public int? Setting { get; init; }")]
	[InlineData("[InputDevice] public string? Setting { get; init; }")]
	[InlineData("[OutputDevice] public uint? Setting { get; init; }")]
	[InlineData("[OutputDevice] public string? Setting { get; init; }")]
	[InlineData("[OutputDevice] public string Setting { get; init; } = \"\";")]
	[InlineData("[OutputDevice] public ImmutableArray<string> Setting { get; init; } = [];")]
	[InlineData("[OutputDevice] public string? Device { get; init; } [ButtonNumber(nameof(Device))] public int? Setting { get; init; }")]
	[InlineData("[LayerName] public string? Setting { get; init; }")]
	[InlineData("[LayerName] public LayerReference? Setting { get; init; }")]
	[InlineData("[ProcessName] public string? Setting { get; init; }")]
	[InlineData("[Ratio] public double? Setting { get; init; }")]
	[InlineData("[MouseCounts] public int? Setting { get; init; }")]
	[InlineData("[Duration(Max = 5)] public TimeSpan? Setting { get; init; }")]
	[InlineData("public InputDeviceRef Device { get; init; } [ButtonNumber(nameof(Device))] public int? Setting { get; init; }")]
	public void NullableSettingsWithAnAttribute_Work(string setting)
	{
		var (ids, _, errors) = Run(Compilation(Modifier(setting)));

		Assert.Empty(ids);
		Assert.Empty(errors);
	}

	/// <summary>The classes that new solutions for the user's own code start with, and that their README shows.</summary>
	[Fact]
	public void TheExamplesForUsers_Compile()
	{
		var assembly = typeof(CustomTypesGeneratorTests).Assembly;
		var trees = assembly.GetManifestResourceNames()
			.Where(static name => name.StartsWith("CustomCodeFiles/", StringComparison.Ordinal) && name.EndsWith(".cs", StringComparison.Ordinal)
				&& !name.EndsWith("Tests.cs", StringComparison.Ordinal))
			.Select(name =>
			{
				using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
				return CSharpSyntaxTree.ParseText(reader.ReadToEnd(), new(LanguageVersion.Preview), name, cancellationToken: TestContext.Current.CancellationToken);
			}).ToArray();
		// What the project file of such a solution adds to every file.
		const string globalUsings =
			"global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq; global using System.Threading; global using System.Threading.Tasks; global using SharpSticks.InputAbstractions; "
			+ "global using SharpSticks.OutputAbstractions; global using SharpSticks.InputSynthesis; global using SharpSticks.Shared; global using SharpSticks.Config;";
		var compilation = CSharpCompilation.Create("Globals.Extensions",
			[..trees, CSharpSyntaxTree.ParseText(globalUsings, new(LanguageVersion.Preview), cancellationToken: TestContext.Current.CancellationToken)],
			References, new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

		var (ids, code, errors) = Run(compilation);

		Assert.Empty(ids);
		Assert.Empty(errors);
		foreach (var name in (string[])["globals.mouseAssist", "globals.smooth", "globals.steps", "globals.chord", "globals.randomWait", "globals.buttonAxis", "globals.bothPressed", "globals.statusFile", "globals.wordInFile", "globals.lineServer", "globals.wordFromServer", "globals.buttonList", "globals.nowRunning"])
		{
			Assert.Contains($"\"{name}\"", code);
		}
	}

	[Fact]
	public void TwoTypesWithOneName_AreACompileError()
	{
		var (ids, _, errors) = Run(Compilation(Modifier("") + Modifier("", type: "B")));

		Assert.Equal(["STICKS025"], ids);
		Assert.Empty(errors);
	}

	[Fact]
	public void ALibrary_HasAPublicListInItsOwnNamespace()
	{
		var (ids, _, errors) = Run(Compilation(Modifier("") + "class User { object All => global::My_Assembly._2nd.@class.CustomTypes.All; }"));

		Assert.Empty(ids);
		Assert.Empty(errors);
	}

	[Fact]
	public void AProgram_HasAnInternalListWithoutNamespace()
	{
		var (ids, code, errors) = Run(Compilation("_ = CustomTypes.All;\n" + Modifier(""), OutputKind.ConsoleApplication));

		Assert.Empty(ids);
		Assert.Empty(errors);
		Assert.Contains("internal static class CustomTypes", code);
	}

	/// <summary>People read this code, so its lists have one element per line.</summary>
	[Fact]
	public void TheList_IsReadable()
	{
		var (ids, code, errors) = Run(Compilation(
			Modifier("""
			         [Ratio, System.ComponentModel.Description("How \"far\".")] public double First { get; init; } = 0.5;
			         	public DayOfWeek? Day { get; init; }
			         """) + Modifier("", "test.b", "B")));

		Assert.Empty(ids);
		Assert.Empty(errors);
		Assert.Contains(
			"""
				public static global::SharpSticks.Profiles.CustomKinds All { get; } =
				[
					new global::SharpSticks.Profiles.CustomKind<global::A>()
					{
						Create = Create0,
						Write = Write0,
						Schema = new()
						{
							Type = "test.a",
							Category = "modifier",
							Code = "A",
							Properties =
							[
								new() { Name = "first", Value = "ratio", DefaultJson = "0.5", Min = 0D, Max = 1D, Description = "How \"far\"." },
								new() { Name = "day", Value = "enum", Nullable = true, DefaultJson = "null", Options = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"], Code = "System.DayOfWeek" },
							],
						},
					},
					new global::SharpSticks.Profiles.CustomKind<global::B>()
					{
						Create = Create1,
						Write = Write1,
						Schema = new()
						{
							Type = "test.b",
							Category = "modifier",
							Code = "B",
							Properties = [],
						},
					},
				];

			""".ReplaceLineEndings(), code!.ReplaceLineEndings());
	}

	[Theory]
	[InlineData(LanguageVersion.CSharp10, "STICKS036")]
	[InlineData(LanguageVersion.CSharp11, "STICKS036")]
	[InlineData(LanguageVersion.CSharp12, null)]
	public void AnOldLanguageVersion_IsRefusedByName(LanguageVersion version, string? id)
	{
		var (ids, code, errors) = Run(Compilation(Modifier("[Ratio] public double Number { get; init; }"), version: version), version: version);

		Assert.Equal(id is null ? [] : [id], ids);
		Assert.Equal(id is null, code is not null);
		Assert.Empty(errors);
	}

	[Fact]
	public void WithoutAMarkedType_NothingIsWritten() => Assert.Null(Run(Compilation("public class A;")).Code);

	[Fact]
	public void WithoutTheProfilesLibrary_ThereIsAWarning()
	{
		var references = References.Where(static reference => Path.GetFileName(reference.Display) != "SharpSticks.Profiles.dll");
		var (ids, code, errors) = Run(Compilation(Modifier(""), references: references));

		Assert.Equal(["STICKS034"], ids);
		Assert.Null(code);
		Assert.Empty(errors);
	}

	/// <summary>A script says <c>CustomTypes = CustomTypes.All</c> for its import. Without the profile format, it only has to compile.</summary>
	[Fact]
	public void AScriptThatOnlyRuns_GetsAnEmptyList()
	{
		const string console = "namespace SharpSticks.Console { public static class ConsoleExtensions; }";
		var references = References.Where(static reference => Path.GetFileName(reference.Display) != "SharpSticks.Profiles.dll");
		var (ids, code, errors) = Run(Compilation("ICustomTypes? all = CustomTypes.All;\n" + Modifier("") + console, OutputKind.ConsoleApplication, references));

		Assert.Empty(ids);
		Assert.Contains("All => null", code);
		Assert.Empty(errors);
		// A library is there for the profiles, so there the warning stays.
		Assert.Equal(["STICKS034"], Run(Compilation(Modifier("") + console, references: references)).Ids);
	}

	[Fact]
	public void AnAdvancedSetting_IsMarked_WhateverElseItHas()
	{
		var (ids, code, errors) = Run(Compilation(Modifier(
			"[AdvancedSetting, Ratio, ConfigName(\"old\")] public double Number { get; init; } [Ratio] public double Other { get; init; } [AdvancedSetting] public required int Needed { get; init; }")));

		// The warning is only a warning.
		Assert.Equal(["STICKS038"], ids);
		Assert.Empty(errors);
		Assert.Contains("Name = \"old\"", code);
		Assert.Contains("Advanced = true", Line("old"));
		Assert.DoesNotContain("Advanced", Line("other"));

		string Line(string name) => code!.Split('\n').Single(line => line.Contains($"Name = \"{name}\"", StringComparison.Ordinal));
	}

	/// <summary>What the library's own classes say about their settings, for the entries of a profile.</summary>
	private static (string[] Ids, string? Code, string[] Errors) RunForEntries(string code) => Run(Compilation(
		$$"""
		namespace SharpSticks.Profiles
		{
			internal sealed class SettingsOfAttribute(Type type) : Attribute { public Type Type => type; }
			{{code}}
		}
		""", references: References.Where(static reference => Path.GetFileName(reference.Display) != "SharpSticks.Profiles.dll")), generator: new SettingsOfGenerator());

	[Fact]
	public void TheLibrarysOwnSettings_AreFoundByTheirNameInAProfile()
	{
		var (ids, code, errors) = RunForEntries(
			"""
			sealed class Library { [AdvancedSetting] public double Low { get; init; } [AdvancedSetting] public TimeSpan Fade { get; init; } [AdvancedSetting, ConfigName("ms")] public TimeSpan Smooth { get; init; } public int Plain { get; init; } }
			[SettingsOf(typeof(Library))] sealed class Entry { public double? Low { get; init; } public double? FadeMs { get; init; } public double? Ms { get; init; } public int? Plain { get; init; } [AdvancedSetting] public string? Name { get; init; } }
			""");

		Assert.Empty(ids);
		Assert.Empty(errors);
		Assert.Contains("global::SharpSticks.Profiles.Entry => setting is \"fadeMs\" or \"low\" or \"ms\" or \"name\",", code);
	}

	[Fact]
	public void AnAdvancedSetting_ThatAProfileDoesntHave_IsAnError()
	{
		var (ids, code, errors) = RunForEntries(
			"""
			sealed class Library { [AdvancedSetting] public TimeSpan Fade { get; init; } }
			[SettingsOf(typeof(Library))] sealed class Entry { public double? Fade { get; init; } }
			""");

		Assert.Equal(["STICKS039"], ids);
		Assert.Contains("_ => false", code);
		Assert.Empty(errors);
	}

	[Fact]
	public void WithoutAnEntry_NothingIsWrittenForTheLibrary() => Assert.Null(Run(Compilation(Modifier("[AdvancedSetting] public int Number { get; init; }")), generator: new SettingsOfGenerator()).Code);

	[Fact]
	public void TheBlend_SaysWhatIsAdvanced()
	{
		var blend = new BlendedCurveDto { Normal = new CurveDto(), Precision = new CurveDto(), Factors = [] };
		var settings = typeof(BlendedCurveDto).GetProperties().Select(static property => char.ToLowerInvariant(property.Name[0]) + property.Name[1..]);

		Assert.Equal(["factorCurve", "factorHigh", "factorLow", "leverSmoothingMs", "offsetDecayMs", "restThreshold"], settings.Where(name => BuiltInSettings.IsAdvanced(blend, name)).Order(StringComparer.Ordinal));
		Assert.False(BuiltInSettings.IsAdvanced(new CurveDto(), "factorLow"));
	}

	[Fact]
	public void AClassOfTheLibrary_IsNoCustomType_BecauseOfItsAttributes()
	{
		Assert.NotEmpty(typeof(BlendedAxisCurve).GetProperty(nameof(BlendedAxisCurve.FactorLow))!.GetCustomAttributes(typeof(AdvancedSettingAttribute), false));
		var (ids, code, errors) = Run(Compilation("[assembly: GenerateExtensionExport]\npublic sealed record A { public SharpSticks.Config.BlendedAxisCurve? Blend { get; init; } }"));

		Assert.Empty(ids);
		Assert.DoesNotContain("BlendedAxisCurve", code);
		Assert.Empty(errors);
	}

	[Fact]
	public void AnAttributeOfTheScriptItself_WorksToo()
	{
		// The devices generator puts one of the same name into every script.
		var (ids, code, errors) = Run(Compilation(
			Modifier("[OutputDevice] public uint? Device { get; init; }")
			+ "[AttributeUsage(AttributeTargets.All)] internal sealed class OutputDeviceAttribute : Attribute;"));

		Assert.Empty(ids);
		Assert.Empty(errors);
		Assert.Contains("\"outputDevice\"", code);
	}

	[Fact]
	public void AConstructorWithCode_HidesTheDefaults()
	{
		var (_, code, errors) = Run(Compilation(Modifier("public A() => Number = 4; public int Number { get; init; } = 3;")));

		Assert.Empty(errors);
		Assert.DoesNotContain("DefaultJson", code);
	}

	[Fact]
	public void APackage_IsNamedInTheList()
	{
		var (_, code, errors) = Run(Compilation(Modifier("")), new Options(new()
		{
			["build_property.SharpSticksExtensionPackageId"] = "Demo.Smooth",
			["build_property.SharpSticksExtensionPackageVersion"] = "1.2.0",
		}));

		Assert.Empty(errors);
		Assert.Contains("Package = \"Demo.Smooth\"", code);
		Assert.Contains("PackageVersion = \"1.2.0\"", code);
	}

	/// <summary>Who has such a device only gets the package suggested if its tags name the maker. Only packing says so: until then it isn't for anybody else.</summary>
	[Theory]
	[InlineData("[InputDevice(Vendor = 0x3344)]", "sharpsticks-extension", "sharpsticks-vendor-3344")]
	[InlineData("[InputDevice(Vendor = 0x044f, Products = [0x0404, 0x0402])]", "", "sharpsticks-device-044f-0402 sharpsticks-device-044f-0404")]
	[InlineData("[InputDevice(Vendor = 0x1209)]", "sharpsticks-vendor-1209", "sharpsticks-device-1209-<product>")]
	[InlineData("[InputDevice(Vendor = 0x3344)]", "other SharpSticks-Vendor-3344", null)]
	[InlineData("[InputDevice(Vendor = 0x3344)]", "sharpsticks-device-3344-0001", null)]
	[InlineData("[InputDevice]", "sharpsticks-extension", null)]
	[InlineData("[InputDevice(Vendor = 0x3344)]", null, null)]
	public void APackage_WithoutATagForItsDevices_GivesAWarning(string attribute, string? tags, string? missing)
	{
		var compilation = Compilation(Modifier($"{attribute} public required string Device {{ get; init; }}"));
		Dictionary<string, string> values = new() { ["build_property.SharpSticksExtensionPackageId"] = "Demo.Smooth", ["build_property.SharpSticksExtensionPackageVersion"] = "1.2.0" };
		if (tags is not null)
		{
			values["build_property.SharpSticksExtensionPackageTags"] = tags;
		}

		var found = CSharpGeneratorDriver.Create([new CustomTypesGenerator().AsSourceGenerator()], optionsProvider: new Options(values), parseOptions: new(LanguageVersion.Preview))
			.RunGenerators(compilation, TestContext.Current.CancellationToken).GetRunResult().Diagnostics;

		Assert.Equal(missing is null ? [] : [("STICKS054", DiagnosticSeverity.Warning)], found.Select(static diagnostic => (diagnostic.Id, diagnostic.Severity)));
		Assert.All(found, diagnostic => Assert.EndsWith($"Add to PackageTags: {missing}.", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
		// The editor says the same after packing.
		var (vendor, products) = (Convert.ToInt32(attribute.Contains("Vendor", StringComparison.Ordinal) ? attribute.Split("0x")[1][..4] : "0", 16), attribute.Contains("Products", StringComparison.Ordinal) ? ImmutableArray.Create(0x0404, 0x0402) : []);
		if (tags is not null && vendor != 0)
		{
			Assert.Equal(missing ?? string.Empty, string.Join(' ', ExtensionTags.Missing(ExtensionTags.Of([tags]), [(vendor, products)])));
		}
	}

	private sealed class Options(Dictionary<string, string> values) : AnalyzerConfigOptionsProvider
	{
		public override AnalyzerConfigOptions GlobalOptions { get; } = new Global(values);
		public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;
		public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;

		private sealed class Global(Dictionary<string, string> values) : AnalyzerConfigOptions
		{
			public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
		}
	}
}
