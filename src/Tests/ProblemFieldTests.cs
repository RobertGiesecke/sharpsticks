using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The field that a problem leads to, and that is red while it has the problem.</summary>
public sealed class ProblemFieldTests
{
	private const string Blend =
		""", "modifier": { "kind": "blended", "normal": { "kind": "curve", "exponent": 2 }, "precision": { "kind": "curve" }, "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ] }""";

	// A tap is three actions in the file and one step on the page.
	private const string Tap = """{ "kind": "press", "output": "vjoy", "button": 4 }, { "kind": "wait", "durationMs": 25 }, { "kind": "release", "output": "vjoy", "button": 4 }""";

	private const string Macro =
		$$"""{ "kind": "macro", "id": "burst", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 }, "onPress": [ {{Tap}}, { "kind": "press", "output": "vjoy", "button": 99 } ], "onRelease": [] }""";

	private const string Landing =
		$$"""{ "id": "landing", "name": "Landing", "onActivated": [ {{Tap}}, { "kind": "press", "output": "vjoy", "button": 99 } ], "onDeactivated": [] }, { "id": "lost", "name": "Lost", "base": "gone" }""";

	private static Workspace Work() => new("test", 1, ProfileJson.Parse(Json(string.Join(", ", AxisRoute("roll", extra: Blend), Macro), Landing,
		"""{ "kind": "hold", "id": "hold", "layer": "landing", "source": { "kind": "button", "device": "stick", "button": 5 } }""",
		""" "slow": { "kind": "curve", "name": "Slow", "max": 0.3 } """).Replace("\"curves\": {", """
		"computed": { "boost": { "name": "Boost", "type": "buttonState", "settings": { "button": { "kind": "button", "device": "stick", "button": 3 }, "how": "toggle" } } }, "curves": {
		""")));

	private static ProfileProblem At(string path) => new() { Severity = ProblemSeverity.Error, Code = "test", Path = path, Message = "" };

	private static ProblemFields Fields(Workspace work, string? device = null, bool showsPrecision = false) => new(() => work, _ => device, _ => showsPrecision);

	[Theory]
	[InlineData("routes[0].source.axis", "origin-in")]
	[InlineData("routes[0].source.deadzone", "p-deadzone")]
	[InlineData("routes[0].target.button", "origin-out")]
	[InlineData("routes[0].fine.axis", "origin-out2")]
	[InlineData("routes[0].scale", "p-scale")]
	[InlineData("routes[0].modifier", "curve-select")]
	[InlineData("routes[0].modifier.curve", "curve-select")]
	[InlineData("routes[0].modifier.linearShare", "p-linear")]
	[InlineData("routes[0].modifier.normal.max", "p-max")]
	[InlineData("routes[0].modifier.precision.curve", "side-select")]
	[InlineData("routes[0].modifier.factors[0].source.axis", "blend-lever")]
	[InlineData("routes[0].zones[1]", "zone-1-to")]
	[InlineData("routes[0].zones[1].target.button", "zone-1-output")]
	[InlineData("routes[1].onPress[3].button", "macro-press-1-what")]
	[InlineData("routes[0].replaces[0]", null)]
	[InlineData("routes[0]", null)]
	[InlineData("layers[2].base", "mode-parent")]
	[InlineData("startsIn.layer", "pf-starts-in")]
	[InlineData("pausedWhile.source.button", "pf-paused-while")]
	[InlineData("layers[1].onActivated[1].durationMs", "mode-enter-0-what")]
	[InlineData("layers[1].onActivated[3].button", "mode-enter-1-what")]
	[InlineData("layers[1].onDeactivated[0].button", "mode-leave-0-what")]
	[InlineData("layers[1].blocks[0].route", null)]
	[InlineData("layerControls[0].source.button", "mode-button-0")]
	[InlineData("layerControls[0].layer", null)]
	[InlineData("computed.boost.settings.button.device", "state-input")]
	[InlineData("computed.boost.settings.how", "custom-computed-boost-settings-how")]
	[InlineData("layerControls[0].source.how", "mode-when-0")]
	[InlineData("devices.stick", "device-assign")]
	[InlineData("devices.stick.axes.Slider1.neutral.value", "rest-stick-slider1")]
	[InlineData("devices.stick.groups.hat2.parts.up.button", "group-hat2")]
	[InlineData("outputs.vjoy.deviceId", "device-assign")]
	[InlineData("outputs.vjoy.buttonCount", "device-buttons")]
	[InlineData("activation.programs[1]", "pf-program-1")]
	[InlineData("routes[9].scale", null)]
	[InlineData("", null)]
	public void AProblemHasItsField(string path, string? field)
	{
		Assert.Equal(field, ProblemField.Of(Work().Document, At(path), "landing"));
	}

