using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A new modifier or input of the user's own: where it goes, its name and the program that opens it. And the way from an error to its line.</summary>
public sealed class NewClassPageTests
{
	private const string Two = """ "programs": [{ "id": "one", "name": "Program One" }, { "id": "two", "name": "Program Two" }] """;
	private const string File = "globals.extensions/Extensions/MouseAssist.cs";

	/// <param name="more">What else the app knows of extensions.</param>
	private static async Task<(EditorPage Page, List<JsonNode> Requests)> OpenAsync(string more = Two)
	{
		var requests = new List<JsonNode>();
		var host = new EditorHost(string.Empty, more, [Change("New one")]);
		host.Instead = (request, ask) =>
		{
			if (request["type"]!.GetValue<string>() is "extensions.create" or "extensions.addClass" or "custom.open")
			{
				requests.Add(request.DeepClone());
			}

			return ask();
		};
		var page = await EditorPage.OpenAsync(host.With(Connected));
		await page.ClickAsync("main [data-route=seesaw]");
		return (page, requests);
	}

	private static string[] Names(EditorPage page) => [..page.All("#pick-list .pick-row").Select(static row => row.One(".nm").Text)];
	private static string? Property(JsonNode request, string name) => request[name]?.GetValue<string>();

	private static async Task AsksAsync(EditorPage page, string title) => await page.UntilAsync(() => page.Has("#picker-text") && page.One("#picker-text")["placeholder"] == title, title);

	/// <summary>The app says a moment later whether a class can have this name.</summary>
	private static async Task NameAsync(EditorPage page, string name, Func<bool> isAnswered)
	{
		await page.FillAsync("#picker-text", name);
		await page.UntilAsync(isAnswered);
	}

	[Fact]
	public async Task InANewExtension_ItsIdAndProfilesComeFirst_ThenTheName_ThenTheProgram()
	{
		var (page, requests) = await OpenAsync();
		await using var closes = page;

		await page.ChooseAsync("#curve-select", "New custom modifier…");
		await page.UntilAsync(() => page.Has("#picker-text"));
		Assert.Contains(".SharpSticks.", page.One("#picker-text").Value, StringComparison.Ordinal);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Names(page) is ["Only New one", "All profiles", "Cancel"]);
		await page.PressAsync("Enter");
		await AsksAsync(page, "Name of the new modifier");
		Assert.Contains("example", page.Text("#picker-note"), StringComparison.Ordinal);

		// "Delay" is a class of the package that such code builds on.
		await NameAsync(page, "Delay", () => page.Has("#picker-none") && page.Text("#picker-none").Contains("already", StringComparison.Ordinal));
		Assert.Empty(Names(page));
		await NameAsync(page, "4 ways", () => page.Has("#picker-none") && page.Text("#picker-none").Contains("starts with a letter", StringComparison.Ordinal));
		await NameAsync(page, "Soft centre", () => Names(page) is ["Create Soft centre"]);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Names(page) is ["Program One", "Program Two", "Don’t open it now"]);
		Assert.Empty(requests);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => requests.Count == 1 && page.Has(".toast"));
		Assert.Equal(("extensions.create", "modifier", "Soft centre", "one", "profile"),
			(Property(requests[0], "type"), Property(requests[0], "kind"), Property(requests[0], "class"), Property(requests[0], "with"), Property(requests[0], "scope")));
		Assert.Contains("opens in Program One, with Soft centre", page.Text(".toast"), StringComparison.Ordinal);
		var id = Property(requests[0], "package")!;

		// The next one goes into the same code, if the user wants it there.
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=seesaw]");
		await page.UntilAsync(() => page.One("#curve-select").All("option").Any(static option => option.Text == "New custom modifier…"));
		await page.ChooseAsync("#curve-select", "New custom modifier…");
		await page.UntilAsync(() => page.Has("#picker-text"));
		Assert.Equal([id, "New extension…"], Names(page));
		await page.PressAsync("Enter");
		await AsksAsync(page, "Name of the new modifier");
		// Enter waits for the answer of the app.
		await page.FillAsync("#picker-text", "Slow lane");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Names(page) is ["Program One", ..]);
		await page.ClickAsync(page.All("#pick-list .pick-row").Last());
		await page.UntilAsync(() => requests.Count == 2);
		Assert.Equal(("extensions.addClass", id, "modifier", "Slow lane", null),
			(Property(requests[1], "type"), Property(requests[1], "package"), Property(requests[1], "kind"), Property(requests[1], "class"), Property(requests[1], "with")));
	}

	[Fact]
	public async Task ASource_IsAnAxisOrAButton()
	{
		var (page, requests) = await OpenAsync();
		await using var closes = page;

		await page.ClickAsync("#origin-in");
		await page.ClickAsync(page.All(".pick-row").First(static row => row.Text.Contains("New custom source", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.One("#picker-text").Value.Contains(".SharpSticks.", StringComparison.Ordinal));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Names(page) is [_, "All profiles", "Cancel"]);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.One("#picker-text")["placeholder"]!.StartsWith("Name of the new", StringComparison.Ordinal));
		await NameAsync(page, "Rudder", () => Names(page) is ["Create the axis Rudder", "Create the button Rudder"]);
		await page.PressAsync("ArrowDown", "Enter");
		await page.UntilAsync(() => Names(page) is ["Program One", ..]);
		await page.PressAsync("ArrowDown", "Enter");

		await page.UntilAsync(() => requests.Count == 1);
		Assert.Equal(("buttonSource", "Rudder", "two"), (Property(requests[0], "kind"), Property(requests[0], "class"), Property(requests[0], "with")));
	}

	/// <summary>A program that can't be told the line gets the file, and the place is on the clipboard.</summary>
	[Theory]
	[InlineData("default", "Default program", true)]
	[InlineData("rider", "Rider", false)]
	public async Task AnError_OpensInTheProgram(string program, string name, bool isCopied)
	{
		var (page, requests) = await OpenAsync($$""" "sources": [{ "package": "Globals.Extensions", "version": "1.0.0", "folder": "C:/made up/globals.extensions", "agreed": true }], "programs": [{ "id": "{{program}}", "name": "{{name}}" }] """);
		await using var closes = page;
		page.Host.SetBuild("failed", $$"""{ "file": "{{File}}", "line": 12, "code": "CS0103", "message": "The name 'x' does not exist" }""");
		await page.UntilAsync(() => page.Has("#custom-state"));
		await page.ClickAsync("#custom-state");

		Assert.Equal($"Open in {name}", page.Text(".custom-open"));
		await page.ClickAsync(".custom-open");

		await page.UntilAsync(() => page.Has(".toast"));
		Assert.Equal((File, 12, program), (Property(requests[0], "file"), requests[0]["line"]!.GetValue<int>(), Property(requests[0], "with")));
		Assert.Equal(isCopied ? $"{File}:12" : null, page.Clipboard);
		Assert.Contains((isCopied ? "Path and line copied. " : string.Empty) + $"{File} opens in {name}.", page.Text(".toast"), StringComparison.Ordinal);
	}
}
