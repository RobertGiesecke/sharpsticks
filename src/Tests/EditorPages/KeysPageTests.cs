using System.Text.RegularExpressions;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Every shortcut of the page is in the tooltip of the control it stands for.</summary>
public sealed partial class KeysPageTests
{
	private const string Step = "Alt+Up, Alt+Down, Ctrl+D";

	// The file and the key in its code, where the control is, its selector, and what its tooltip says. A comma separates texts.
	private static readonly (string File, string Key, string At, string Selector, string Tip)[] _Keys =
	[
		("PlacesEditor.cs", "Insert", "route", "#route-add", "(Insert)"),
		("PlacesEditor.cs", "Insert", "states", "#state-add", "(Insert)"),
		("PlacesEditor.cs", "Ctrl+k", "route", "#search-open", "Ctrl+K"),
		("PlacesEditor.cs", "Shift", "route", "#search-open", "Shift twice"),
		("PlacesEditor.cs", "Alt+ArrowLeft", "route", "#back", "(Alt+Left"),
		("PlacesEditor.cs", "Alt+ArrowRight", "route", "#forward", "(Alt+Right"),
		("PlacesEditor.cs", "Alt+ArrowDown", "route", "#history-open", "(Alt+Down)"),
		("PlacesEditor.cs", "Ctrl+z", "route", "#undo", "(Ctrl+Z)"),
		("PlacesEditor.cs", "Ctrl+y", "route", "#redo", "(Ctrl+Y"),
		("PlacesEditor.cs", "Ctrl+Shift+z", "route", "#redo", "Ctrl+Shift+Z"),
		("RoutesPane.razor", "Delete", "route", "#delete-route", "(Delete)"),
		("RoutesPane.razor", "F2", "route", "aside [data-r=input]", "(F2)"),
		("ModePane.razor", "F2", "route", "#mode-name", "(F2)"),
		("ModePane.razor", "Alt+ArrowUp", "mode", ".mode-grip", Step),
		("ModePane.razor", "Alt+ArrowDown", "mode", ".mode-grip", Step),
		("ModePane.razor", "Ctrl+d", "mode", ".mode-grip", Step),
		("PickerMacro.razor", "Alt+ArrowUp", "macro", ".pick-grip", Step),
		("PickerMacro.razor", "Alt+ArrowDown", "macro", ".pick-grip", Step),
		("PickerMacro.razor", "Ctrl+d", "macro", ".pick-grip", Step),
		("DetailsSteps.razor", "Alt+ArrowUp", "modifiers", ".mod-grip", Step),
		("DetailsSteps.razor", "Alt+ArrowDown", "modifiers", ".mod-grip", Step),
		("DetailsSteps.razor", "Ctrl+d", "modifiers", ".mod-grip", Step),
		("ValueOutputDetails.razor", "Alt+ArrowUp", "light", ".mod-grip", Step),
		("ValueOutputDetails.razor", "Alt+ArrowDown", "light", ".mod-grip", Step),
		("ValueOutputDetails.razor", "Ctrl+d", "light", ".mod-grip", Step),
		("ExpressionEditor.razor", "Alt+ArrowUp", "expression", ".mod-grip", "Alt+Up"),
		("ExpressionEditor.razor", "Alt+ArrowDown", "expression", ".mod-grip", "Alt+Down"),
		("ExpressionEditor.razor", "Ctrl+d", "expression", ".mod-grip", "Ctrl+D"),
		("ExpressionEditor.razor", "Delete", "expression", ".mod-grip", "Delete removes"),
		("PointCurveEditor.razor", "Delete", "points", "[id^=points-remove]", "(Delete in the graph)"),
		("AxisZonesBar.razor", "Ctrl+a", "zones", "#zones-equal", "Ctrl+A"),
		("ControlsList.razor", "F2", "inputs", "aside input[data-action^='Rename input']", "(F2)"),
		("ControlsList.razor", "Alt+1", "inputs", "[data-scope]", "(Alt+1)"),
		("ControlsList.razor", "Shift+Alt+ArrowLeft", "inputs", "#frame main [draggable=true]", "Shift+Alt+Left"),
		("PlacesEditor.cs", "Insert", "shared", "#modifier-add", "(Insert)"),
		("ModifiersPane.razor", "F2", "shared", "#shared-name", "(F2)"),
		("ModifiersPane.razor", "Delete", "shared", "#modifier-remove", "(Delete)"),
		("ModifiersPane.razor", "Alt+1", "shared", "[data-scope]", "(Alt+1)"),
		("DevicesPane.razor", "F2", "devices", "aside input[data-action^='Rename']", "(F2)"),
		("ProfilePane.razor", "F2", "version", "#ver-name", "(F2)"),
		("ProfilePane.razor", "c", "version", "#ver-compare", "C switches"),
	];

