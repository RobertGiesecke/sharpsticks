using System.Collections.Concurrent;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Numbers that an extension measures: compared in the runtime, in a profile, in a script, and in what it offers.</summary>
public sealed class MeasuredValueTests : IDisposable
{
	internal enum Quantity
	{
		Fine,
		Height,
		Shields,
	}

	/// <summary>A number of a made-up game.</summary>
	[DeriveConfig("test.measured")]
	internal sealed record Measured : IComputedValueSource
	{
		/// <summary>What is there now, by <see cref="Ship"/>. Without an entry, there is no data.</summary>
		public static ConcurrentDictionary<(string Ship, Quantity Of), double> Now { get; } = new();

		[OfferedEntries]
		public static IReadOnlyList<OfferedEntry<Measured>> Known { get; } =
		[
			new() { Name = "Fine", Group = "You", Settings = new() { Of = Quantity.Fine } },
			new() { Name = "Height over ground", Group = "Flight", Settings = new() { Of = Quantity.Height } },
		];

		public required Quantity Of { get; init; }
		public string Ship { get; init; } = "";

		public string? Unit => Of switch { Quantity.Height => "m", Quantity.Shields => "%", _ => null };
		public bool IsWhole => Of == Quantity.Fine;
		public NumberRange? UsualRange => Of switch { Quantity.Fine => new(0, 5), Quantity.Height => new(0, 200), _ => null };

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeValueSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice => new Runtime(this);

		private sealed class Runtime(Measured settings) : IRuntimeValueSource
		{
			public double GetValue(InputFrame frame) => Now.TryGetValue((settings.Ship, settings.Of), out var number) ? number : double.NaN;
		}
	}

	private readonly string _Ship = Guid.NewGuid().ToString("N");
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;
	private int _Count;

