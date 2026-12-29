using System.Net;
using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>The page for the time when the app doesn't run, and the link with which it starts the app. Nothing here touches the registry.</summary>
public sealed class StartLinkTests : IDisposable
{
	private const string Executable = @"C:\Sharp Sticks\sharpsticks.exe";
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks link").FullName;

	private sealed class Link(string? command = null) : IStartLink
	{
		private string? _Command = command;

		public int Writes { get; private set; }
		public Exception? Refusal { get; init; }

		public string? Command
		{
			get => _Command;
			set
			{
				if (Refusal is not null)
				{
					throw Refusal;
				}

				Writes++;
				_Command = value;
			}
		}
	}

	public void Dispose() => Directory.Delete(_Home, recursive: true);

	private static string PageFolder
	{
		get
		{
			var folder = AppContext.BaseDirectory;
			while (!File.Exists(Path.Combine(folder, "src", "ProfileEditor", "ProfileEditor.csproj")))
			{
				folder = Path.GetDirectoryName(folder) ?? throw new InvalidOperationException("The tests don't run inside the repository.");
			}

			return Path.Combine(folder, "src", "ProfileEditor", "wwwroot");
		}
	}

	[Theory]
	[InlineData("sharpsticks:")]
	[InlineData("SharpSticks:start")]
	[InlineData("sharpsticks:--no-editor")]
	[InlineData("sharpsticks://run/C:/evil.json")]
	[InlineData("sharpsticks:", "run", "profile.json")]
	[InlineData("sharpsticks:", "--no-editor")]
	public void TheLink_OnlyStartsTheApp_WhateverIsBehindIt(params string[] arguments) => Assert.True(TrayOptions.FromArguments(arguments)!.HasEditor);

	[Theory]
	[InlineData("sharpsticks")]
	[InlineData("run", "sharpsticks:")]
	[InlineData("sharpsticks.json:")]
	public void AnythingElse_IsNoLink(params string[] arguments) => Assert.Null(TrayOptions.FromArguments(arguments));

	[Fact]
	public void TheCommand_GetsNothingOfTheLink()
	{
		var command = StartLink.CommandOf(Executable);
		Assert.Equal("\"C:\\Sharp Sticks\\sharpsticks.exe\"", command);
		Assert.DoesNotContain('%', command);
	}

	[Fact]
	public void Registering_WritesOnlyWhatIsNotThereYet()
	{
		var link = new Link();
		StartLink.Register(link, Executable);
		StartLink.Register(link, Executable.ToUpperInvariant());
		Assert.Equal(1, link.Writes);

		// The program was moved, or this is another copy: the one that was used last.
		StartLink.Register(link, @"D:\sharpsticks.exe");
		Assert.Equal("\"D:\\sharpsticks.exe\"", link.Command);
	}

	[Fact]
	public void ASystemThatRefuses_StopsNothing()
	{
		foreach (var refusal in (Exception[])[new IOException("no"), new UnauthorizedAccessException("no"), new System.Security.SecurityException("no")])
		{
			StartLink.Register(new Link { Refusal = refusal }, Executable);
			var (isGone, message) = StartLink.Remove(new Link(StartLink.CommandOf(Executable)) { Refusal = refusal }, Executable);
			Assert.False(isGone);
			Assert.EndsWith("can't be removed: no", message, StringComparison.Ordinal);
		}
	}

	[Fact]
	public void Removing_LeavesTheLinkOfAnotherCopy()
	{
		var path = Path.Combine(_Home, "link");
		var link = new StartLinkFile(path);
		StartLink.Register(link, Executable);
		Assert.Equal(StartLink.CommandOf(Executable), File.ReadAllText(path));

		StartLink.Remove(link, @"D:\sharpsticks.exe");
		Assert.True(File.Exists(path));

		Assert.True(StartLink.Remove(link, Executable).IsGone);
		Assert.False(File.Exists(path));
		Assert.True(StartLink.Remove(link, Executable).IsGone);
		Assert.True(StartLink.Remove(null, Executable).IsGone);
	}

	[Fact]
	public async Task TheWorker_IsOnlyForAPortThatStays()
	{
		File.WriteAllText(Path.Combine(_Home, "index.html"), "<html></html>");
		File.WriteAllText(Path.Combine(_Home, "worker.js"), "// worker");
		using var client = new HttpClient();
		using var kept = new EditorAddress(Path.Combine(_Home, "data", "editor.json"));
		var started = 0;
		foreach (var (address, expected) in ((EditorAddress, HttpStatusCode)[])[(kept, HttpStatusCode.OK), (new(), HttpStatusCode.NotFound)])
		{
			using var server = new EditorServer(_Home, new ProfileStore(new(_Home), static () => null), address: address) { Started = () => started++ };
			server.Start();
			server.Start();
			Assert.Equal(expected, (await client.GetAsync(server.Url.Split('#')[0] + "worker.js", TestContext.Current.CancellationToken)).StatusCode);
		}

		// Once for each server, not for each call.
		Assert.Equal(2, started);
	}

	[Fact]
	public void ThePage_NeedsNoOtherFile_AndKnowsNoKey()
	{
		var page = File.ReadAllText(Path.Combine(PageFolder, "offline.html"));
		var worker = File.ReadAllText(Path.Combine(PageFolder, "worker.js"));

		Assert.DoesNotContain(" src=", page, StringComparison.Ordinal);
		Assert.DoesNotContain("<link", page, StringComparison.Ordinal);
		Assert.Contains("href=\"sharpsticks:\"", page, StringComparison.Ordinal);
		Assert.All([page, worker], text => Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase));
		// Its style and its script are allowed by their hashes, nothing else that is written in a page.
		var policy = ContentPolicy.For(page, "localhost:1");
		Assert.Matches("script-src 'self' 'wasm-unsafe-eval' 'sha256-[^']+';", policy);
		Assert.Matches("style-src 'self' 'sha256-[^']+';", policy);
	}
}