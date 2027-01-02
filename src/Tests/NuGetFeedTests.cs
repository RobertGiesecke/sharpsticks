using System.Net;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What is asked of nuget.org, and what is made of its answers. Nothing here uses the network.</summary>
public sealed class NuGetFeedTests
{
	private const string Index = """{ "resources": [ { "@id": "https://other.example/x", "@type": "Other/1.0" }, { "@id": "https://search.example/query", "@type": "SearchQueryService/3.5.0" } ] }""";

	private static string Package(string id, string versions, string tags = $"\"{NuGetFeed.Tag}\"", string more = "\"owners\": [\"acme\"], \"description\": \"Curves.\"") =>
		$$"""{ "id": "{{id}}", "version": "1.0.0", "versions": [{{string.Join(", ", versions.Split(' ').Select(static version => $$"""{ "version": "{{version}}" }"""))}}], "tags": [{{tags}}], {{more}} }""";

	[Fact]
	public async Task OnlyPackagesWithTheTagAreFound()
	{
		using var service = new Service($$"""{ "data": [ {{Package("Acme.Curves", "1.0.0 2.0.0 1.10.0")}}, {{Package("Acme.Other", "1.0.0", "\"joystick\"")}} ] }""");
		using var feed = new NuGetFeed(service);

		var found = Assert.Single(await feed.SearchAsync("soft owner:\"me\"", TestContext.Current.CancellationToken));

		Assert.Equal(("Acme.Curves", "acme", "Curves."), (found.Id, found.By, found.About));
		Assert.Equal(["2.0.0", "1.10.0", "1.0.0"], found.Versions);
		// What the user types can't become a command of the search.
		Assert.Contains($"q={Uri.EscapeDataString($"tags:{NuGetFeed.Tag} soft owner me")}&", service.Asked[^1]);
		Assert.StartsWith("https://search.example/query?", service.Asked[^1]);
		// What has nothing but previews is found too.
		Assert.Contains("prerelease=true", service.Asked[^1]);
	}

	[Fact]
	public async Task WhatAPackageSaysItIsFor_IsRead()
	{
		using var service = new Service($$"""
			{ "data": [ {{Package("SharpSticks.Box", "1.0.0 1.1.0-beta.1", $"\"{NuGetFeed.Tag}\", \"Joystick\", \"sharpsticks-Vendor-3344\"", """ "title": "Box\nof buttons", "verified": true, "totalDownloads": 1234 """)}},
				{{Package("SharpSticks.Else", "1.0.0-beta.1 1.0.0-debug.7", more: """ "title": "SharpSticks.Else", "totalDownloads": "many" """)}}, {{Package("Acme.Debug", "1.0.0-debug.7")}} ] }
			""".Replace("\"version\": \"1.0.0\", \"versions\": [{ \"version\": \"1.0.0-beta.1\"", "\"version\": \"1.0.0-beta.1\", \"versions\": [{ \"version\": \"1.0.0-beta.1\"", StringComparison.Ordinal)
				.Replace("\"version\": \"1.0.0\", \"versions\": [{ \"version\": \"1.0.0-debug.7\"", "\"version\": \"1.0.0-debug.7\", \"versions\": [{ \"version\": \"1.0.0-debug.7\"", StringComparison.Ordinal));
		using var feed = new NuGetFeed(service);

		var found = await feed.SearchAsync(string.Empty, TestContext.Current.CancellationToken);

		Assert.Equal(["SharpSticks.Box 1.0.0", "SharpSticks.Else 1.0.0-beta.1"], found.Select(static package => $"{package.Id} {string.Join(' ', package.Versions)}"));
		Assert.Equal(("Box of buttons", true, 1234L), (found[0].Title, found[0].IsVerified, found[0].Downloads));
		Assert.Equal([NuGetFeed.Tag, "sharpsticks-vendor-3344"], found[0].Tags);
		// Its id again is no title.
		Assert.Equal((string.Empty, false, 0L), (found[1].Title, found[1].IsVerified, found[1].Downloads));
	}

