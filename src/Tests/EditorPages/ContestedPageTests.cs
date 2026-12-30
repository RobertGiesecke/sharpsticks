using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Another window changes the value that is being typed here: it is marked, and leaving the field makes a branch of it.</summary>
public sealed class ContestedPageTests
{
	private const string Kinds =
		"""
		{ "type": "globals.pull", "category": "source", "output": "axis", "centered": false, "properties": [{ "name": "limit", "value": "ratio", "required": false, "min": 0, "max": 1 }, { "name": "other", "value": "ratio", "required": false, "min": 0, "max": 1 }] },
		{ "type": "globals.soft", "category": "modifier", "properties": [{ "name": "limit", "value": "ratio", "required": false, "min": 0, "max": 1 }, { "name": "other", "value": "ratio", "required": false, "min": 0, "max": 1 }] },
		{ "type": "globals.fire", "category": "macroAction", "properties": [{ "name": "limit", "value": "ratio", "required": false, "min": 0, "max": 1 }, { "name": "other", "value": "ratio", "required": false, "min": 0, "max": 1 }] }
		""";

	private static readonly ProfileDocument _Profile = Change("Fields",
		$$"""
		"layers": [{ "id": "main" }], "layerControls": [], "curves": { "slow": { "kind": "curve", "name": "Slow", "exponent": 2, "max": 0.5 } },
		"computed": { "cs-1": { "name": "Pull", "type": "globals.pull", "settings": { "limit": 1 } } },
		"routes": [
		  { "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "z" }, "zones": [
		    { "id": "low", "min": -1, "max": 0, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }, { "id": "high", "min": 0.2, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } }] },
		  {{AxisRoute("shared", "right", "x", "z", more: """, "modifier": { "kind": "ref", "curve": "slow" }""")}},
		  { "kind": "macro", "id": "macro", "layer": "main", "source": { "kind": "button", "device": "left", "button": 5 }, "onPress": [{ "kind": "custom", "type": "globals.fire", "values": { "limit": 1 } }] },
		  {{AxisRoute("own", "left", "y", "y", more: """, "modifier": { "kind": "custom", "type": "globals.soft", "values": { "limit": 1 } }""")}},
		  { "kind": "axis", "id": "computed", "layer": "main", "source": { "kind": "computed", "source": "cs-1" }, "target": { "output": "vjoy", "axis": "rx" } },
		  {{AxisRoute("blend", "left", "x", "x", more: """, "modifier": { "kind": "blended", "normal": { "kind": "curve", "exponent": 2 }, "precision": { "kind": "curve", "max": 0.4 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }] }""")}}
		]
		""");

	/// <summary>The place, the field in it, and the one beside it.</summary>
	public static TheoryData<string, string, string> Fields { get; } = new()
	{
		{ "zones", "#zone-1-from", "#zone-1-to" },
		{ "blend", "#p-max", "#p-exponent" },
		{ "shared", "#p-max", "#p-exponent" },
		{ "macro", "#custom-routes-2--onPress-0--values-limit", "#custom-routes-2--onPress-0--values-other" },
		{ "own", "#custom-routes-3--modifier-values-limit", "#custom-routes-3--modifier-values-other" },
		{ "computed", "#custom-computed-cs-1-settings-limit", "#custom-computed-cs-1-settings-other" },
	};

	public static TheoryData<string, string, string> WithoutSteps { get; } = [..Fields.Where(static row => row.Data.Item1 != "macro")];

	private static async Task<TwoWindows> OpenAsync(string place, string field)
	{
		var windows = await TwoWindows.OpenAsync(new EditorHost(Kinds, _Profile).With(Connected));
		await windows.DoAsync(async page =>
		{
			if (place == "computed")
			{
				await page.ClickAsync("#tab-inputs");
				await page.ClickAsync("[data-device=Computed]");
				await page.ClickAsync("main [data-control=CS-1]");
			}
			else
			{
				await page.ClickAsync($"main [data-route={place}]");
				if (place == "macro")
				{
					await page.UntilAsync(() => page.Has("#macro-press-0-what"));
					await page.ClickAsync("#macro-press-0-what");
				}
			}

			await page.UntilAsync(() => page.Has(field));
		});

		return windows;
	}

	private static bool IsAlone(EditorPage page) => page.Text("#branch") == "Default";
	private static bool IsMarked(EditorPage page) => page.Has("#contested");

	[Theory]
	[MemberData(nameof(Fields))]
	public async Task TheSameField_IsMarked_AndLeavingItMakesABranch(string place, string field, string _)
	{
		await using var windows = await OpenAsync(place, field);
		var (here, there) = windows;

		await here.FocusAsync(field);
		await here.FillAsync(field, "0.7");
		await there.EnterAsync(field, "0.6");
		await windows.UntilAsync(() => IsMarked(here));
		Assert.Equal("0.7", here.One(field).Value);

		await here.AwayAsync();
		await here.PressAsync("Tab");
		await windows.UntilAsync(() => here.Has("#conflict-bar") && !IsMarked(here));
		Assert.Equal(("0.7", true, "0.6"), (here.One(field).Value, IsAlone(there), there.One(field).Value));
	}

	/// <summary>The steps of a macro are one value.</summary>
	[Fact]
	public async Task AnotherSettingOfAStep_IsMarkedToo()
	{
		const string field = "#custom-routes-2--onPress-0--values-limit";
		await using var windows = await OpenAsync("macro", field);
		var (here, there) = windows;

		await here.FocusAsync(field);
		await here.FillAsync(field, "0.7");
		await there.EnterAsync("#custom-routes-2--onPress-0--values-other", "0.9");

		await windows.UntilAsync(() => IsMarked(here));
	}

	[Theory]
	[MemberData(nameof(WithoutSteps))]
	public async Task TheFieldBesideIt_IsNot_AndBothEditsAreKept(string place, string field, string beside)
	{
		await using var windows = await OpenAsync(place, field);
		var (here, there) = windows;

		await here.FocusAsync(field);
		await here.FillAsync(field, "0.7");
		await there.EnterAsync(beside, "0.9");
		await windows.UntilAsync(() => here.One(beside).Value == "0.9");
		Assert.False(IsMarked(here));

		await here.PressAsync("Tab");
		await windows.UntilAsync(() => (there.One(field).Value, there.One(beside).Value) == ("0.7", "0.9"));
		Assert.Equal((true, "0.7", "0.9"), (IsAlone(here), here.One(field).Value, here.One(beside).Value));
	}
}