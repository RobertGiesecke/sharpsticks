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
		Assert.Contains("prerelease=false", service.Asked[^1]);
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

	private sealed class Service(string answer, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
	{
		public List<string> Asked { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var address = request.RequestUri!.AbsoluteUri;
			Asked.Add(address);
			return Task.FromResult(address.EndsWith("/index.json", StringComparison.Ordinal)
				? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Index) }
				: new HttpResponseMessage(status) { Content = new StringContent(answer) });
		}
	}
}
