using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;
using Measured = SharpSticks.Tests.MeasuredValueTests.Measured;
using Needle = SharpSticks.Tests.AxisRuleTests.Needle;
using Quantity = SharpSticks.Tests.MeasuredValueTests.Quantity;

namespace SharpSticks.Tests;

/// <summary>A value that is divided into zones: in the runtime, as states and for an output, and in a profile.</summary>
public sealed class ValueZoneTests : IDisposable
{
	private readonly string _Ship = Guid.NewGuid().ToString("N");
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeOutputDevice _Output;
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;

	public ValueZoneTests() => _Output = _Fakes.AddOutputDevice().AddButtons(8).Build();

	public void Dispose()
	{
		_Runtime?.Dispose();
		_Fakes.Dispose();
	}

	private Measured Fine => new() { Of = Quantity.Fine, Ship = _Ship };
	private Measured Height => new() { Of = Quantity.Height, Ship = _Ship };

	private void Build(ImmutableArray<IConfigurableRoute> routes, params ImmutableArray<OutputRules> outputs) => _Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
	{
		Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = routes, Outputs = outputs,
		OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
	});

	private void Frame(Quantity quantity, double? now)
	{
		_ = now is { } number ? Measured.Now[(_Ship, quantity)] = number : Measured.Now.TryRemove((_Ship, quantity), out _) ? 0 : 0;
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(1));
		_Runtime!.ProcessFrame();
	}

	private string Pressed(Quantity quantity, double? now)
	{
		Frame(quantity, now);
		return string.Concat(Enumerable.Range(1, 8).Where(button => _Output.GetButtonState(button)));
	}

	private string Shown(Quantity quantity, double? now)
	{
		Frame(quantity, now);
		var log = AxisRuleTests.LogOf(_Ship);
		var text = string.Join(' ', log);
		log.Clear();
		return text;
	}

	private void Press(params IEnumerable<IButtonSource> zones) => Build([..zones.Select((zone, index) => zone.RouteTo(_Output.BindButton(index + 1)))]);

	// ---- Sharing out ------------------------------------------------------------------------------

	[Theory]
	[InlineData(0, 5, 6, true, "0-0 1-1 2-2 3-3 4-4 5-5")]
	[InlineData(0, 5, 4, true, "0-1 2-3 4-4 5-5")]
	[InlineData(-2, 4, 3, true, "-2-0 1-2 3-4")]
	[InlineData(0, 200, 4, false, "0-50 50-100 100-150 150-200")]
	public void EqualZones_ShareEverything(double from, double to, int count, bool isWhole, string expected) =>
		Assert.Equal(expected, string.Join(' ', ValueZones.Share(from, to, count, isWhole).Select(static zone => FormattableString.Invariant($"{zone.From}-{zone.To}"))));

	[Fact]
	public void MoreZonesThanNumbers_AreRefused()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => Fine.InEqualZones(7));
		Assert.Equal(6, Fine.InEqualZones(6).Length);
		Assert.Throws<ArgumentException>(() => new Measured { Of = Quantity.Shields }.InEqualZones(2));
	}

	// ---- States -----------------------------------------------------------------------------------

	[Fact]
	public void OfWholeNumbers_EachIsInOneZone()
	{
		Press(Fine.InEqualZones(4));
		Assert.Equal("1", Pressed(Quantity.Fine, 1));
		Assert.Equal("2", Pressed(Quantity.Fine, 2));
		Assert.Equal("4", Pressed(Quantity.Fine, 5));
		Assert.Equal("", Pressed(Quantity.Fine, 6));
		Assert.Equal("", Pressed(Quantity.Fine, null));
	}

	[Fact]
	public void AnotherNumber_LeavesItsZoneALittleLater()
	{
		Press(Height.InZone(50, 100), Height.InZone(50, 100).Inverted());
		Assert.Equal("1", Pressed(Quantity.Height, 100));
		Assert.Equal("1", Pressed(Quantity.Height, 100.9));
		Assert.Equal("2", Pressed(Quantity.Height, 101.1));
		Assert.Equal("2", Pressed(Quantity.Height, 100.5));
		// Without data, neither.
		Assert.Equal("", Pressed(Quantity.Height, null));
	}

	/// <summary>1 % of 251 is far more than the range is wide, and it would stay on until 253.6.</summary>
	[Fact]
	public void ANarrowRange_IsNotLeftFarOutside()
	{
		Press(Height.InRange(250.9, 251.1), Height.InZone(250.9, 251.1));
		Assert.Equal("12", Pressed(Quantity.Height, 251));
		Assert.Equal("12", Pressed(Quantity.Height, 251.14));
		Assert.Equal("", Pressed(Quantity.Height, 251.16));
		Assert.Equal("12", Pressed(Quantity.Height, 250.9));
		Assert.Equal("12", Pressed(Quantity.Height, 250.86));
		Assert.Equal("", Pressed(Quantity.Height, 250.84));
	}

	// ---- Outputs ----------------------------------------------------------------------------------

	[Fact]
	public void ANarrowZoneOfAnOutput_IsNotLeftFarOutside()
	{
		Build([], new Needle { Name = _Ship }.ShowAlong(Height, [new(250.9, 251.1, 7)]));
		Assert.Equal("7", Shown(Quantity.Height, 251));
		Assert.Equal("", Shown(Quantity.Height, 251.14));
		Assert.Equal("back", Shown(Quantity.Height, 251.16));
	}

	[Fact]
	public void AnOutput_ShowsWhatIsInTheZone_AndFades()
	{
		Build([], new Needle { Name = _Ship }.ShowAlong(Height, [new(0, 100, 50) { FadeTo = 0 }, new(200, 300, 7)]));
		Assert.Equal("50", Shown(Quantity.Height, 0));
		Assert.Equal("25", Shown(Quantity.Height, 50));
		Assert.Equal("0", Shown(Quantity.Height, 100));
		Assert.Equal("", Shown(Quantity.Height, 100.9));
		Assert.Equal("back", Shown(Quantity.Height, 150));
		Assert.Equal("7", Shown(Quantity.Height, 250));
		Assert.Equal("back", Shown(Quantity.Height, null));
	}

	[Fact]
	public void AnOutput_TakesWholeNumbersOneByOne()
	{
		Build([], new Needle { Name = _Ship }.ShowAlong(Fine, [new(0, 0, 10), new(1, 2, 20) { FadeTo = 30 }, new(3, 5, 40)]));
		Assert.Equal("10", Shown(Quantity.Fine, 0));
		Assert.Equal("20", Shown(Quantity.Fine, 1));
		Assert.Equal("30", Shown(Quantity.Fine, 2));
		Assert.Equal("40", Shown(Quantity.Fine, 3));
		Assert.Equal("10", Shown(Quantity.Fine, 0));
	}

	/// <summary>Yellow near the ground and brighter further down, and something else once it has landed.</summary>
	[Fact]
	public void ALandingLight_HasBothInOneList()
	{
		var landed = Fine == 1;
		Build([], new Needle { Name = _Ship }.Show(new(landed, 99), new(Height, [new(0, 100, 50) { FadeTo = 10 }])));
		Measured.Now[(_Ship, Quantity.Fine)] = 0;
		Assert.Equal("", Shown(Quantity.Height, 500));
		Assert.Equal("10", Shown(Quantity.Height, 100));
		Assert.Equal("50", Shown(Quantity.Height, 0));
		Assert.Equal("99", Shown(Quantity.Fine, 1));
	}

	[Fact]
	public void ZonesThatCannotBe_AreRefused()
	{
		var needle = new Needle { Name = _Ship };
		Assert.Contains("whole numbers", Refusal(needle.ShowAlong(Fine, [new(0, 1.5, 1)])), StringComparison.Ordinal);
		Assert.Contains("can't be there", Refusal(needle.ShowAlong(Fine, [new(0, 1, 1), new(1, 2, 2)])), StringComparison.Ordinal);
		Assert.Contains("can't be there", Refusal(needle.ShowAlong(Height, [new(5, 5, 1)])), StringComparison.Ordinal);
		Build([], needle.ShowAlong(Height, [new(-5000, 0, 1), new(0, 90000, 2)]));

		string Refusal(OutputRules output) => Assert.Throws<InvalidOperationException>(() => Build([], output)).Message;
	}

	// ---- Profiles ---------------------------------------------------------------------------------

	private const string OfFine = """{ "kind": "computed", "source": "fine" }""", OfHeight = """{ "kind": "computed", "source": "height" }""";
	private const string AxisX = """{ "kind": "axis", "device": "stick", "axis": "x" }""";

	private static LoadedProfile Profile(string zone, string outputs = "", string more = "") => Load(Json("""
		{ "kind": "button", "id": "r", "layer": "main", "source": { "kind": "computed", "source": "z" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 3 } }
		""").Replace("\"curves\": {", $$"""
		"computed": {
		  "fine": { "type": "test.measured", "name": "Crime stat", "settings": { "of": "fine" } },
		  "height": { "type": "test.measured", "name": "Height over ground", "settings": { "of": "height" } },
		  "z": { "type": "valueZone"{{more}}, "settings": {{zone}} }
		}, {{outputs}} "curves": {
		"""));

	private static string Zone(string min, string max, string value = OfFine) => $$"""{ "value": {{value}}, "min": {{min}}, "max": {{max}} }""";
	private static string Rule(string zones, string along = OfFine) => $$""" "valueOutputs": [ { "id": "o", "type": "test.needle", "values": { "name": "n" }, "rules": [ { "id": "a", "along": {{along}}, {{zones}} } ] } ], """;
	private static string[] Problems(LoadedProfile profile) => [..ProfileValidator.Validate(profile, MeasuredValueTests.Asked).Where(static problem => !problem.Code.StartsWith("custom.", StringComparison.Ordinal)).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	[Fact]
	public void Mistakes_AreFound()
	{
		Assert.Empty(Problems(Profile(Zone("1", "1"))));
		Assert.Empty(Problems(Profile(Zone("20", "9000", OfHeight))));
		Assert.Equal(["state.zone.range @ computed.z.settings.min"], Problems(Profile(Zone("2", "1"))));
		Assert.Equal(["state.zone.range @ computed.z.settings.min"], Problems(Profile(Zone("2", "2", OfHeight))));
		Assert.Equal(["state.zone.range @ computed.z.settings.min"], Problems(Profile(Zone("1.2", "1.8"))));
		Assert.Equal(["value.kind @ computed.z.settings.value"], Problems(Profile(Zone("0", "1", AxisX))));
	}

	[Fact]
	public void MistakesOfARule_AreFound()
	{
		Assert.Empty(Of("""{ "from": 0, "to": 0, "value": 1 }, { "from": 1, "to": 3, "value": 2, "fadeTo": 4 }"""));
		Assert.Empty(Of("""{ "from": -50, "to": 50, "value": 1 }, { "from": 50, "to": 9000, "value": 2 }""", OfHeight));
		Assert.Equal(["output.rule.zone @ valueOutputs[0].rules[0].zones[1].from"], Of("""{ "from": 0, "to": 1, "value": 1 }, { "from": 1, "to": 3, "value": 2 }"""));
		Assert.Equal(["output.rule.zone @ valueOutputs[0].rules[0].zones[0].to"], Of("""{ "from": 0, "to": 1.5, "value": 1 }"""));
		Assert.Equal(["output.rule.value @ valueOutputs[0].rules[0].along"], Problems(Profile(Zone("1", "1"), Rule("\"value\": 1, \"highEnd\": 2"))));

		static string[] Of(string zones, string along = OfFine) => Problems(Profile(Zone("1", "1"), Rule($"\"zones\": [{zones}]", along)));
	}

	[Theory]
	[InlineData("")]
	[InlineData(", \"isListed\": false")]
	public void AZone_IsWrittenAsItWasRead(string listed)
	{
		var after = ProfileJson.Parse(ProfileJson.Write(Profile(Zone("1", "2"), more: listed).Document));
		Assert.Equal(ProfileDocument.ValueZoneFormatVersion, after.FormatVersion);
		Assert.Equal(listed.Length == 0 ? null : false, after.Computed!["z"].IsListed);
	}

	/// <summary>An app from before can still open a profile whose zones are all among the states.</summary>
	[Fact]
	public void OnlyWhatIsNew_NeedsTheNewVersion()
	{
		var document = Load(Json("""
			{ "kind": "button", "id": "r", "layer": "main", "source": { "kind": "computed", "source": "z" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 3 } }
			""").Replace("\"curves\": {", $$"""
			"computed": { "z": { "type": "axisZone", "settings": { "axis": {{AxisX}}, "min": 0, "max": 1 } } }, "curves": {
			""")).Document;
		Assert.True(ProfileJson.Parse(ProfileJson.Write(document)).FormatVersion < ProfileDocument.ValueZoneFormatVersion);
		var hidden = document with { Computed = document.Computed!.SetItem("z", document.Computed["z"] with { IsListed = false }) };
		Assert.Equal(ProfileDocument.ValueZoneFormatVersion, ProfileJson.Parse(ProfileJson.Write(hidden)).FormatVersion);
	}

	[Fact]
	public void OnlyAZone_CanBeLeftOut() =>
		Assert.Contains("state.listed @ computed.z.isListed", Problems(Profile("""{ "condition": { "kind": "button", "device": "stick", "button": 1 } }""", more: ", \"isListed\": false") is var profile
			? profile with { Document = profile.Document with { Computed = profile.Document.Computed!.SetItem("z", profile.Document.Computed["z"] with { Type = BuiltInSources.Expression }) } } : null!));

	/// <summary>In a script, a zone says itself that it is among the states. Having a name is something else.</summary>
	[Theory]
	[InlineData("", null, null)]
	[InlineData(", \"name\": \"Wanted\"", "Wanted", null)]
	[InlineData(", \"isListed\": false", null, false)]
	[InlineData(", \"name\": \"Wanted\", \"isListed\": false", "Wanted", false)]
	[InlineData(", \"inverted\": true", null, null)]
	[InlineData(", \"inverted\": true, \"isListed\": false", null, false)]
	public void AScript_SaysWhichZonesAreListed(string more, string? name, bool? isListed)
	{
		var profile = Profile(Zone("1", "2"), Rule("""
			"zones": [ { "from": 0, "to": 0, "value": 1 }, { "from": 1, "to": 5, "value": 2, "fadeTo": 9 } ]
			"""), more);
		var ran = CompiledScript.Run(ProfileScript.Export(profile, CustomTypes.All, "1.2.3").Text, InScript);
		var written = Assert.IsType<ButtonToTargetRoute>(Assert.Single(ran.Routes)).Source;
		var zone = Assert.IsType<RangeState>(written is InvertedButton { Button: var inner } ? inner : written);
		Assert.Equal((true, 1.0, 2.0, name, isListed is null), (zone.IsZone, zone.Lower.Number, zone.Upper.Number, DeclaredNames.Find(written), DeclaredNames.IsListed(written)));
		var rule = Assert.Single(ran.Shown)[0];
		Assert.Equal([(0.0, 0.0), (1.0, 5.0)], rule.Zones.Select(static part => (part.From, part.To)));
		Assert.IsAssignableFrom<IComputedValueSource>(rule.Along);

		var compiled = ProfileCompiler.Compile(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All);
		var source = Assert.IsType<ButtonToTargetRoute>(Assert.Single(compiled.Routes)).Source;
		var again = ProfileExporter.Export(new()
		{
			Name = "again", CustomTypes = CustomTypes.All, Outputs = compiled.Outputs,
			Routes = [written.RouteTo(new OutputButtonBinding(1, 3))],
		}).Document;
		var state = Assert.Single(again.Computed!.Values, static state => state.Type == BuiltInSources.ValueZone);
		Assert.Equal((name, isListed, "1", "2"), (state.Name, state.IsListed, state.Settings["min"]!.ToJsonString(), state.Settings["max"]!.ToJsonString()));
		Assert.Equal(2, Assert.Single(again.ValueOutputs!.Value).Rules!.Value[0].Zones!.Value.Length);
	}

	private const string InScript = MeasuredValueTests.InScript + """

		public static class AxisRuleTests
		{
			[FollowsAxis]
			public sealed record Needle : OutputTarget<int>
			{
				public required string Name { get; init; }
				public override IOutputSink<int> CreateRuntimeSink(IOutputSinkContext context) => null!;
			}
		}
		""";
}