	public MeasuredValueTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(4).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
	}

	public void Dispose()
	{
		_Runtime?.Dispose();
		_Fakes.Dispose();
	}

	private Measured Of(Quantity quantity) => new() { Of = quantity, Ship = _Ship };
	private Measured Fine => Of(Quantity.Fine);
	private Measured Height => Of(Quantity.Height);
	private Measured Shields => Of(Quantity.Shields);

	private void Show(params IButtonSource[] sources)
	{
		_Count = sources.Length;
		_Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [..sources.Select((source, index) => source.RouteTo(_Output.BindButton(index + 1)))],
			OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
		});
	}

	private string Shown(Quantity quantity, double? now)
	{
		if (now is { } number)
		{
			Measured.Now[(_Ship, quantity)] = number;
		}
		else
		{
			Measured.Now.TryRemove((_Ship, quantity), out _);
		}

		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(1));
		_Runtime!.ProcessFrame();
		return string.Concat(Enumerable.Range(1, _Count).Select(button => _Output.GetButtonState(button) ? '1' : '0'));
	}

	private string Refusal(IButtonSource source) => Assert.Throws<InvalidOperationException>(() => Show(source)).Message;

	// ---- Runtime ----------------------------------------------------------------------------------

	/// <summary>With whole numbers, each of them counts exactly.</summary>
	[Fact]
	public void AWholeNumber_ChangesAtOnce()
	{
		Show(Fine > 2, Fine == 3, Fine != 3, Fine.InRange(1, 4, includeLower: false), Fine < 3);
		Assert.Equal("00101", Shown(Quantity.Fine, 1));
		Assert.Equal("00111", Shown(Quantity.Fine, 2));
		Assert.Equal("11010", Shown(Quantity.Fine, 3));
		Assert.Equal("10110", Shown(Quantity.Fine, 4));
		Assert.Equal("10100", Shown(Quantity.Fine, 5));
		Assert.Equal("00111", Shown(Quantity.Fine, 2));
	}

	/// <summary>1 % of the number that it is compared with.</summary>
	[Fact]
	public void AnotherNumber_ChangesBackALittleLater()
	{
		Show(Height < 50, Height > 50);
		Assert.Equal("10", Shown(Quantity.Height, 49.9));
		Assert.Equal("11", Shown(Quantity.Height, 50.4));
		Assert.Equal("01", Shown(Quantity.Height, 50.6));
		Assert.Equal("11", Shown(Quantity.Height, 49.6));
		Assert.Equal("10", Shown(Quantity.Height, 49.4));
		// It has no ends, and nothing cuts it off.
		Assert.Equal("01", Shown(Quantity.Height, 12_000));
		Assert.Equal("10", Shown(Quantity.Height, -400));
	}

	/// <summary>Nobody knows how high it is, so it is neither below 50 nor not below it.</summary>
	[Fact]
	public void WithoutANumber_NeitherItNorItsOppositeIsTrue()
	{
		Show(Height < 50, !(Height < 50), Height.InRange(0, 100), !Height.InRange(0, 100), Height < 50 | _Stick.BindButton(1), Height > Shields);
		_Stick.SetButtonState(1, true);
		Assert.Equal("000010", Shown(Quantity.Height, null));
		Assert.Equal("101010", Shown(Quantity.Height, 20));
		Assert.Equal("000010", Shown(Quantity.Height, double.PositiveInfinity));
		Assert.Equal("000010", Shown(Quantity.Height, null));
	}

	[Fact]
	public void TwoNumbers_AreComparedWithEachOther()
	{
		Show(Height > Shields, Fine.EqualTo(Fine with { Ship = "other" }), Height.InRange(Shields, 100));
		Measured.Now[("other", Quantity.Fine)] = 2;
		Measured.Now[(_Ship, Quantity.Shields)] = 40;
		Measured.Now[(_Ship, Quantity.Fine)] = 2;
		Assert.Equal("111", Shown(Quantity.Height, 41));
		Assert.Equal("010", Shown(Quantity.Height, 20));
	}

	[Fact]
	public void WhatMakesNoSense_IsRefused()
	{
		Assert.Contains("whole", Refusal(new ComparedState { Value = Height, Sign = CompareSign.Equal, Number = 3.0 }), StringComparison.Ordinal);
		Assert.Contains("axis", Refusal(new ComparedState { Value = Height, Sign = CompareSign.Less, Other = _Stick.BindAxis(Axis.X) }), StringComparison.Ordinal);
		Assert.NotEmpty(Refusal(Fine.InRange(1, 2, includeLower: false, includeUpper: false)));
		Show(Fine.InRange(1, 2, includeLower: false));
	}

	[Fact]
	public void ComparingNumbers_MakesNoGarbage()
	{
		Show(Fine > 2, Height < Shields, Height.InRange(10, 50));
		_ = Shown(Quantity.Height, 20);
		Run(200);
		var start = AllocatedBytes.Start();
		Run(2000);
		Assert.Equal(0, AllocatedBytes.Since(start));

		void Run(int frames)
		{
			for (var frame = 0; frame < frames; frame++)
			{
				_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(1));
				_Runtime!.ProcessFrame();
			}
		}
	}

	// ---- Profiles ---------------------------------------------------------------------------------

	private const string Read = """{ "kind": "computed", "source": "fine" }""", ReadHeight = """{ "kind": "computed", "source": "height" }""";
	private const string AxisX = """{ "kind": "axis", "device": "stick", "axis": "x" }""";

	private static LoadedProfile Profile(string condition) => Load(Json("""
		{ "kind": "button", "id": "r", "layer": "main", "source": { "kind": "computed", "source": "s" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 3 } }
		""").Replace("\"curves\": {", $$"""
		"computed": {
		  "fine": { "type": "test.measured", "name": "Crime stat", "settings": { "of": "fine" } },
		  "height": { "type": "test.measured", "name": "Height over ground", "settings": { "of": "height" } },
		  "s": { "type": "expression", "name": "Ready", "settings": { "condition": {{condition}} } }
		}, "curves": {
		"""));

	private static string Compare(string sign, string with, string value = Read) => $$"""{ "kind": "compare", "value": {{value}}, "sign": "{{sign}}", {{with}} }""";
	private static string Range(string lower, string upper, string value = Read) => $$"""{ "kind": "range", "value": {{value}}, "lower": { {{lower}} }, "upper": { {{upper}} } }""";

	// As the editor and the app have them: only the program with the code knows what each number is like.
	internal static readonly CustomKinds Asked = Ask();

	private static CustomKinds Ask()
	{
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			CustomKinds.Create([CustomTypes.All.Find("test.measured")!, CustomTypes.All.Find("test.needle")!]).WriteSchemas(writer, static (_, exception) => throw exception);
		}

		using var json = JsonDocument.Parse(stream.ToArray());
		return CustomKinds.ReadSchemas(json.RootElement);
	}

	private static string Problem(string condition) => string.Join('|', ProfileValidator.Validate(Profile(condition), Asked).Select(static problem => $"{problem.Code}: {problem.Message}"));

	[Fact]
	public void Mistakes_AreFound()
	{
		Assert.Empty(Problem(Compare("equal", "\"number\": 3")));
		Assert.Empty(Problem(Compare("less", "\"number\": 5000", ReadHeight)));
		Assert.Empty(Problem(Range("\"number\": 1, \"isIncluded\": false", "\"number\": 2, \"isIncluded\": true")));
		Assert.StartsWith("expression.sign: 'Height over ground' isn't always a whole number", Problem(Compare("equal", "\"number\": 3", ReadHeight)), StringComparison.Ordinal);
		Assert.Equal("expression.empty-range: No whole number fits between them.", Problem(Range("\"number\": 1, \"isIncluded\": false", "\"number\": 2, \"isIncluded\": false")));
		Assert.StartsWith("expression.mixed: ", Problem(Compare("less", "\"other\": " + AxisX)), StringComparison.Ordinal);
		Assert.StartsWith("expression.mixed: ", Problem(Compare("less", "\"other\": " + Read, AxisX)), StringComparison.Ordinal);
		Assert.StartsWith("value.adjusted: ", Problem(Compare("less", "\"number\": 3", """{ "kind": "computed", "source": "fine", "invert": true }""")), StringComparison.Ordinal);
		// Nothing that needs an axis takes it.
		Assert.NotEmpty(ProfileValidator.Validate(Load(Profile("""{ "kind": "button", "device": "stick", "button": 1 }""") is var profile ? ProfileJson.Write(profile.Document with
		{
			Routes = [new AxisRouteDto { Id = "a", Layer = "main", Source = new ComputedAxisSourceDto { Source = "fine" }, Target = new() { Output = "vjoy", Axis = Axis.X } }],
		}) : ""), CustomTypes.All));
	}

	public static TheoryData<string> Conditions => new(
	[
		Compare("greater", "\"number\": 2"),
		Compare("equal", "\"number\": 3"),
		Compare("notEqual", "\"number\": 3"),
		Compare("lessOrEqual", "\"other\": " + ReadHeight),
		Compare("equal", "\"other\": " + Read.Replace("fine", "height")).Replace("height", "fine"),
		Range("\"number\": 1, \"isIncluded\": false", "\"number\": 4, \"isIncluded\": true"),
		Range("\"other\": " + Read + ", \"isIncluded\": true", "\"number\": 400, \"isIncluded\": true", ReadHeight),
		$$"""{ "kind": "group", "of": "all", "parts": [ {{Compare("equal", "\"number\": 3")}}, { "kind": "not", "source": {{Compare("less", "\"number\": 50", ReadHeight)}} } ] }""",
	]);

	// The same class for a script, which can't see the one above.
	internal const string InScript = """
		namespace SharpSticks.Tests;
		public static class MeasuredValueTests
		{
			public enum Quantity { Fine, Height, Shields }
			public sealed record Measured : IComputedValueSource
			{
				public required Quantity Of { get; init; }
				public void FillDevices(ICollection<int> deviceIds) { }
				public IRuntimeValueSource CreateRuntimeSource<T>(IRuntimeContext<T> context) where T : JoystickDevice => null!;
			}
		}
		""";

	/// <summary>A value has the same place in a script as an axis, with the real number behind it.</summary>
	[Theory]
	[MemberData(nameof(Conditions))]
	public void AComparison_IsTheSame_InAScript_AndAfterAnImport(string condition)
	{
		var profile = Profile(condition);
		var compiled = ProfileCompiler.Compile(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All);
		var again = ProfileExporter.Export(new() { Name = "again", Routes = compiled.Routes, CustomTypes = CustomTypes.All }).Document;
		// The names of what it only reads are not in a script.
		Assert.Equal(ExpressionOf(profile.Document), ExpressionOf(again).Replace("Measured: Fine", "Crime stat", StringComparison.Ordinal).Replace("Measured: Height", "Height over ground", StringComparison.Ordinal));

		var ran = CompiledScript.Run(ProfileScript.Export(profile, CustomTypes.All, "1.2.3").Text, InScript);
		Assert.Equal(Plain(((ButtonToTargetRoute)Assert.Single(compiled.Routes)).Source), Plain(((ButtonToTargetRoute)Assert.Single(ran.Routes)).Source));

		static string ExpressionOf(ProfileDocument document) =>
			ProfileEditor.ExpressionText.Describe(document, BuiltInSources.ConditionIn(document.Computed!.Values.Single(static source => source.Type == BuiltInSources.Expression))!);

		static string Plain(object source) => source switch
		{
			CombinedState group => $"{group.Kind}({string.Join(", ", group.Parts.Select(Plain))})",
			ComparedState compare => $"{Plain(compare.Value)} {compare.Sign} {(compare.Other is { } other ? Plain(other) : compare.Number)}",
			RangeState range => $"{Limit(range.Lower)} {Plain(range.Value)} {Limit(range.Upper)}",
			InvertedButton not => $"not {Plain(not.Button)}",
			_ => $"{source.GetType().GetProperty("Of")!.GetValue(source)}",
		};

		static string Limit(RangeLimit limit) => $"{(limit.Other is { } other ? Plain(other) : limit.Number)}{(limit.IsIncluded ? "=" : "")}";
	}

	// ---- What the editor is told ------------------------------------------------------------------

	[Fact]
	public void TheEditor_KnowsWhatEachNumberIsLike()
	{
		var again = Asked.Find("test.measured")!.Schema;
		Assert.Equal(CustomOutputs.Value, again.Output);
		Assert.Equal(new() { IsWhole = true, UsualRange = new(0, 5) }, OfferedEntries.NumberOf(again, new() { ["of"] = "fine" }));
		Assert.Equal(new() { Unit = "m", UsualRange = new(0, 200) }, OfferedEntries.NumberOf(again, new() { ["of"] = "height" }));
	}

	[Fact]
	public void TheList_HasTheNumberItself()
	{
		var kinds = CustomKinds.Create([CustomTypes.All.Find("test.measured")! is var kind ? kind with { Schema = kind.Schema with { Package = "Demo" } } : null!]);
		using var reader = new OfferedReader(ProfileCompiler.CompileOffers(Load(Json()), new Dictionary<string, int>(), kinds, ["Demo"]), _Fakes.TimeSource);
		Measured.Now[("", Quantity.Height)] = 1234.5;
		var layout = new LiveLayout { Number = 1, Profile = "p", Revision = 1, Modes = ["main"], Offers = reader.Layout };
		var writer = new LiveMessageWriter();
		reader.Write(writer, layout);
		Assert.True(LiveOffersReader.TryRead(layout, writer.Written, out var read));
		Assert.True(read.MoveNext());
		Assert.Equal(OfferedState.NoData, read.State);
		Assert.True(read.MoveNext());
		Assert.Equal((OfferedState.Number, 1234.5), (read.State, read.Number));
	}
}