	// Nothing on the page stands for these.
	private static readonly (string File, string Key)[] _Others =
	[
		// Leaving the page.
		("EditorDrafts.cs", "F5"), ("EditorDrafts.cs", "Ctrl+r"), ("EditorDrafts.cs", "Ctrl+w"), ("EditorDrafts.cs", "Ctrl+F4"),
		// Keeps the browser's own search away. The other one is only there with a long list.
		("SearchPopup.razor", "Ctrl+k"), ("PlacesEditor.cs", "Ctrl+f"),
		// Only while the zones of a picture are edited: its button says so, see APictureZone_SaysItsKey.
		("PicturesPane.razor", "Delete"),
	];

	public static TheoryData<string> Places => [.._Keys.Select(static key => key.At).Distinct()];

	private static async Task<EditorPage> OpenAsync(string at)
	{
		var page = await EditorPage.OpenAsync((at == "light" ? new EditorHost(ValueOutputPageTests.Kinds, ValueOutputPageTests.Gear()) : new EditorHost(at == "zones" ? AxisZonesPageTests.Route : at == "expression" ? Change("Expression", $$""" "computed": { {{ExpressionPageTests.Ready}} } """) : Flight)).With(Connected));
		switch (at)
		{
			case "expression":
				await page.ClickAsync("#tab-states");
				await page.ClickAsync(page.All("main .row.ctl").Single(static row => row["data-control"] == "READY"));
				break;
			case "light":
				await page.ClickAsync("#tab-outputs");
				await page.ClickAsync("[data-device=Extensions]");
				await page.ClickAsync("main .row.ctl");
				break;
			case "route":
				// So that there are places to go back and forward to.
				foreach (var place in (string[])["#tab-inputs", "#tab-routes", "main [data-route=fire]", "#tab-devices"])
				{
					await page.ClickAsync(place);
					await page.PassAsync(1500);
				}

				await page.PressAsync("Alt+ArrowLeft");
				break;
			case "macro":
				await page.ClickAsync("main [data-route=weapon-group]");
				break;
			case "modifiers":
				await page.ClickAsync("main [data-route=roll]");
				await page.ClickAsync("#add-step");
				await page.PressAsync("Enter");
				break;
			case "points":
				await page.ClickAsync("[data-mode=landing]");
				await page.ClickAsync("main [data-route=landing-yaw]");
				await page.ClickAsync("#use-points");
				break;
			case "shared":
				await page.ClickAsync("#tab-modifiers");
				await page.ClickAsync("main .row.mods");
				break;
			case "zones":
				await page.ClickAsync("[data-mode=gimbals]");
				await page.ClickAsync("main [data-route=zones]");
				break;
			case "mode":
				await page.ClickAsync("[data-mode=landing]");
				break;
			case "inputs":
				await page.ClickAsync("#tab-inputs");
				await page.ClickAsync("main .row.ctl");
				break;
			case "states":
				await page.ClickAsync("#tab-states");
				break;
			case "devices":
				await page.ClickAsync("#tab-devices");
				await page.ClickAsync("#devices-list [data-device='device/left']");
				break;
			case "version":
				await page.ClickAsync("#tab-profile");
				await page.ClickAsync("#pf-keep");
				await page.FillAsync("#pf-version-name", "Kept");
				await page.PressAsync("Enter");
				await page.UntilAsync(() => page.All(".pf-version").Any(static row => row.Text.Contains("Kept", StringComparison.Ordinal)));
				await page.ClickAsync(page.All(".pf-version").First(static row => row.Text.Contains("Kept", StringComparison.Ordinal)));
				await page.UntilAsync(() => page.Has("#ver-name"));
				break;
		}

		return page;
	}

	[Theory]
	[MemberData(nameof(Places))]
	public async Task TheTooltips_SayTheKeys(string at)
	{
		await using var page = await OpenAsync(at);

		foreach (var (file, key, _, selector, tip) in _Keys.Where(entry => entry.At == at))
		{
			var said = page.One(selector).Closest("[title]")?["title"];
			Assert.True(said is not null, $"{key} of {file}: {selector} has no tooltip.");
			Assert.All(tip.Split(", "), text => Assert.Contains(text, said, StringComparison.Ordinal));
		}
	}

