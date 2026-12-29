using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>"This is intended" on the warning about a possible circle, and how the mark is taken away again.</summary>
public sealed class ReadBackMarksTests
{
	private const string Landing = """{ "id": "landing", "name": "Landing", "onActivated": [ {{0}} ], "onDeactivated": [] }""";

	/// <summary>Reads a control to switch a mode on, and entering the mode sends it.</summary>
	private static ProfileDocument Circle(string source, string step) => ProfileJson.Parse(Json(
		layers: Landing.Replace("{{0}}", step), layerControls: $$"""{ "kind": "hold", "id": "h", "source": {{source}}, "layer": "landing" }"""));

	private static ProfileProblem[] Problems(ProfileDocument document) => [..ProfileValidator.Validate(LoadedProfile.FromDocument(document))];

	[Theory]
	[InlineData("""{ "kind": "key", "key": "F9" }""", """{ "kind": "pressKey", "key": "F9" }""")]
	[InlineData("""{ "kind": "key", "key": "D5" }""", """{ "kind": "pressKey", "key": "D5" }""")]
	[InlineData("""{ "kind": "mouseButton", "button": "left" }""", """{ "kind": "pressMouseButton", "button": "left" }""")]
	[InlineData("""{ "kind": "mouseButton", "button": "x2" }""", """{ "kind": "pressMouseButton", "button": "x2" }""")]
	public void TheMark_TakesTheWarningAway(string source, string step)
	{
		var document = Circle(source, step);
		var problem = Assert.Single(Problems(document));
		Assert.Equal("cascade.possible", problem.Code);
		var mark = ReadBackMarks.Of(document, problem)!;
		Assert.Equal(ReadBackMarks.OfControl(document.LayerControls!.Value[0].Source), mark);

		var marked = ReadBackMarks.Add(document, mark);
		Assert.Empty(Problems(marked));
		Assert.Same(marked, ReadBackMarks.Add(marked, mark));

		var without = ReadBackMarks.Remove(marked, mark);
		Assert.Null(without.ReadBack);
		Assert.Single(Problems(without));
	}

	[Fact]
	public void EveryKindOfControl_IsFoundByItsId()
	{
		var document = ProfileJson.Parse(Json());
		Assert.Equal(new ReadBackMouseAxisDto { Axis = MouseAxis.Y }, Of("mouse:y"));
		Assert.Equal(new ReadBackOutputAxisDto { Output = "vjoy", Axis = Axis.Z }, Of("output:vjoy.z"));
		Assert.Equal(new ReadBackOutputButtonDto { Output = "vjoy", Button = 12 }, Of("output:vjoy.button.12"));

		// A key that has no name in the list of keys.
		Key unnamed = new(0x1F3);
		Assert.Equal(new ReadBackKeyDto { Key = unnamed }, Of($"key:{unnamed}"));

		Assert.Null(Of("gear"));
		Assert.Null(Of("output:other.button.1"));
		Assert.Null(ReadBackMarks.Of(document, Problem("layer.cascade", "key:F9")));

		ReadBackDto? Of(string id) => ReadBackMarks.Of(document, Problem("cascade.possible", id));
	}

	[Fact]
	public void AMarkForNothing_IsFoundByItsProblem()
	{
		var document = ReadBackMarks.Add(ReadBackMarks.Add(Circle("""{ "kind": "key", "key": "F9" }""", """{ "kind": "pressKey", "key": "F9" }"""),
			new ReadBackKeyDto { Key = NamedKey.F9 }), new ReadBackKeyDto { Key = NamedKey.F10 });
		var problem = Assert.Single(Problems(document));
		Assert.Equal(new ReadBackKeyDto { Key = NamedKey.F10 }, ReadBackMarks.Unused(document, problem));
		Assert.Null(ReadBackMarks.Of(document, problem));
		Assert.Null(ReadBackMarks.Unused(document, Problem("cascade.possible", "key:F9")));
	}

	[Fact]
	public void SourcesAndTargets_HaveTheSameMark()
	{
		Assert.Equal(ReadBackMarks.OfControl(new KeySourceDto { Key = NamedKey.F9 }), ReadBackMarks.OfControl(new KeyTargetDto { Key = NamedKey.F9 }));
		Assert.Equal(ReadBackMarks.OfControl(new MouseAxisSourceDto { Axis = MouseAxis.X }), ReadBackMarks.OfControl(MouseDirection.X));
		Assert.Equal(ReadBackMarks.OfControl(new MouseAxisSourceDto { Axis = MouseAxis.Wheel }), ReadBackMarks.OfControl(ScrollAxis.Vertical));
		Assert.Equal(new ReadBackOutputButtonDto { Output = "vjoy", Button = 2 }, ReadBackMarks.OfControl(new OutputButtonTargetDto { Output = "vjoy", Button = 2 }));
		Assert.Equal(new ReadBackOutputAxisDto { Output = "vjoy", Axis = Axis.X }, ReadBackMarks.OfControl(new AxisTargetDto { Output = "vjoy", Axis = Axis.X }));
		Assert.Null(ReadBackMarks.OfControl(new DeviceButtonSourceDto { Device = "stick", Button = 1 }));
		Assert.Null(ReadBackMarks.OfControl(ScrollAxis.Horizontal));
		Assert.Null(ReadBackMarks.OfControl(null));
	}

	private static ProfileProblem Problem(string code, string id) =>
		new() { Severity = ProblemSeverity.Warning, Code = code, Path = "routes[0]", Message = string.Empty, Ids = [id] };
}
