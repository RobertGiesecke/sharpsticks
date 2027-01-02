using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Inputs that own code works out: making one, its name, what reads it, and why it can't be removed.</summary>
public sealed class ComputedInputsPageTests
{
	private const string Kinds =
		"""
		{ "type": "globals.buttonAxis", "category": "source", "output": "axis", "centered": true, "properties": [
		  { "name": "left", "value": "buttonSource", "required": true }, { "name": "right", "value": "buttonSource", "required": true }, { "name": "ramp", "value": "duration", "required": false, "default": 200, "min": 0 } ] },
		{ "type": "globals.pull", "category": "source", "output": "axis", "centered": false, "label": "Half pull", "properties": [{ "name": "stick", "value": "axisSource", "required": true }] },
		{ "type": "globals.bothPressed", "category": "source", "output": "button", "properties": [{ "name": "first", "value": "buttonSource", "required": true }, { "name": "second", "value": "buttonSource", "required": true }] }
		""";

	private static readonly ProfileDocument _Fresh = Change("Computed", $$"""
		"layers": [{ "id": "main" }], "layerControls": [], "routes": [ {{AxisRoute("plain", "left", "x", "x")}} ]
		""");

	private static readonly ProfileDocument _Ready = Change("Computed", """
		"layers": [{ "id": "main" }], "layerControls": [],
		"computed": {
		  "cs-1": { "name": "Rudder keys", "type": "globals.buttonAxis", "settings": { "left": { "kind": "button", "device": "left", "button": 5 }, "right": { "kind": "button", "device": "left", "button": 6 } } },
		  "cs-2": { "name": "Pull", "type": "globals.pull", "settings": { "stick": { "kind": "axis", "device": "left", "axis": "y" } } },
		  "cs-5": { "name": "Unused", "type": "globals.pull", "settings": { "stick": { "kind": "axis", "device": "pedals", "axis": "z" } } },
		  "cs-6": { "name": "Lost", "type": "other.gone", "settings": { "keep": 3 } }
		},
		"routes": [
		  { "kind": "axis", "id": "pull", "layer": "main", "source": { "kind": "computed", "source": "cs-2" }, "target": { "output": "vjoy", "axis": "y" } },
		  { "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "computed", "source": "cs-2" }, "zones": [{ "id": "z1", "min": 0.5, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }] },
		  { "kind": "axis", "id": "lost", "layer": "main", "source": { "kind": "computed", "source": "cs-6" }, "target": { "output": "vjoy", "axis": "z" } }
		]
		""");

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Kinds, profile).With(Connected));
		await page.UntilAsync(() => page.Has("main [data-route]"));
		return page;
	}

	private static async Task ShowInputsAsync(EditorPage page)
	{
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Computed]");
	}

	private static string ToFix(EditorPage page) => page.Has("#to-fix") ? page.Text("#to-fix") : "";
	private static string[] Offered(EditorPage page) => [..page.All("#pick-list .pick-row").Where(static row => !row.HasClass("used")).Select(static row => row.One(".nm").Text)];
	private static string[] Heads(EditorPage page) => [..page.All("#pick-list .pick-head").Select(static head => head.Text)];
	private static string Button(EditorPage page, string setting) => page.One($"[data-setting={setting}] .custom-pick button").Id!;
	private static ProfileDocument Stored(EditorPage page) => page.Host.Edited("computed");

	/// <summary>Makes one of two buttons.</summary>
	private static async Task MakeAsync(EditorPage page)
	{
		await ShowInputsAsync(page);
		await page.ClickAsync("#computed-add");
		await page.AnswerAsync("Button axis");
		await page.ClickAsync($"#{Button(page, "left")}");
		await page.AnswerAsync("Left trigger");
		await page.ClickAsync($"#{Button(page, "right")}");
		await page.AnswerAsync("Gimbal button");
	}

	[Fact]
	public async Task ANewOne_AsksForItsInputs_WhichAreRealOnes()
	{
		await using var page = await OpenAsync(_Fresh);
		await ShowInputsAsync(page);
		Assert.Equal("Computed", page.All("[data-device]").Last()["data-device"]);
		Assert.Equal("No computed input yet.", page.Text("#controls-empty"));

		await page.ClickAsync("#computed-add");
		Assert.Equal(["Both pressed", "Button axis", "Half pull"], Offered(page).Take(3));
		await page.AnswerAsync("Button axis");
		Assert.Equal("Button axis", page.One("#computed-name").Value);
		Assert.Contains("Not used in any mode.", page.Text("#computed-details"), StringComparison.Ordinal);
		await page.UntilAsync(() => ToFix(page) == "2 to fix");
		Assert.Equal(["This needs a value.", "This needs a value."], page.All("aside .custom-problem").Select(static problem => problem.Text));

		await page.ClickAsync($"#{Button(page, "left")}");
		Assert.DoesNotContain("Computed", Heads(page));
		await page.AnswerAsync("Left trigger");
		Assert.Equal("Left trigger", page.Text($"#{Button(page, "left")}"));
		await page.ClickAsync($"#{Button(page, "right")}");
		await page.AnswerAsync("Gimbal button");
		await page.UntilAsync(() => ToFix(page) == "");

		await page.ClickAsync("#computed-add");
		await page.AnswerAsync("Button axis");
		Assert.Equal("Button axis 2", page.One("#computed-name").Value);
	}

	[Fact]
	public async Task ItsName_CanBeTyped_AndIsThatOfItsTypeWithoutOne()
	{
		await using var page = await OpenAsync(_Fresh);
		await MakeAsync(page);
		var row = $"main [data-control={page.One("#computed-details")["data-control"]}]";

		await page.EnterAsync("#computed-name", "Rudder");
		Assert.Contains("Rudder", page.Text(row), StringComparison.Ordinal);
		await page.ClickAsync(row);
		await page.PressAsync("F2");
		await page.FillAsync("#control-name", "Yaw keys");
		await page.PressAsync("Enter");
		Assert.Equal("Yaw keys", page.One("#computed-name").Value);
		await page.EnterAsync("#computed-name", "");
		Assert.Equal("Button axis", page.One("#computed-name").Value);
	}

	[Fact]
	public async Task ARoute_CanReadIt_WithoutARangeOfItsOwn()
	{
		await using var page = await OpenAsync(_Fresh);
		await MakeAsync(page);
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=plain]");

		await page.ClickAsync("#origin-in");
		Assert.Contains("Computed", Heads(page));
		var offered = Offered(page);
		Assert.True(Array.IndexOf(offered, "Button axis") < Array.IndexOf(offered, "New computed input…"));
		Assert.Contains("New custom source…", offered);
		await page.AnswerAsync("Button axis");
		Assert.Equal("Button axis", page.One("#nmIn").Value);
		Assert.False(page.Has("#p-range"));
		Assert.All(["#p-scale", "#p-offset"], field => Assert.True(page.Has(field)));

		await page.EnterAsync("#p-deadzone", "0.1");
		await page.ClickAsync("#p-invert");
		await page.UntilAsync(() => Stored(page) is { Computed.Count: 1, Routes: [AxisRouteDto { Source: ComputedAxisSourceDto { Invert: true, Deadzone: 0.1 } }] });
	}

	[Fact]
	public async Task ANewOne_CanBeMadeInThePicker_NamedByWhatWasTyped()
	{
		await using var page = await OpenAsync(_Fresh);
		await page.ClickAsync("#route-add");
		await page.FillAsync("#picker-text", "Both");
		await page.ClickAsync(page.All(".pick-row").Single(static row => row.Text.Contains("New computed input “Both”", StringComparison.Ordinal)));
		Assert.Equal(["Both pressed", "Button axis", "Half pull"], Offered(page).Take(3));
		await page.AnswerAsync("Both pressed", "Fire");

		Assert.Equal("Both", page.One("#nmIn").Value);
		await page.UntilAsync(() => page.Has("main [data-route].on .rt-note.bad"));
		await page.ClickAsync("#to-fix");
		await page.ClickAsync(".row.problem");
		Assert.StartsWith("custom-computed-", page.FocusedId, StringComparison.Ordinal);
		await page.ClickAsync("#undo");
		Assert.True(page.One("#undo").IsDisabled);

		// An axis needs an axis.
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=plain]");
		await page.ClickAsync("#origin-in");
		await page.ClickAsync(page.All(".pick-row").Single(static row => row.Text.StartsWith("New computed input", StringComparison.Ordinal)));
		Assert.Contains("Half pull", Offered(page));
		Assert.DoesNotContain("Both pressed", Offered(page));
	}

	/// <summary>A lever needs a position, which a computed axis has.</summary>
	[Fact]
	public async Task ABlend_CanHaveOneAsItsLever()
	{
		await using var page = await OpenAsync(_Ready);
		await page.ClickAsync("main [data-route=pull]");

		await page.ClickAsync("#add-blend");
		Assert.Contains("Computed", Heads(page));
		await page.AnswerAsync("Rudder keys", "New curve");

		await page.UntilAsync(() => Stored(page).Routes!.Value.OfType<AxisRouteDto>().Single(static route => route.Id == "pull").Modifier
			is BlendedCurveDto { Factors: [AxisValueDto { Source: ComputedAxisSourceDto { Source: "cs-1" } }] });
	}

	[Fact]
	public async Task TheSearch_FindsIt_AndOneThatNothingReadsHasNoValue()
	{
		await using var page = await OpenAsync(_Ready);
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("Unused");
		await page.PressAsync("Enter");

		Assert.True(page.Has("main [data-control=CS-5].on"));
		Assert.True(page.Has("#computed-details"));
		Assert.False(page.Has("#computed-now"));
	}

	/// <summary>Nothing is written before the last question.</summary>
	[Fact]
	public async Task NewOwnCode_AsksForItsPlaceFirst()
	{
		await using var page = await OpenAsync(_Fresh);
		await page.ClickAsync("main [data-route=plain]");
		await page.ClickAsync("#origin-in");

		await page.ClickAsync(page.All(".pick-row").Single(static row => row.Text.StartsWith("New custom source…", StringComparison.Ordinal)));

		await page.UntilAsync(() => page.Has("#picker") && Offered(page) is ["Create YourName.SharpSticks.Computed"]);
		Assert.Equal("YourName.SharpSticks.Computed", page.One("#picker-text").Value);
	}

	[Fact]
	public async Task OneThatIsUsed_CanNotBeRemoved_AndSaysByWhat()
	{
		await using var page = await OpenAsync(_Ready);
		await ShowInputsAsync(page);
		await page.ClickAsync("main [data-control=CS-2]");
		string[] uses = [..page.All("#computed-details [data-use]").Select(static use => use.Text)];
		Assert.Equal(2, uses.Length);

		await page.ClickAsync("#computed-remove");
		Assert.All(uses, use => Assert.Contains(use, page.Text("#computed-refused"), StringComparison.Ordinal));
		Assert.True(page.Has("main [data-control=CS-2]"));

		await page.ClickAsync("main [data-control=CS-5]");
		await page.ClickAsync("#computed-remove");
		Assert.False(page.Has("main [data-control=CS-5]"));
		Assert.False(page.Has("#computed-details"));
		await page.ClickAsync("#undo");
		Assert.True(page.Has("main [data-control=CS-5]"));
	}

	[Fact]
	public async Task WhatItReads_CountsAsUsed_AndItsDeviceStays()
	{
		await using var page = await OpenAsync(_Ready);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		await page.ClickAsync("[data-scope=Profile]");
		Assert.Contains("Rudder keys", page.Text("main [data-control='Button 5']"), StringComparison.Ordinal);
		Assert.True(page.Has("main [data-control='Button 6']"));

		await page.ClickAsync("#tab-devices");
		var pedals = page.One("#devices-list [data-device='device/pedals']");
		Assert.Contains("1 input used", pedals.Text, StringComparison.Ordinal);
		await page.ClickAsync(pedals);
		Assert.DoesNotContain(page.All("aside button"), static button => button.Text.StartsWith("Remove", StringComparison.Ordinal) && !button.IsDisabled);
	}

	/// <summary>One that has no center goes from 0 to 1.</summary>
	[Fact]
	public async Task ZonesOfOneWithoutACenter_GoFrom0To1()
	{
		await using var page = await OpenAsync(_Ready);

		await page.ClickAsync("main [data-route=zones]");

		string[] labels = [..page.All("#zone-strip text").Select(static label => label.Text)];
		Assert.Contains("0", labels);
		Assert.DoesNotContain("−1", labels);
	}

	[Fact]
	public async Task OneWhoseTypeIsGone_KeepsItsSettings_AndIsNotOffered()
	{
		await using var page = await OpenAsync(_Ready);
		await page.UntilAsync(() => ToFix(page) == "1 to fix");
		Assert.Contains("missing", page.Text("main [data-route=lost]"), StringComparison.Ordinal);

		await page.ClickAsync("#to-fix");
		await page.ClickAsync(".row.problem");
		Assert.True(page.Has("#computed-details"));
		Assert.Equal("This needs other.gone. Its settings are kept.", page.Text("[data-needs='other.gone']"));
		await page.PressAsync("F2");
		await page.FillAsync("#control-name", "Lost keys");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Stored(page).Computed!["cs-6"] is { Name: "Lost keys", Settings: var kept } && kept.ToJsonString() == """{"keep":3}""");
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=pull]");
		await page.ClickAsync("#origin-in");
		Assert.DoesNotContain("Lost keys", Offered(page));
		await page.PressAsync("Escape");

		// While nobody knows the types it isn't a problem, and the app decides.
		page.Host.SetBuild("building");
		await page.UntilAsync(() => ToFix(page) == "");
		page.Host.SetBuild("failed");
		await page.UntilAsync(() => page.Has("#custom-state") && !page.Text("#custom-state").StartsWith("Building", StringComparison.Ordinal));
		Assert.DoesNotContain("to fix", ToFix(page), StringComparison.Ordinal);
		page.Host.SetBuild();
		await page.UntilAsync(() => ToFix(page) == "1 to fix");
	}
}