	private static string Folder { get; } = Path.Combine(RepositoryFolder.Path, "src", "ProfileEditor");

	[Fact]
	public void EveryShortcutInTheCode_IsInTheListAbove()
	{
		var found = Directory.GetFiles(Folder, "*.*").Where(static file => Path.GetExtension(file) is ".razor" or ".cs" && Path.GetFileName(file) != "PageActions.cs")
			.SelectMany(static file => KeysIn(File.ReadAllText(file)).Select(key => (File: Path.GetFileName(file), Key: key))).ToHashSet();
		var known = _Keys.Select(static key => (key.File, key.Key)).Concat(_Others).ToHashSet();

		Assert.Empty(found.Except(known).Order());
		Assert.Empty(known.Except(found).Order());
	}

	[Fact]
	public void APictureZone_SaysItsKey() =>
		Assert.Matches("""id="zone-delete".*\(Delete\)""", File.ReadAllText(Path.Combine(Folder, "PicturesPane.razor")));

	/// <summary>The keys that aren't those of any list, such as the arrows and Enter.</summary>
	private static IEnumerable<string> KeysIn(string code)
	{
		// In a switch below one of these, the keys are with Alt or Ctrl.
		var held = string.Empty;
		foreach (var line in code.Split('\n').Select(static line => line.Trim()))
		{
			if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("@*", StringComparison.Ordinal))
			{
				continue;
			}

			held = line switch
			{
				"if (args is { AltKey: true, CtrlKey: false, ShiftKey: false })" => "Alt+",
				"switch (args.Key.ToLowerInvariant())" => "Ctrl+",
				_ when line.StartsWith("private ", StringComparison.Ordinal) || line.StartsWith("public ", StringComparison.Ordinal) => string.Empty,
				_ => held,
			};
			if (line.Contains("!args.AltKey || !args.ShiftKey", StringComparison.Ordinal))
			{
				yield return "Shift+Alt+ArrowLeft";
			}

			if (line.Contains("[>= '1' and <= '9'", StringComparison.Ordinal))
			{
				yield return "Alt+1";
			}

			if (!HasKey().IsMatch(line))
			{
				continue;
			}

			var isLeaving = line.Contains("IsLeaving(", StringComparison.Ordinal);
			var with = held + (line.Contains("AltKey: true", StringComparison.Ordinal) ? "Alt+" : string.Empty)
				+ (line.Contains("CtrlKey: true", StringComparison.Ordinal) || line.Contains("when args.CtrlKey", StringComparison.Ordinal) ? "Ctrl+" : string.Empty)
				+ (line.Contains("when args.ShiftKey", StringComparison.Ordinal) ? "Shift+" : string.Empty);
			foreach (var key in Quoted().Matches(line).Select(static match => match.Groups[1].Value))
			{
				if (OwnKey().IsMatch(key) || with.Contains("Alt+", StringComparison.Ordinal) && key.StartsWith("Arrow", StringComparison.Ordinal))
				{
					yield return (isLeaving && key != "F5" ? "Ctrl+" : with) + (key.Length == 1 ? key.ToLowerInvariant() : key);
				}
			}
		}
	}

	[GeneratedRegex("""case "|Key: "|\.Key (?:==|is) "|\.Key is not \("Arrow""")]
	private static partial Regex HasKey();

	[GeneratedRegex("\"([^\"]+)\"")]
	private static partial Regex Quoted();

	[GeneratedRegex(@"^(F\d+|Insert|Delete|Shift|[A-Za-z])$")]
	private static partial Regex OwnKey();

	[Theory]
	[InlineData("routes")]
	[InlineData("inputs")]
	[InlineData("outputs")]
	[InlineData("modifiers")]
	[InlineData("devices")]
	[InlineData("profile")]
	public async Task TheSearch_FindsTheseActionsOnEveryTab(string tab)
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));
		foreach (var action in (string[])["Listen for input", "Edit zones", "Save a version"])
		{
			await page.ClickAsync($"#tab-{tab}");
			await page.PressAsync("Ctrl+k");
			await page.TypeAsync(action.ToLowerInvariant());

			Assert.Contains(page.All("#search-list .row"), row => row.Text.Contains(action, StringComparison.OrdinalIgnoreCase));
			await page.PressAsync("Escape");
		}
	}
}
