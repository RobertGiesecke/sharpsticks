using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A step that is moved from the steps of a macro route into those of a mode, and back.</summary>
public sealed class StepListTests
{
	private const string Macro = """
		{ "kind": "macro", "id": "mac", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 },
		  "onPress": [ { "kind": "press", "output": "vjoy", "button": 3 }, { "kind": "wait", "durationMs": 20 }, { "kind": "release", "output": "vjoy", "button": 3 },
		               { "kind": "press", "output": "vjoy", "button": 4 } ] }
		""";

	private static ProfileDocument Document() => ProfileJson.Parse(Json(Macro, """{ "id": "a", "name": "A", "onActivated": [ { "kind": "release", "output": "vjoy", "button": 9 } ] }"""));

	private static readonly StepListRef Press = StepListRef.OfRoute("mac", false);
	private static readonly StepListRef Enter = StepListRef.OfMode("a", false);
	private static readonly StepListRef Leave = StepListRef.OfMode("a", true);

	private static int Count(ProfileDocument document, StepListRef list) => StepLists.Get(document, list).OrEmpty().Length;

	[Fact]
	public void ATap_MovesAsOneStep_IntoTheStepsOfAMode()
	{
		var document = Document();
		// The tap is three actions and one step.
		Assert.Equal(2, ModeSteps.Read(document, StepLists.Get(document, Press)).Length);
		var moved = StepLists.Move(document, Press, 0, Enter, 0, copy: false);
		Assert.Equal(1, Count(moved, Press));
		Assert.Equal(4, Count(moved, Enter));
		Assert.IsType<ReleaseDto>(StepLists.Get(moved, Enter)!.Value[3]);
		Assert.DoesNotContain(ProfileValidator.Validate(LoadedProfile.FromDocument(moved)), static problem => problem.Severity == ProblemSeverity.Error);
	}

	[Fact]
	public void ACopy_Stays_AndAnEmptyListTakesIt()
	{
		var document = Document();
		var copied = StepLists.Move(document, Press, 1, Leave, 5, copy: true);
		Assert.Equal(4, Count(copied, Press));
		Assert.Equal(1, Count(copied, Leave));
		var back = StepLists.Move(copied, Leave, 0, StepListRef.OfRoute("mac", true), 0, copy: false);
		Assert.Equal(0, Count(back, Leave));
		Assert.Equal(1, Count(back, StepListRef.OfRoute("mac", true)));
	}

	[Fact]
	public void WhatIsNotThere_ChangesNothing()
	{
		var document = Document();
		Assert.Same(document, StepLists.Move(document, Press, 7, Enter, 0, copy: false));
		Assert.Same(document, StepLists.Move(document, Press, 0, StepListRef.OfMode("gone", false), 0, copy: false));
		Assert.Same(document, StepLists.Move(document, StepListRef.OfRoute("roll", false), 0, Enter, 0, copy: false));
		Assert.Same(document, StepLists.Move(document, Press, 0, Press, 1, copy: false));
	}
}
