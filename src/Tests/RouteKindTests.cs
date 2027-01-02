using System.Text.Json;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>An axis route that becomes a merged axis, a fine axis or an absolute from relative one, and back.</summary>
public sealed class RouteKindTests
{
	private static readonly AxisTargetDto Y = new() { Output = "vjoy", Axis = InputAbstractions.Axis.Y };
	private static readonly DeviceAxisSourceDto Other = new() { Device = "stick", Axis = InputAbstractions.Axis.Z };

	private static (ProfileDocument Document, RouteDto Route) Parse(string extra = "") =>
		ProfileJson.Parse(Json(AxisRoute(extra: extra))) is var document ? (document, document.Routes!.Value[0]) : default;

	private static void AssertValid(ProfileDocument document, RouteDto route)
	{
		var changed = document with { Routes = [route] };
		Assert.DoesNotContain(ProfileValidator.Validate(LoadedProfile.FromDocument(changed)), static problem => problem.Severity == ProblemSeverity.Error);
		// It is still the same after it was written and read.
		Assert.Equal(ProfileJson.Write(changed), ProfileJson.Write(ProfileJson.Parse(ProfileJson.Write(changed))));
	}

	[Fact]
	public void EveryKind_HasAName_AndOnlyAxisRoutesHaveAKind()
	{
		var (document, route) = Parse();
		Assert.Equal(RouteKind.Axis, RouteKinds.Of(route));
		Assert.Equal(["Axis", "Merged from two axes", "Split into two halves", "Fine axis", "Absolute from relative"], RouteKinds.All.Select(RouteKinds.Name));
		Assert.Null(RouteKinds.Of(new MacroRouteDto { Id = "m", Layer = "main", Source = new DeviceButtonSourceDto { Device = "stick", Button = 1 } }));
		Assert.NotNull(document);
	}

	[Fact]
	public void Merged_AsksForASecondInput_AndKeepsTheSettingsOnTheFirst()
	{
		var (document, route) = Parse(""", "scale": 0.5, "modifier": { "kind": "curve", "exponent": 2 }, "replaces": []""");
		Assert.Equal(RouteKindNeed.SecondInput, RouteKinds.Needs(route, RouteKind.Merged));
		Assert.Same(route, RouteKinds.Convert(route, RouteKind.Merged));
		var merged = Assert.IsType<MergedAxisRouteDto>(RouteKinds.Convert(route, RouteKind.Merged, Other));
		Assert.Equal(((AxisRouteDto)route).Source, merged.First.Source);
		Assert.Equal(0.5, merged.First.Scale);
		Assert.Equal(2.0, Assert.IsType<CurveDto>(merged.First.Modifier).Exponent);
		Assert.Equal(Other, merged.Second.Source);
		Assert.Null(merged.Mode);
		Assert.Empty(merged.Replaces!.Value);
		Assert.Equal((route.Id, route.Layer), (merged.Id, merged.Layer));
		AssertValid(document, merged);

		// And back: the first input stays with what it had.
		Assert.Equal(route, RouteKinds.Convert(merged, RouteKind.Axis));
	}

