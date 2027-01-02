using System.Globalization;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;
using Measured = SharpSticks.Tests.MeasuredValueTests.Measured;
using Quantity = SharpSticks.Tests.MeasuredValueTests.Quantity;

namespace SharpSticks.Tests;

/// <summary>An axis that is made from a value: in the runtime, in a profile and in a script.</summary>
public sealed class ValueAxisTests : IDisposable
{
	private readonly string _Ship = Guid.NewGuid().ToString("N");
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeOutputDevice _Output;
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;

	public ValueAxisTests() => _Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(4).Build();

	public void Dispose()
	{
		_Runtime?.Dispose();
		_Fakes.Dispose();
	}

	private Measured Fine => new() { Of = Quantity.Fine, Ship = _Ship };
	private Measured Height => new() { Of = Quantity.Height, Ship = _Ship };

	private void Build(params ImmutableArray<IConfigurableRoute> routes) => _Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
	{
		Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = routes,
		OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
	});

	private double At(Quantity quantity, double? now)
	{
		_ = now is { } number ? Measured.Now[(_Ship, quantity)] = number : Measured.Now.TryRemove((_Ship, quantity), out _) ? 0 : 0;
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(1));
		_Runtime!.ProcessFrame();
		return Math.Round(_Output.GetAxisValue(Axis.X), 3);
	}

	private double[] Places(Quantity quantity, params double?[] numbers) => [..numbers.Select(number => At(quantity, number))];

	[Fact]
	public void AValue_GoesFromOneEndToTheOther_AndStaysThere()
	{
		Build(Fine.AsAxis(0, 5).RouteTo(_Output.BindAxis(Axis.X)));
		Assert.Equal([0, 0.4, 1, 1, 0], Places(Quantity.Fine, 0, 2, 5, 9, -3));
	}

	[Fact]
	public void ItCanBeTheOtherWayRound()
	{
		Build(Height.AsAxis(200, 0).RouteTo(_Output.BindAxis(Axis.X)));
		Assert.Equal([1, 0.75, 0, 0], Places(Quantity.Height, 0, 50, 200, 500));
	}

	[Fact]
	public void TheCenter_CanBeAnywhere()
	{
		Build(Height.AsCenteredAxis(-2, 2, 12).RouteTo(_Output.BindAxis(Axis.X)));
		Assert.Equal([-1, -0.5, 0, 0.5, 1], Places(Quantity.Height, -2, 0, 2, 7, 12));
	}

	[Fact]
	public void TheLine_BendsAtEachPoint()
	{
		Build(Height.AsAxis(new(0, 0), new(100, 0.8), new(200, 1)).RouteTo(_Output.BindAxis(Axis.X)));
		Assert.Equal([0.4, 0.8, 0.9], Places(Quantity.Height, 50, 100, 150));
	}

	/// <summary>Not where it was last, and not at the end that the number 0 would be.</summary>
	[Fact]
	public void WithoutData_ItRestsAtZero()
	{
		Build(Height.AsAxis(200, 0).RouteTo(_Output.BindAxis(Axis.X)));
		Assert.Equal([0, 0.5, 0], Places(Quantity.Height, null, 100, null));
	}

	[Fact]
	public void WithoutData_TheOneWithACenter_RestsThere()
	{
		Build(Height.AsCenteredAxis(-2, 2, 12).RouteTo(_Output.BindAxis(Axis.X)));
		Assert.Equal([0, -1, 0], Places(Quantity.Height, null, -2, null));
	}

	/// <summary>It is at 0 then, but that is no number that anybody has measured.</summary>
	[Fact]
	public void WithoutData_ItIsInNoZone()
	{
		var zone = Height.AsAxis(0, 200).InZone(0, 0.5);
		Build(zone.RouteTo(_Output.BindButton(1)), zone.Inverted().RouteTo(_Output.BindButton(2)));
		foreach (var (number, expected) in new (double?, string)[] { (null, ""), (50, "1"), (150, "2"), (null, ""), (50, "1") })
		{
			At(Quantity.Height, number);
			Assert.Equal(expected, string.Concat(Enumerable.Range(1, 2).Where(button => _Output.GetButtonState(button))));
		}
	}

	[Fact]
	public void ItCanDoWhatAnAxisCan()
	{
		var axis = Fine.AsAxis(0, 5);
		Build(axis.InZone(0.5, 1).RouteTo(_Output.BindButton(1)), axis.RouteTo(_Output.BindAxis(Axis.X), scale: 0.5));
		Assert.Equal(0.3, At(Quantity.Fine, 3));
		Assert.True(_Output.GetButtonState(1));
		At(Quantity.Fine, 1);
		Assert.False(_Output.GetButtonState(1));
	}

	[Fact]
	public void EqualOnes_AreEqual()
	{
		Assert.Equal(Fine.AsAxis(0, 5), Fine.AsAxis([new(0, 0), new(5, 1)]));
		Assert.Equal(Fine.AsAxis(0, 5).GetHashCode(), Fine.AsAxis(0, 5).GetHashCode());
		Assert.NotEqual(Fine.AsAxis(0, 5), Fine.AsAxis(0, 4));
		Assert.Contains("5 at 1", Fine.AsAxis(0, 5).ToString(), StringComparison.Ordinal);
	}

	// ---- Mistakes ---------------------------------------------------------------------------------

	public static TheoryData<string, bool, int, string> Faults => new()
	{
		{ "0 0", false, 0, "each of its two ends" },
		{ "0 0, 0 1", false, 1, "there twice" },
		{ "0 0, 5 0.5, 3 1", false, 2, "rise or fall" },
		{ "0 0, 2 0.5, 3 0.5, 5 1", false, 2, "places on the axis" },
		{ "0 0.1, 5 1", false, 0, "from 0 to 1" },
		{ "0 0, 5 0.9", false, 1, "from 0 to 1" },
		{ "0 -1, 5 1", true, 0, "center" },
		{ "0 0, 5 1", true, 0, "from -1 to 1" },
	};

	private static ImmutableArray<ValueAxisPoint> PointsOf(string text) =>
		[..text.Split(", ").Select(static point => point.Split(' ')).Select(static parts => new ValueAxisPoint(double.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture)))];

	[Theory]
	[MemberData(nameof(Faults))]
	public void PointsThatCannotBe_AreRefused(string text, bool isCentered, int index, string problem)
	{
		var points = PointsOf(text);
		IAxisSource axis = isCentered ? Height.AsCenteredAxis(points.AsSpan()) : Height.AsAxis(points.AsSpan());
		Assert.Contains(problem, Assert.ThrowsAny<Exception>(() => Build(axis.RouteTo(_Output.BindAxis(Axis.X)))).ToString(), StringComparison.Ordinal);

		var found = Assert.Single(ProfileValidator.Validate(Profile(Settings(points), isCentered), MeasuredValueTests.Asked), static found => found.Severity == ProblemSeverity.Error);
		Assert.Equal(("computed.axis.points", $"computed.a.settings.points[{index}]"), (found.Code, found.Path));
		Assert.Contains(problem, found.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void AnAxis_CannotBeMadeFromAnAxis()
	{
		var profile = Profile(Settings(PointsOf("0 0, 5 1"), """{ "kind": "axis", "device": "stick", "axis": "x" }"""));
		Assert.Contains(ProfileValidator.Validate(profile, MeasuredValueTests.Asked), static found => found is { Code: "value.kind", Path: "computed.a.settings.value" });
	}

	// ---- Profiles ---------------------------------------------------------------------------------

	private const string OfFine = """{ "kind": "computed", "source": "fine" }""";

	private static string Settings(ImmutableArray<ValueAxisPoint> points, string value = OfFine) => $$"""{ "value": {{value}}, "points": {{BuiltInSources.ToJson(points).ToJsonString()}} }""";

	private static LoadedProfile Profile(string settings, bool isCentered = false) => Load(Json("""
		{ "kind": "axis", "id": "r", "layer": "main", "source": { "kind": "computed", "source": "a" }, "target": { "output": "vjoy", "axis": "x" } }
		""").Replace("\"curves\": {", $$"""
		"computed": {
		  "fine": { "type": "test.measured", "name": "Crime stat", "settings": { "of": "fine" } },
		  "a": { "type": "{{(isCentered ? "centeredValueAxis" : "valueAxis")}}", "name": "Wanted", "settings": {{settings}} }
		}, "curves": {
		"""));

	public static TheoryData<string, bool, string> Written => new()
	{
		{ "0 0, 5 1", false, ".AsAxis(0, 5)" },
		{ "5 0, 0 1", false, ".AsAxis(5, 0)" },
		{ "0 0, 1 0.75, 5 1", false, ".AsAxis(new(0, 0), new(1, 0.75), new(5, 1))" },
		{ "-2 -1, 2 0, 12 1", true, ".AsCenteredAxis(-2, 2, 12)" },
		{ "-2 -1, 0 -0.2, 2 0, 12 1", true, ".AsCenteredAxis(new(-2, -1), new(0, -0.2), new(2, 0), new(12, 1))" },
	};

	[Theory]
	[MemberData(nameof(Written))]
	public void ItIsTheSame_InAProfile_InAScript_AndAfterAnImport(string text, bool isCentered, string script)
	{
		var points = PointsOf(text);
		var profile = Profile(Settings(points), isCentered);
		Assert.Empty(ProfileValidator.Validate(profile, MeasuredValueTests.Asked).Where(static found => found.Severity == ProblemSeverity.Error));
		Assert.Equal(ProfileDocument.ValueAxisFormatVersion, ProfileJson.Parse(ProfileJson.Write(profile.Document)).FormatVersion);

		var compiled = ProfileCompiler.Compile(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All);
		var source = Assert.IsAssignableFrom<ValueAxisSource>(Assert.IsType<AxisRoute>(Assert.Single(compiled.Routes)).Source);
		Assert.Equal(points, source.Points);
		Assert.Equal(isCentered, source is CenteredValueAxis);

		var export = ProfileScript.Export(profile, CustomTypes.All, "1.2.3").Text;
		Assert.Contains(script, export, StringComparison.Ordinal);
		var ran = Assert.IsAssignableFrom<ValueAxisSource>(Assert.IsType<AxisRoute>(Assert.Single(CompiledScript.Run(export, MeasuredValueTests.InScript).Routes)).Source);
		Assert.Equal(points, ran.Points);

		var again = ProfileExporter.Export(new() { Name = "again", CustomTypes = CustomTypes.All, Routes = compiled.Routes }).Document;
		var axis = Assert.Single(again.Computed!.Values, BuiltInSources.IsAxis);
		Assert.Equal((isCentered ? BuiltInSources.CenteredValueAxis : BuiltInSources.ValueAxis, null), (axis.Type, axis.Inverted));
		Assert.Equal(points, BuiltInSources.PointsIn(axis)!.Value);
		Assert.Contains(again.Computed.Values, static value => value.Type == "test.measured");
	}

	/// <summary>A preview in the editor doesn't have the code of the value, and shows a moving axis in its place.</summary>
	[Fact]
	public void APreview_WorksWithoutTheCodeOfTheValue()
	{
		var profile = Profile(Settings(PointsOf("0 0, 5 1")));
		var route = ProfileCompiler.Simulate(profile, profile.Document.Routes!.Value[0]);
		Assert.NotNull(route);
	}
}
