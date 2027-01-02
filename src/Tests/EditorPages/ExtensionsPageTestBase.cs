using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A profile with extensions, and others that can be added. Nothing is built, and nothing leaves the PC.</summary>
public abstract class ExtensionsPageTestBase
{
	private static readonly string _Extensions =
		$$"""
		"sources": [{ "package": "Mine.Extensions" }],
		"packages": [
			{ "package": "Mine.Extensions", "version": "1.0.0-debug.3" }, { "package": "Other.Tools", "version": "3.0.0", "agreed": true },
			{ "package": "Old.Script", "version": "1.0.3", "agreed": true, "script": "{{PcPath.Of("""C:\\Scripts\\old.cs""")}}", "scriptState": "changed" },
			{ "package": "Gone.Script", "version": "1.0.1", "agreed": true, "script": "{{PcPath.Of("""C:\\Scripts\\gone.cs""")}}", "scriptState": "missing" }
		],
		"online": [
			{ "package": "Contoso.Levers", "versions": ["3.1.0"], "by": "contoso", "about": "Levers that remember." },
			{ "package": "SharpSticks.Ours", "versions": ["1.0.0"], "owners": ["RobertGiesecke", "SharpSticks"] }, { "package": "SharpSticks.Theirs", "versions": ["1.0.0"], "owners": ["acme"] },
			{ "package": "Plain.Library", "versions": ["9.0.0"], "by": "someone", "about": "Has no tag.", "tagged": false }
		]
		""";

	private protected readonly List<JsonNode> _Requests = [];

	private protected async Task<EditorPage> OpenAsync()
	{
		var profile = Change("Adding", """ "packages": [{ "id": "Mine.Extensions", "version": "1.0.0-debug.3", "follow": true }, { "id": "Old.Script", "version": "1.0.3" }, { "id": "Gone.Script", "version": "1.0.1" }] """);
		var host = new EditorHost(string.Empty, _Extensions, [profile]);
		host.Instead = (request, ask) =>
		{
			if (request["type"]!.GetValue<string>().StartsWith("extensions.", StringComparison.Ordinal))
			{
				_Requests.Add(request.DeepClone());
			}

			return ask();
		};
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has("[data-extension='Mine.Extensions']"));
		return page;
	}

	private protected JsonNode[] Requests(string type) => [.._Requests.Where(request => request["type"]!.GetValue<string>() == type)];
	private protected static string[] Names(EditorPage page) => [..page.All("#pick-list .pick-row").Select(static row => row.One(".nm").Text)];
	private protected static string Row(EditorPage page, string id) => page.Has($"[data-extension='{id}']") ? page.Text($"[data-extension='{id}']") : string.Empty;

	private protected static string? Version(EditorPage page, string id) => page.Host.Edited("adding").Packages?.FirstOrDefault(package => package.Id == id)?.Version;

	private protected static async Task ShowAsync(EditorPage page, string typed)
	{
		await page.ClickAsync("#ext-add");
		await page.FillAsync("#picker-text", typed);
	}
}