	/// <summary>Two brakes on one output: nobody pushes, so the game must not see a half-pulled brake.</summary>
	[Theory]
	[InlineData(null, -1.0)]
	[InlineData("min", -1.0)]
	[InlineData("max", 1.0)]
	public void TheOnePushedFurther_MovesTheOutputFromEndToEnd(string? restsAt, double rest)
	{
		var json = Json(AxisRoute());
		if (restsAt is not null)
		{
			var entry = $$"""{ "neutral": { "kind": "{{restsAt}}" } }""";
			json = json.Replace("\"identities\"", $$"""
				"axes": { "x": {{entry}}, "z": {{entry}} }, "identities"
				""", StringComparison.Ordinal);
		}

		var document = ProfileJson.Parse(json);
		var merged = (MergedAxisRouteDto)RouteKinds.Convert(document.Routes!.Value[0], RouteKind.Merged, Other);
		var route = RouteReading.WithChoice(document, document.Routes.Value[0], RouteKinds.Combined(document, merged, MergeResult.Further, null));
		AssertValid(document, route);

		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(InputAbstractions.Axis.X).AddAxis(InputAbstractions.Axis.Z).Build();
		var output = fakes.AddOutputDevice().AddAxis(InputAbstractions.Axis.X).Build();
		var compiled = ProfileCompiler.Compile(LoadedProfile.FromDocument(document with { Routes = [route] }), new Dictionary<string, int> { ["stick"] = 0 });
		using var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, OutputDeviceFactory = fakes.OutputDeviceFactory, TimeSource = fakes.TimeSource, HostInput = fakes.HostInput, Routes = compiled.Routes,
		});

		Assert.Equal(-1.0, With(rest, rest), 1e-3);
		Assert.Equal(1.0, With(-rest, rest), 1e-3);
		Assert.Equal(1.0, With(rest, -rest), 1e-3);
		Assert.Equal(0.0, With(0.0, rest), 1e-3);

		double With(double first, double second)
		{
			stick.SetAxisValue(InputAbstractions.Axis.X, first);
			stick.SetAxisValue(InputAbstractions.Axis.Z, second);
			fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
			runtime.ProcessFrame();
			return output.GetAxisValue(InputAbstractions.Axis.X);
		}
	}

	[Fact]
	public void Fine_AsksForASecondOutput_ThatIsAnotherAxis()
	{
		var (document, route) = Parse(""", "offset": 0.1, "modifier": { "kind": "curve", "max": 0.5 }""");
		Assert.Equal(RouteKindNeed.SecondOutput, RouteKinds.Needs(route, RouteKind.Fine));
		Assert.Same(route, RouteKinds.Convert(route, RouteKind.Fine, ((AxisRouteDto)route).Target));
		var fine = Assert.IsType<FineAxisRouteDto>(RouteKinds.Convert(route, RouteKind.Fine, Y));
		Assert.Equal((((AxisRouteDto)route).Target, Y, RouteKinds.FineScale), (fine.Coarse, fine.Fine, fine.FineScale));
		Assert.Equal(0.1, fine.Offset);
		Assert.Equal(0.5, Assert.IsType<CurveDto>(fine.Modifier).Max);
		Assert.Null(fine.SwitchAxes);
		AssertValid(document, fine);
		Assert.Equal(route, RouteKinds.Convert(fine, RouteKind.Axis));
	}

	[Fact]
	public void Relative_MayUseOneOutputForBothWays_AndHasNoCurve()
	{
		var (document, route) = Parse(""", "modifier": { "kind": "curve", "max": 0.5 }""");
		var target = ((AxisRouteDto)route).Target;
		var relative = Assert.IsType<AbsoluteRelativeRouteDto>(RouteKinds.Convert(route, RouteKind.Relative, target));
		Assert.Equal((target, target), (relative.Increase, relative.Decrease));
		AssertValid(document, relative);
		Assert.Null(((AxisRouteDto)RouteKinds.Convert(relative, RouteKind.Axis)).Modifier);
	}

	[Fact]
	public void FineAndRelative_KeepBothOutputsBetweenThem_ButAFineAxisNeedsTwo()
	{
		var (document, route) = Parse();
		var fine = RouteKinds.Convert(route, RouteKind.Fine, Y);
		Assert.Equal(RouteKindNeed.Nothing, RouteKinds.Needs(fine, RouteKind.Relative));
		var relative = Assert.IsType<AbsoluteRelativeRouteDto>(RouteKinds.Convert(fine, RouteKind.Relative));
		Assert.Equal(Y, relative.Decrease);
		AssertValid(document, relative);
		Assert.IsType<FineAxisRouteDto>(RouteKinds.Convert(relative, RouteKind.Fine));

		var one = RouteKinds.Convert(route, RouteKind.Relative, ((AxisRouteDto)route).Target);
		Assert.Equal(RouteKindNeed.SecondOutput, RouteKinds.Needs(one, RouteKind.Fine));
		Assert.Same(one, RouteKinds.Convert(one, RouteKind.Fine));
	}

	[Fact]
	public void FineAndRelative_NeedAPosition()
	{
		var route = new AxisRouteDto { Id = "r", Layer = "main", Source = new MouseAxisSourceDto { Axis = InputAbstractions.MouseAxis.X }, Target = Y };
		Assert.NotNull(RouteKinds.WhyNot(route, RouteKind.Fine));
		Assert.NotNull(RouteKinds.WhyNot(route, RouteKind.Relative));
		Assert.Null(RouteKinds.WhyNot(route, RouteKind.Merged));
		Assert.Same(route, RouteKinds.Convert(route, RouteKind.Fine, Y with { Axis = InputAbstractions.Axis.Z }));

		// What code works out has a position too.
		var computed = route with { Source = new ComputedAxisSourceDto { Source = "cs" } };
		Assert.Null(RouteKinds.WhyNot(computed, RouteKind.Fine));
		Assert.Null(RouteKinds.WhyNot(computed, RouteKind.Relative));
		Assert.Equal(computed.Source, Assert.IsType<FineAxisRouteDto>(RouteKinds.Convert(computed, RouteKind.Fine, Y with { Axis = InputAbstractions.Axis.Z })).Source);
		Assert.Equal([true, true, false], ((AxisSourceDto[])[Other, computed.Source, route.Source]).Select(PickerControls.IsPosition));
		Assert.Equal(["cs"], ComputedInputs.Of(RouteKinds.Convert(computed, RouteKind.Relative, Y)));
	}

	[Fact]
	public void TheFieldsOfARelativeRoute_AreAllThere_WithTheLibrarysUsualValues()
	{
		// Every number of the route has a field, under the name the file has for it.
		var names = typeof(AbsoluteRelativeRouteDto).GetProperties()
			.Where(static property => property.PropertyType == typeof(double?))
			.Select(static property => JsonNamingPolicy.CamelCase.ConvertName(property.Name));
		Assert.Equal(names.Order(), RelativeFields.All.Select(static field => field.Name).Order());

		var usual = new InputAbstractions.AbsoluteRelativeAxisOptions { IncreaseAxis = default!, DecreaseAxis = default! };
		var expected = new Dictionary<string, double>
		{
			["sourceInputMinimum"] = usual.SourceInputMinimum, ["sourceInputMaximum"] = usual.SourceInputMaximum,
			["increaseRestPosition"] = usual.IncreaseRestPosition, ["decreaseRestPosition"] = usual.DecreaseRestPosition,
			["minimum"] = usual.Minimum, ["maximum"] = usual.Maximum, ["initialValue"] = usual.InitialValue, ["gain"] = usual.Gain,
			["maxOutput"] = usual.MaxOutput, ["minOutput"] = usual.MinOutput, ["errorTolerance"] = usual.ErrorTolerance,
			["outputRiseMs"] = usual.OutputRiseTime.TotalMilliseconds, ["outputFallMs"] = usual.OutputFallTime.TotalMilliseconds,
			["increaseTimeToFullMs"] = usual.IncreaseTimeToFull.TotalMilliseconds, ["decreaseTimeToFullMs"] = usual.DecreaseTimeToFull.TotalMilliseconds,
			["increaseResponseExponent"] = usual.IncreaseResponseExponent, ["decreaseResponseExponent"] = usual.DecreaseResponseExponent,
		};
		foreach (var field in RelativeFields.All)
		{
			Assert.Equal(expected.GetValueOrDefault(field.Name), field.Usual);
		}
	}

	[Fact]
	public void AFieldOfARelativeRoute_IsReadAndSet_AndTheUsualValueStaysOutOfTheFile()
	{
		var (_, route) = Parse();
		var relative = (AbsoluteRelativeRouteDto)RouteKinds.Convert(route, RouteKind.Relative, Y);
		foreach (var field in RelativeFields.All)
		{
			var set = RelativeFields.With(relative, field, field.Usual + 0.25);
			Assert.Equal(field.Usual + 0.25, field.Get(set));
			Assert.Equal(relative, RelativeFields.With(set, field, field.Usual));
			Assert.Equal(relative, RelativeFields.With(set, field, null));
		}
	}
}