	/// <summary>Until nuget.org keeps the beginning of our ids for us, the accounts decide, and all of them have to be ours.</summary>
	[Theory]
	[InlineData("""["RobertGiesecke"]""", true, "RobertGiesecke")]
	[InlineData("""["SharpSticks"]""", true, "SharpSticks")]
	[InlineData("""["robertgiesecke", "SHARPSTICKS"]""", true, "SharpSticks")]
	[InlineData("\"RobertGiesecke\"", true, "RobertGiesecke")]
	[InlineData("""["RobertGiesecke", "SharpSticks", "acme"]""", false, "RobertGiesecke, SharpSticks, acme")]
	[InlineData("""["RobertGiesecke", 5]""", false, "RobertGiesecke")]
	[InlineData("""["acme"]""", false, "acme")]
	[InlineData("[]", false, "")]
	[InlineData("null", false, "")]
	[InlineData(null, false, "")]
	[InlineData("""["SharpSticksFan"]""", false, "SharpSticksFan")]
	[InlineData("""["RobertGiesecke "]""", false, "RobertGiesecke")]
	[InlineData("""["RobertGiesecke, SharpSticks"]""", false, "RobertGiesecke, SharpSticks")]
	[InlineData("""["RobertGiesecke"]""", false, "RobertGiesecke", "SharpSticksy.Box")]
	[InlineData("""["SharpSticks"]""", false, "SharpSticks", "Acme.SharpSticks.Box")]
	[InlineData("""["acme"]""", true, "SharpSticks", "SharpSticks.Box", true)]
	[InlineData("""["acme"]""", false, "acme", "Acme.Box", true)]
	public async Task WhetherAPackageIsOurs_IsDecidedByItsAccounts(string? owners, bool isOurs, string maker, string id = "SharpSticks.Box", bool isVerified = false)
	{
		using var service = new Service($$"""{ "data": [ {{Package(id, "1.0.0", more: $"{(owners is null ? null : $"\"owners\": {owners}, ")}\"verified\": {(isVerified ? "true" : "false")}")}} ] }""");
		using var feed = new NuGetFeed(service);

		var found = Assert.Single(await feed.SearchAsync(string.Empty, TestContext.Current.CancellationToken));

		Assert.Equal((isOurs, maker), (found.IsOurs, found.Maker));
	}

	[Fact]
	public async Task TheWholeList_ComesInSeveralAnswers()
	{
		using var service = new Service(static address => int.Parse(System.Text.RegularExpressions.Regex.Match(address, @"skip=(\d+)").Groups[1].Value) is var skip
			? $$"""{ "data": [ {{string.Join(", ", Enumerable.Range(skip, Math.Min(100, 130 - skip)).Select(static number => Package($"Acme.Number{number}", "1.0.0")))}} ] }""" : string.Empty);
		using var feed = new NuGetFeed(service);

		Assert.Equal(130, (await feed.SearchAsync(string.Empty, TestContext.Current.CancellationToken)).Length);
		Assert.Equal(2, service.Asked.Count(static address => address.Contains("query", StringComparison.Ordinal)));
	}

	[Fact]
	public async Task OnePackageIsFoundWithoutTheTag()
	{
		using var service = new Service($$"""{ "data": [ {{Package("Acme.Curves", "1.0.0", "")}} ] }""");
		using var feed = new NuGetFeed(service);

		Assert.Equal("Acme.Curves", (await feed.FindAsync("acme.curves", TestContext.Current.CancellationToken))?.Id);
		Assert.Null(await feed.FindAsync("Acme.Else", TestContext.Current.CancellationToken));
		var count = service.Asked.Count;
		Assert.Null(await feed.FindAsync("no id at all", TestContext.Current.CancellationToken));
		Assert.Equal(count, service.Asked.Count);
	}

