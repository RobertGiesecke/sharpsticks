using System.Text.RegularExpressions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The search has everything that can be done on the page, and does the same as the control for it.</summary>
public abstract partial class SearchActionsPageTestBase
{
	private const string Anything = "button, a[href], input, select, textarea";
	private const string UndoneNotice = ".toast[data-about=undone]";

	/// <summary>What a control is called in the search, and the choice if it is a select.</summary>
	private sealed record Named(string Title, string About, PageElement Control, string? Choice = null);

	private static ProfileDocument Blended { get; } = Change("Blended",
		"""
		"curves": {
		  "stick": { "kind": "blended", "name": "Lever blend", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1" } }] },
		  "precision": { "kind": "curve", "name": "Precision", "exponent": 2.6, "max": 0.5 }
		}
		""");

	private protected static Task<EditorPage> OpenAsync(string place) => EditorPage.OpenAsync(new EditorHost(Blended).With(Connected), $"profile=blended&{place}");

	// They leave the profile, need more than the page, or write into the library of devices, which Undo does not take back.
	[GeneratedRegex("^(Go back|Go forward|Start |Stop |Import|Export|Listen|Open the menu)|theme|history|library")]
	private static partial Regex Leaves();

	/// <summary>The names by the rules that <see cref="PageActions"/> describes, read in another way.</summary>
	private static IEnumerable<Named> Controls(EditorPage page, string within)
	{
		foreach (var control in page.One(within).All(Anything))
		{
			if (control.Closest("main .row, .mode-row, [role=dialog]") is not null || control["data-action"] == "" || control["type"] is "file" or "hidden" || control.Has("hidden"))
			{
				continue;
			}

			var (own, about) = (control["data-action"], control.Closest("[data-about]")?["data-about"] ?? "");
			var label = control["aria-label"] ?? (control.Closest("label") is { } around ? (around.Find("span") ?? around).RawText.Trim() : control["title"] ?? "field");
			switch (control.Tag)
			{
				case "a":
					yield return new(own ?? $"Go to {control.Text}", about, control);
					break;
				case "button":
					yield return new(own ?? control["aria-label"] ?? control.RawText.Trim(), about, control);
					break;
				case "select":
					var options = control.All("option").ToArray();
					var others = options.Where(option => option.Value != control.Value && !option.IsDisabled).ToArray();
					if (control.IsDisabled || options.Length > 7 || others.Length is 0 or > 6)
					{
						yield return new($"Choose {Lower(own ?? label)}…", about, control);
						break;
					}

					foreach (var option in others)
					{
						yield return new(option["data-action"] ?? $"Set {Lower(own ?? label)} to {option.Text}", about, control, option.Text);
					}

					break;
				default:
					yield return new(own ?? (control["type"] == "checkbox" ? $"Turn {(control.IsChecked ? "off" : "on")} {Lower(label)}" : $"Edit {Lower(label)}"), about, control);
					break;
			}
		}

		static string Lower(string text) => text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1]) ? char.ToLowerInvariant(text[0]) + text[1..] : text;
	}

	private protected static async Task<IReadOnlyList<PageElement>> SearchAsync(EditorPage page)
	{
		await page.PressAsync("Ctrl+k");
		await page.ClickAsync("[data-group=Actions]");
		return page.All("#search-list .row");
	}

	private protected static string TitleOf(PageElement row) => row.Children.First().RawText;

	private static string DetailOf(PageElement row)
	{
		var detail = row.Children.ElementAt(1);
		return detail.RawText[..^(detail.Find(".search-keys")?.RawText.Length ?? 0)].Trim();
	}

	/// <summary>What the page shows, and where the focus is.</summary>
	private static string[] Shown(EditorPage page) =>
	[
		..((string[])["#frame aside", "#frame main", "#frame nav", "#frame > header"]).Select(part => page.All(part).FirstOrDefault()?.Text ?? ""),
		string.Join('~', page.All("#frame input, #frame select").Select(static field => field["type"] == "checkbox" ? $"{field.IsChecked}" : field.Value)),
		$"{page.All("#picker").FirstOrDefault()?["aria-label"]} {page.All("#pick-list .pick-row").Count}",
		$"{page.All("[role=dialog], #menu").Count} windows",
		$"focus {page.FocusedId}",
	];

	private static async Task ResetAsync(EditorPage page, string place, int time)
	{
		while (!page.One("#undo").IsDisabled)
		{
			await page.ClickAsync("#undo");
		}

		await page.FollowAsync($"profile=blended&{place}&n={time}");
		if (page.Has(UndoneNotice))
		{
			await page.ClickAsync($"{UndoneNotice} [aria-label=Dismiss]");
		}

		// They stay as they were left, whatever is selected.
		foreach (var left in (string[])["#tab-normal:not(.on)", "#pic-hide[aria-expanded=false]", "#pf-versions-hide[aria-expanded=false]", "#pic-edit[aria-pressed=true]"])
		{
			if (page.Has(left))
			{
				await page.ClickAsync(left);
			}
		}

		if (page.Has("#modes-open"))
		{
			await page.ClickAsync("#modes-open");
			await page.ClickAsync("#modes-list [data-do=modes-show]");
		}

		await AwayAsync(page);
	}

	/// <summary>Moves the pointer to where nothing is. Off the page would save the profile each time, which is not what this is about.</summary>
	private static Task AwayAsync(EditorPage page) => page.HoverAsync("#frame");

	/// <summary>So many pairs of pages share the controls, each with its own profile.</summary>
	private const int Pairs = 3;

	/// <param name="place">What the address says.</param>
	/// <param name="within">The part of the page whose controls are tried.</param>
	protected static async Task EveryControlIsAnActionAsync(string place, string within)
	{
		var all = await Task.WhenAll(Enumerable.Range(0, Pairs).Select(pair => Task.Run(() => TryAsync(place, within, pair))));

		var different = all.SelectMany(static one => one.Different).ToArray();
		Assert.True(different.Length == 0, string.Join('\n', different));
		var ran = all.Sum(static one => one.Ran);
		Assert.True(ran > 1, $"{ran} actions");
	}

	/// <param name="pair">Which one it is. It tries every third control, or as many as there are <see cref="Pairs"/>.</param>
	private static async Task<(List<string> Different, int Ran)> TryAsync(string place, string within, int pair)
	{
		await using var byControl = await OpenAsync(place);
		await using var bySearch = await OpenAsync(place);
		var controls = Controls(byControl, within).ToArray();
		var rows = await SearchAsync(bySearch);

		var found = rows.Select(TitleOf).ToHashSet();
		Assert.Superset(controls.Select(static control => control.Title).ToHashSet(), found);
		Assert.Empty(rows.Where(static row => row.HasClass("search-off") && DetailOf(row).Length == 0).Select(TitleOf));

		var start = Shown(byControl)[..^1];
		var time = 0;
		var ran = 0;
		var different = new List<string>();
		foreach (var (title, about, _, _) in controls.Where(static control => !control.Control.IsDisabled && !Leaves().IsMatch(control.Title))
			         .DistinctBy(static control => (control.Title, control.About)).Where((_, number) => number % Pairs == pair))
		{
			time++;
			await Task.WhenAll(Task.Run(() => BackAsync(byControl)), Task.Run(() => BackAsync(bySearch)));
			if (Controls(byControl, within).FirstOrDefault(control => control.Title == title && control.About == about) is not { } now)
			{
				different.Add($"{title}: gone");
				continue;
			}

			var isOffered = Task.Run(async () =>
			{
				var row = (await SearchAsync(bySearch)).FirstOrDefault(row => TitleOf(row) == title && (now.Control.Tag == "a" || DetailOf(row) == about));
				await (row is null ? Task.CompletedTask : bySearch.ClickAsync(row));
				await AwayAsync(bySearch);
				return row is not null;
			});
			await (now switch
			{
				{ Choice: { } choice } => byControl.ChooseAsync(now.Control, choice),
				{ Control.Tag: "select" or "input" } when now.Control["type"] != "checkbox" => byControl.FocusAsync(now.Control),
				_ => byControl.ClickAsync(now.Control),
			});
			await AwayAsync(byControl);
			if (!await isOffered)
			{
				different.Add($"{title} | {about}: not offered");
				continue;
			}

			ran++;
			different.AddRange(Shown(byControl).Zip(Shown(bySearch)).Where(static pair => pair.First != pair.Second).Take(1).Select(pair => $"{title} | {about}: {pair.First} <> {pair.Second}"));
		}

		return (different, ran);

		async Task BackAsync(EditorPage page)
		{
			await page.PressAsync("Escape", "Escape");
			if (!Shown(page)[..^1].SequenceEqual(start))
			{
				await ResetAsync(page, place, time);
			}
		}
	}
}
