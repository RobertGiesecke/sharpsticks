using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Finding, before a change, that it would leave a mode with one of the two outputs of a route.</summary>
public sealed class HalfOverrideTests
{
	private const string Layers = """{ "id": "a", "name": "A" }, { "id": "child", "name": "Child", "base": "a" }""";

	private static ProfileDocument Document() => ProfileJson.Parse(Json(
		string.Join(", ", AxisRoute(), AxisRoute("pitch", "main", "y", "y"), AxisRoute("own", "a", "z", "z")), Layers));

	private static AxisTargetDto Out(InputAbstractions.Axis axis) => new() { Output = "vjoy", Axis = axis };

	private static ProfileDocument With(ProfileDocument document, string id, Func<RouteDto, RouteDto> change) => RouteModifier.Replace(document, id, change);

	private static void SameAsTheValidator(ProfileDocument document) => Assert.Equal(
		ProfileValidator.Validate(LoadedProfile.FromDocument(document)).Count(static problem => problem.Code == "axis.half-override") > 0,
		!HalfOverrides.Of(document).IsEmpty);

	[Fact]
	public void AFineAxis_OntoAnOutputThatAModeReplaces_BreaksThatMode()
	{
		var document = Document();
		Assert.Empty(HalfOverrides.Of(document));
		// "own" of the mode A goes to z.
		var broken = With(document, "roll", route => RouteKinds.Convert(route, RouteKind.Fine, Out(InputAbstractions.Axis.Z)));
		Assert.Equal(new HalfOverride("a", "roll"), HalfOverrides.Added(document, broken));
		SameAsTheValidator(broken);

		var fine = With(document, "roll", route => RouteKinds.Convert(route, RouteKind.Fine, Out(InputAbstractions.Axis.Rx)));
		Assert.Null(HalfOverrides.Added(document, fine));
		SameAsTheValidator(fine);
	}

	[Fact]
	public void ARouteOfAMode_OntoOneHalf_BreaksIt_AndOntoNothingOfIt_DoesNot()
	{
		var document = With(Document(), "roll", route => RouteKinds.Convert(route, RouteKind.Fine, Out(InputAbstractions.Axis.Rx)));
		var half = With(document, "own", route => ((AxisRouteDto)route) with { Target = Out(InputAbstractions.Axis.Rx) });
		Assert.Equal(new HalfOverride("a", "roll"), HalfOverrides.Added(document, half));
		SameAsTheValidator(half);
		// What was broken before is not what this change breaks.
		Assert.Null(HalfOverrides.Added(half, half));
		Assert.Null(HalfOverrides.Added(document, With(document, "own", route => ((AxisRouteDto)route) with { Target = Out(InputAbstractions.Axis.Ry) })));
	}

	[Fact]
	public void AbsoluteFromRelative_WithOneOutputForBothWays_HasNoHalves()
	{
		var document = Document();
		var one = With(document, "roll", route => RouteKinds.Convert(route, RouteKind.Relative, Out(InputAbstractions.Axis.X)));
		Assert.False(HalfOverrides.IsPair(one.Routes!.Value.First(static route => route.Id == "roll")));
		var two = With(document, "roll", route => RouteKinds.Convert(route, RouteKind.Relative, Out(InputAbstractions.Axis.Z)));
		Assert.Equal(new HalfOverride("a", "roll"), HalfOverrides.Added(document, two));
		SameAsTheValidator(two);
	}
}
