using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The modifier for what comes out of two merged axes: where it runs, in a profile, in a script, and where the editor shows it.</summary>
public sealed class MergedResultTests : IDisposable
{
	private const string Curved = """{ "kind": "curve", "exponent": 2 }""";

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeJoystickDevice _Other;
	private readonly FakeOutputDevice _Output;

	public MergedResultTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).Build();
		_Other = _Fakes.AddInputDevice("Other", deviceId: 1).AddAxis(Axis.X).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private double Out => _Output.GetAxisValue(Axis.X);

	private IConfigurableRoute Merge(IAxisModifier? modifier, MergeMode mode = MergeMode.Sum, AxisBinding? second = null) =>
		_Stick.BindAxis(Axis.X).MergeWith(second ?? _Stick.BindAxis(Axis.Y), new() { OutputBinding = _Output.BindAxis(Axis.X), Mode = mode, Modifier = modifier });

	private Runtime<FakeJoystickDevice, FakeOutputDevice> Build(params IConfigurableRoute[] routes) =>
		(Runtime<FakeJoystickDevice, FakeOutputDevice>)Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
			DeviceOwnership = DeviceOwnership.Caller, Routes = [..routes],
		});

	private void Run(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, double milliseconds)
	{
		for (var left = milliseconds; left > 0.0; left--)
		{
			_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(1));
			runtime.ProcessFrame();
		}
	}

	private static MergedAxisRouteDto Route(string modifier = Curved, string first = "", string id = "m") => (MergedAxisRouteDto)Document(modifier, first, id).Routes!.Value[0];

	private static ProfileDocument Document(string? modifier = Curved, string first = "", string id = "m", string curves = "") => ProfileJson.Parse(Json($$"""
		{ "kind": "mergedAxis", "id": "{{id}}", "layer": "main", "first": { "source": { "kind": "axis", "device": "stick", "axis": "x" }{{first}} }, "second": { "source": { "kind": "axis", "device": "stick", "axis": "y" } },
		  "target": { "output": "vjoy", "axis": "x" }{{(modifier is null ? "" : $", \"modifier\": {modifier}")}} }
		""", curves: curves));

	[Theory]
	[InlineData(MergeMode.Sum, 0.3, 0.2, 0.25)]
	[InlineData(MergeMode.Max, 0.2, 0.5, 0.25)]
	[InlineData(MergeMode.Sum, -0.6, 0.2, -0.16)]
	public void OneCurve_ShapesBothTogether(MergeMode mode, double x, double y, double expected)
	{
		using var runtime = Build(Merge(new AxisCurve { Exponent = 2.0 }, mode));
		_Stick.SetAxisValue(Axis.X, x);
		_Stick.SetAxisValue(Axis.Y, y);
		runtime.ProcessFrame();
		Assert.Equal(expected, Out, 1e-9);
	}

	[Fact]
	public void ASmoothing_OfBoth_GoesOnWithoutTheFirstInput()
	{
		using var runtime = Build(Merge(new Smoothing { Over = TimeSpan.FromMilliseconds(50) }, second: _Other.BindAxis(Axis.X)));
		_Other.SetAxisValue(Axis.X, 0.0);
		Run(runtime, 5);
		runtime.SetDevice(0, null);
		Run(runtime, 100);
		_Other.SetAxisValue(Axis.X, 0.8);
		Run(runtime, 2);
		// The other input is there, so it moves as smoothly as before.
		Assert.InRange(Out, 0.0001, 0.5);
		Run(runtime, 500);
		Assert.Equal(0.8, Out, 2);
	}

	[Fact]
	public void AnApply_ThatOnlyChangesTheCurve_LeavesNoGap()
	{
		using var before = Build(Merge(new Smoothing { Over = TimeSpan.FromMilliseconds(50) }));
		Run(before, 5);
		_Stick.SetAxisValue(Axis.X, 0.5);
		Run(before, 20);
		var at = Out;
		Assert.InRange(at, 0.01, 0.49);

		using var after = Build(Merge(new Smoothing { Over = TimeSpan.FromMilliseconds(60) }));
		((IHandoverRuntime)after).TakeOverFrom(before);
		Assert.Equal(at, Out, 1e-3);
		Run(after, 1);
		Assert.Equal(at, Out, 0.05);
	}

	[Fact]
	public void ItIsTheSame_InAProfile_InAScript_AndAfterAnImport()
	{
		var profile = LoadedProfile.FromDocument(ProfileJson.Parse(ProfileJson.Write(Document())));
		Assert.DoesNotContain(ProfileValidator.Validate(profile), static problem => problem.Severity == ProblemSeverity.Error);
		var compiled = ProfileCompiler.Compile(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All);
		Assert.Equal(new AxisCurve { Exponent = 2.0 }, Result(compiled.Routes));

		var script = ProfileScript.Export(profile, CustomTypes.All, "1.2.3");
		Assert.Contains("Modifier = ", script.Text, StringComparison.Ordinal);
		Assert.Equal(new AxisCurve { Exponent = 2.0 }, Result(CompiledScript.Run(script.Text).Routes));

		var exported = Assert.IsType<MergedAxisRouteDto>(Assert.Single(ProfileExporter.Export(new() { Name = "again", Routes = compiled.Routes }).Document.Routes!.Value));
		Assert.Equal(2.0, Assert.IsType<CurveDto>(exported.Modifier).Exponent);

		static IAxisModifier? Result(ImmutableArray<IConfigurableRoute> routes) =>
			Assert.IsType<MergeAxesModifier>(Assert.IsType<AxisRoute>(Assert.Single(routes)).Modifier).OutputModifier;
	}

	[Fact]
	public void AMergeWithoutOne_KeepsItsVersion() => Assert.False(FormatGaps.IsIn(Document(null)));

	[Fact]
	public void AProblemInIt_HasItsPlace()
	{
		var document = Document("""{ "kind": "curve", "exponent": -1 }""");
		var problem = Assert.Single(ProfileValidator.Validate(LoadedProfile.FromDocument(document)), static problem => problem.Severity == ProblemSeverity.Error);
		Assert.StartsWith("routes[0].modifier", problem.Path, StringComparison.Ordinal);
		var found = ProblemPlace.Of(new("test", 1, document), problem);
		Assert.Contains("what comes out", found.Words, StringComparison.Ordinal);
		Assert.Equal(("m", ModifierSlots.Result), (found.Place?.Route, found.Place?.Stage));
	}

	[Theory]
	[InlineData("routes[0].modifier.exponent", "stage-select-result")]
	[InlineData("routes[0].first.modifier.exponent", "stage-select")]
	[InlineData("routes[0].second.modifier", "stage-select-second")]
	[InlineData("routes[0].second.source.axis", "origin-in2")]
	public void AProblem_LeadsToItsField(string path, string expected)
	{
		var document = Document();
		Assert.Equal(expected, ProblemField.Of(document, new() { Severity = ProblemSeverity.Error, Code = "test", Path = path, Message = "" }, "main", document.Routes!.Value[0]));
	}

	[Fact]
	public void ItIsReadAndSetByItsPlace()
	{
		var (document, route) = (Document(first: """, "modifier": { "kind": "curve", "max": 0.5 }"""), Route(first: """, "modifier": { "kind": "curve", "max": 0.5 }"""));
		Assert.Equal(2.0, Assert.IsType<CurveDto>(ModifierStages.Get(route, ModifierSlots.Result)).Exponent);
		Assert.Equal("routes[0].modifier", ModifierStages.Path(document, route, ModifierSlots.Result));
		var changed = (MergedAxisRouteDto)ModifierStages.Set(route, ModifierSlots.Result, null);
		Assert.Null(changed.Modifier);
		Assert.Equal(route.First, changed.First);
		Assert.Equal("route:m", LiveTuning.IdAt(document, "routes[0].modifier"));
		Assert.Equal(2.0, Assert.IsType<CurveDto>(CurveTunes.Find(document, "route:m")).Exponent);
	}

	[Theory]
	[InlineData("", 1)]
	[InlineData(""", "modifier": { "kind": "curve", "max": 0.5 }""", 2)]
	public void AnAxisThatIsNoLongerMerged_StillGoesThroughBoth(string first, int count)
	{
		var axis = Assert.IsType<AxisRouteDto>(RouteKinds.Convert(Route(first: first), RouteKind.Axis));
		Assert.Equal(count, axis.Modifier is ModifierChainDto { Steps: var steps } ? steps.Length : 1);
		Assert.Equal(2.0, Assert.IsType<CurveDto>(axis.Modifier is ModifierChainDto chain ? chain.Steps[^1] : axis.Modifier).Exponent);
	}

	[Fact]
	public void AShared_IsFound_WhereItIsUsed()
	{
		var document = Document("""{ "kind": "ref", "curve": "soft" }""", curves: """ "soft": { "kind": "curve", "name": "Soft", "max": 0.5 } """);
		Assert.Single(ModifierUses.Of(new("test", 1, document), "soft"));

	}

	[Fact]
	public void TheNumbers_CanBeTuned_WhileItRuns()
	{
		using var outputs = new FakeOutputDeviceFactory();
		outputs.Register(_Output);
		using var running = ProfileRuntime.Build(LoadedProfile.FromDocument(Document()), _Fakes.InputDeviceFactory, outputs, settings: new() { EnableLiveTuning = true });
		_Stick.SetAxisValue(Axis.X, 0.5);
		_Stick.SetAxisValue(Axis.Y, 0.0);
		running.ProcessFrame();
		Assert.Equal(0.25, Out, 1e-9);
		Assert.True(running.TryTune("route:m", new Dictionary<string, double> { ["exponent"] = 1.0 }));
		running.ProcessFrame();
		Assert.Equal(0.5, Out, 1e-9);
	}
}
