using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Which problems the list shows as one, because one fix takes them all away.</summary>
public sealed class ProblemGroupsTests
{
	private static ProfileProblem Problem(string code, string path, string message, ProblemSeverity severity = ProblemSeverity.Error) =>
		new() { Severity = severity, Code = code, Path = path, Message = message, Ids = [] };

	private static string[] Lines(params ProfileProblem[] problems) =>
		[..ProblemGroups.Of([..problems]).Select(static group => group.More.IsEmpty ? group.Head.Path : $"{group.Head.Path} + {string.Join(' ', group.More.Select(static more => more.Path))} ({group.MoreText})")];

	[Fact]
	public void TheSameMissingThing_AtManyPlaces_IsOneLine()
	{
		var lines = Lines(
			Problem("device.unknown", "routes[0].source.device", "There is no device 'pedals'."),
			Problem("value.range", "routes[0].scale", "The value must be between -10 and 10."),
			Problem("device.unknown", "routes[1].source.device", "There is no device 'pedals'."),
			Problem("device.unknown", "routes[2].source.device", "There is no device 'throttle'."),
			Problem("device.unknown", "layerControls[0].source.device", "There is no device 'pedals'."));
		Assert.Equal(
		[
			"routes[0].source.device + routes[1].source.device layerControls[0].source.device (2 more like this)",
			"routes[0].scale",
			"routes[2].source.device",
		], lines);
	}

	/// <summary>The text ends with how each button is shown. The cause is the device all the same.</summary>
	[Fact]
	public void ADeviceWithTooFewButtons_IsOneLine()
	{
		var lines = Lines(
			Problem("button.missing", "routes[0].source.button", "'Stick' has only 12 buttons on this system. 'Hat 2 right' is button 14.", ProblemSeverity.Warning),
			Problem("button.missing", "routes[1].source.button", "'Stick' has only 12 buttons on this system. 'Hat 2 up' is button 15.", ProblemSeverity.Warning),
			Problem("button.missing", "routes[2].source.button", "'Throttle' has only 12 buttons on this system.", ProblemSeverity.Warning));
		Assert.Equal(["routes[0].source.button + routes[1].source.button (1 more like this)", "routes[2].source.button"], lines);
	}

	[Fact]
	public void WrongValuesWithTheSameText_StaySeparate()
	{
		var lines = Lines(
			Problem("button.range", "routes[0].source.button", "Buttons are numbered from 1."),
			Problem("button.range", "routes[1].source.button", "Buttons are numbered from 1."),
			Problem("value.range", "routes[1].scale", "The value must be between -10 and 10."),
			Problem("value.range", "routes[2].scale", "The value must be between -10 and 10."));
		Assert.Equal(4, lines.Length);
	}

	[Fact]
	public void AWarning_IsNotPutWithAnError()
	{
		var lines = Lines(
			Problem("modifier.custom.unknown", "routes[0].modifier", "There is no curve type 'Soft'.", ProblemSeverity.Warning),
			Problem("modifier.custom.unknown", "routes[1].modifier", "There is no curve type 'Soft'."));
		Assert.Equal(2, lines.Length);
	}

	[Fact]
	public void WhatAMissingPackageMakesUnknown_FollowsFromIt()
	{
		var groups = ProblemGroups.Of(
		[
			Problem("modifier.custom.unknown", "routes[0].modifier", "There is no curve type 'Soft' in 'Some.Package'."),
			Problem("package.unknown", "routes[0].modifier.package", "The profile doesn't list the package 'Some.Package'."),
			Problem("action.custom.unknown", "routes[1].onPress[0]", "There is no step type 'Fire' in 'Some.Package'."),
			Problem("package.unknown", "routes[1].onPress[0].package", "The profile doesn't list the package 'Some.Package'."),
			Problem("package.unknown", "computed.pull.package", "The profile doesn't list the package 'Other.Package'."),
			Problem("source.custom.unknown", "computed.pull", "There is no input type 'Pull' in 'Other.Package'."),
			Problem("modifier.custom.unknown", "curves.own", "There is no curve type 'Mine'."),
		]);
		Assert.Equal(["routes[0].modifier.package", "computed.pull.package", "curves.own"], groups.Select(static group => group.Head.Path));
		Assert.Equal(["routes[0].modifier", "routes[1].onPress[0]", "routes[1].onPress[0].package"], groups[0].More.Select(static more => more.Path));
		Assert.True(groups[0].Follows);
		Assert.Equal("3 more follow from this", groups[0].MoreText);
		Assert.Equal(["computed.pull"], groups[1].More.Select(static more => more.Path));
		Assert.Equal("1 more follows from this", groups[1].MoreText);
		Assert.True(groups[2].More.IsEmpty);
	}

	[Fact]
	public void EveryProblem_IsInTheListOnce()
	{
		ImmutableArray<ProfileProblem> problems =
		[
			Problem("curve.unknown", "routes[0].modifier.curve", "There is no curve 'nowhere'."),
			Problem("layer.unknown", "routes[0].layer", "There is no mode 'gone'."),
			Problem("curve.unknown", "routes[1].modifier.curve", "There is no curve 'nowhere'."),
			Problem("layer.unknown", "layers[2].base", "There is no mode 'gone'."),
			Problem("layers.cycle", "layers[1]", "The parents of the mode 'a' lead back to it."),
		];
		var groups = ProblemGroups.Of(problems);
		Assert.Equal(3, groups.Length);
		Assert.Equal(problems.Length, groups.Sum(static group => 1 + group.More.Length));
		Assert.Equal(problems.ToHashSet(), groups.SelectMany(static group => group.More.Prepend(group.Head)).ToHashSet());
	}

	/// <summary>The checks themselves: a device that is gone is one line, whatever uses it.</summary>
	[Fact]
	public void ADeviceThatIsGone_IsOneLineForAllItsRoutes()
	{
		var routes = string.Join(", ", Enumerable.Range(0, 5).Select(static n => AxisRoute($"r{n}", target: new[] { "x", "y", "z", "rx", "ry" }[n]).Replace("\"device\": \"stick\"", "\"device\": \"pedals\"")));
		var problems = ProfileValidator.Validate(Load(Json(routes)));
		Assert.Equal(5, problems.Count(static problem => problem.Code == "device.unknown"));
		var group = Assert.Single(ProblemGroups.Of(problems), static group => group.Head.Code == "device.unknown");
		Assert.Equal(4, group.More.Length);
		Assert.False(group.Follows);
		Assert.Equal("4 more like this", group.MoreText);
	}
}