	[Fact]
	public async Task ANewerVersion_CanBeAPreview_ButNoDebugVersion()
	{
		using var service = new Service($$"""{ "data": [ {{Package("Acme.Curves", "1.0.0 1.1.0-beta.2 1.1.0-beta.10 1.2.0-debug.3", "")}} ] }""");
		using var feed = new NuGetFeed(service);

		var found = (await feed.LookAsync("acme.curves", TestContext.Current.CancellationToken))!;

		Assert.Equal(["1.1.0-beta.10", "1.1.0-beta.2", "1.0.0"], found.Versions);
		Assert.Contains("prerelease=true", service.Asked[^1]);
		Assert.Null(await feed.LookAsync("no id at all", TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task WhatAVersionSays_IsReadWithoutItsPackage()
	{
		using var service = new Packages();
		using var feed = new NuGetFeed(service);
		var stop = TestContext.Current.CancellationToken;

		var about = (await feed.AboutAsync("Acme.Curves", "1.1.0-Beta.2", stop))!;
		Assert.Equal(("acme", "Rounder.", "0.1.0-debug60"), (about.By, about.Notes, about.Needs));
		Assert.Equal("https://files.example/flat/acme.curves/1.1.0-beta.2/acme.curves.nuspec", service.Asked[^1]);
		Assert.Null(await feed.AboutAsync("Acme.Curves", "9.9.9", stop));
		Assert.Null(await feed.AboutAsync("Acme.Curves", "../1", stop));

		service.IsDown = true;
		Assert.Equal("feed.unavailable", (await Assert.ThrowsAsync<ProfileException>(() => feed.AboutAsync("Acme.Curves", "1.0.0", stop))).Problems[0].Code);
	}

	[Fact]
	public async Task IdsAndTextsOfStrangersAreChecked()
	{
		using var service = new Service($$"""
			{ "data": [ {{Package("../../evil", "1.0.0")}}, {{Package("Acme.Curves", "../1 1.0.0", more: """ "owners": "acme", "description": "a\n\u202Eb" """)}} ] }
			""");
		using var feed = new NuGetFeed(service);

		var found = Assert.Single(await feed.SearchAsync(string.Empty, TestContext.Current.CancellationToken));

		Assert.Equal(("Acme.Curves", "acme", "a b"), (found.Id, found.By, found.About));
		Assert.Equal(["1.0.0"], found.Versions);
	}

	[Theory]
	[InlineData("not json", HttpStatusCode.OK)]
	[InlineData("{}", HttpStatusCode.OK)]
	[InlineData("", HttpStatusCode.ServiceUnavailable)]
	public async Task NoAnswerIsAProblemThatCanBeShown(string answer, HttpStatusCode status)
	{
		using var service = new Service(answer, status);
		using var feed = new NuGetFeed(service);

		var exception = await Assert.ThrowsAsync<ProfileException>(() => feed.SearchAsync("x", TestContext.Current.CancellationToken));

		Assert.Equal("feed.unavailable", exception.Problems[0].Code);
	}

	[Fact]
	public async Task AVersion_IsLookedUpWhereABuildWouldGetIt_WithItsPreviews()
	{
		using var service = new Packages();
		using var feed = new NuGetFeed(service);
		var stop = TestContext.Current.CancellationToken;

		Assert.True(await feed.HasVersionAsync("SharpSticks.Console", "0.1.0-DEBUG05", stop));
		Assert.Equal(["https://api.nuget.org/v3/index.json", "https://files.example/flat/sharpsticks.console/index.json"], service.Asked);
		Assert.False(await feed.HasVersionAsync("SharpSticks.Console", "0.1.0-debug28", stop));
		Assert.False(await feed.HasVersionAsync("SharpSticks.Unknown", "0.1.0-debug05", stop));
		Assert.False(await feed.HasVersionAsync("../x", "1.0.0", stop));
		Assert.Equal(4, service.Asked.Count);

		service.IsDown = true;
		Assert.Equal("feed.unavailable", (await Assert.ThrowsAsync<ProfileException>(() => feed.HasVersionAsync("SharpSticks.Console", "1.0.0", stop))).Problems[0].Code);
	}

	private sealed class Packages : HttpMessageHandler
	{
		public List<string> Asked { get; } = [];
		public bool IsDown { get; set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var address = request.RequestUri!.AbsoluteUri;
			Asked.Add(address);
			return Task.FromResult(IsDown ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : address switch
			{
				"https://api.nuget.org/v3/index.json" => Answer("""{ "resources": [ { "@id": "https://files.example/flat/", "@type": "PackageBaseAddress/3.0.0" } ] }"""),
				"https://files.example/flat/acme.curves/1.1.0-beta.2/acme.curves.nuspec" => Answer("""
					<package><metadata><id>Acme.Curves</id><version>1.1.0-beta.2</version><authors>acme</authors><releaseNotes>Rounder.</releaseNotes>
					<dependencies><dependency id="SharpSticks.Console" version="0.1.0-debug55" /><dependency id="SharpSticks.Profiles" version="0.1.0-debug60" /></dependencies></metadata></package>
					"""),
				"https://files.example/flat/sharpsticks.console/index.json" => Answer("""{ "versions": [ "0.1.0-debug04", "0.1.0-debug05" ] }"""),
				_ => new(HttpStatusCode.NotFound),
			});
		}

		private static HttpResponseMessage Answer(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
	}

	private sealed class Service(Func<string, string> answer, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
	{
		public Service(string answer, HttpStatusCode status = HttpStatusCode.OK) : this(_ => answer, status)
		{
		}

		public List<string> Asked { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var address = request.RequestUri!.AbsoluteUri;
			Asked.Add(address);
			return Task.FromResult(address.EndsWith("/index.json", StringComparison.Ordinal)
				? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Index) }
				: new HttpResponseMessage(status) { Content = new StringContent(answer(address)) });
		}
	}
}