	/// <summary>Of what goes back and what pauses the profile. The lists of their ways to press are fields of their own.</summary>
	[Theory]
	[InlineData("layerControls[1].source.button", LayerDto.MainId, "mode-back-0")]
	[InlineData("layerControls[1].source.button", "landing", null)]
	[InlineData("layerControls[2].source.how", LayerDto.MainId, "mode-back-when-1")]
	[InlineData("layerControls[2].source.source.button", LayerDto.MainId, "mode-back-1")]
	[InlineData("layerControls[3].source.parts[0].how", LayerDto.MainId, "mode-back-2")]
	[InlineData("pausedWhile.how", "landing", "pf-paused-when")]
	[InlineData("pausedWhile.source.button", "landing", "pf-paused-while")]
	public void WhatCountsInEveryMode_HasItsField(string path, string mode, string? field)
	{
		static string Press(int button) => $$"""{ "kind": "press", "how": "pressedTwice", "source": { "kind": "button", "device": "stick", "button": {{button}} } }""";
		static string Back(string id, string source) => $$"""{ "kind": "previous", "id": "{{id}}", "source": {{source}} }""";
		var document = ProfileJson.Parse(Json(string.Empty, Landing, string.Join(", ",
			"""{ "kind": "hold", "id": "hold", "layer": "landing", "source": { "kind": "button", "device": "stick", "button": 5 } }""",
			Back("a", """{ "kind": "button", "device": "stick", "button": 1 }"""), Back("b", Press(2)),
			Back("c", $$"""{ "kind": "group", "of": "all", "parts": [{{Press(3)}}, { "kind": "button", "device": "stick", "button": 4 }] }""")))
			.Replace("\"curves\": {", $"\"pausedWhile\": {Press(6)}, \"curves\": {{", StringComparison.Ordinal));
		Assert.Equal(field, ProblemField.Of(document, At(path), mode));
	}

	[Fact]
	public void OnlyTheModeThatIsShownHasRedFields()
	{
		var work = Work();
		var fields = Fields(work);
		Assert.Null(fields.Invalid("mode-enter-1-what"));

		work.SelectLayer("landing");
		Assert.Equal("true", fields.Invalid("mode-enter-1-what"));
		Assert.Null(fields.Invalid("mode-enter-0-what"));
		Assert.Null(fields.Invalid("mode-parent"));

		work.SelectLayer("lost");
		Assert.Equal("true", fields.Invalid("mode-parent"));
		Assert.Null(fields.Invalid("mode-enter-1-what"));
	}

	[Fact]
	public void AFieldIsRedUntilItsProblemIsFixed()
	{
		var work = Work();
		work.SelectLayer("lost");
		var fields = Fields(work);
		Assert.Equal("true", fields.Invalid("mode-parent"));

		work.Edit(document => ModeEdits.SetParent(document, "lost", LayerDto.MainId));
		Assert.Null(fields.Invalid("mode-parent"));

		work.Undo();
		work.SelectLayer("lost");
		Assert.Equal("true", fields.Invalid("mode-parent"));
	}

	[Fact]
	public void OnlyTheSideOfABlendThatIsShownIsRed()
	{
		var work = Work();
		work.Edit(static document => document with
		{
			Routes = [..document.Routes!.Value.Select(static route => route is AxisRouteDto { Modifier: BlendedCurveDto blend } axis
				? axis with { Modifier = blend with { Precision = new CurveDto { LinearShare = 3.0 } } } : route)],
		});
		work.SelectRoute("roll");
		Assert.Null(Fields(work).Invalid("p-linear"));
		Assert.Equal("true", Fields(work, showsPrecision: true).Invalid("p-linear"));
	}

	[Fact]
	public void AMessageSaidTwiceIsTwoNotices()
	{
		var work = Work();
		work.Say("Copied.");
		var first = work.Notice;
		work.Say("Copied.");
		Assert.NotSame(first, work.Notice);
		Assert.Equal(NoticeKind.Done, work.Notice!.Kind);

		work.Say("No.", NoticeKind.Bad);
		Assert.Equal(NoticeKind.Bad, work.Notice!.Kind);
		work.Edit(static document => document with { Name = "Other" });
		Assert.Null(work.Notice);
	}
}