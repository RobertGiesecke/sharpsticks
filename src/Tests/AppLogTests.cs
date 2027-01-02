using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What the app and the profiles have said: how much of it stays, and what never gets there.</summary>
public sealed class AppLogTests : IDisposable
{
	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly ProfileAutomationTests.ManualClock _Clock = new();

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	private AppLog New(params string[] secrets) => new(_Clock) { Folders = [(@"C:\Users\rob", "~")], Secrets = () => secrets };

	[Fact]
	public void TheLastOnesStay_AndRepeatsAreOneEntry()
	{
		var log = New();
		for (var number = 1; number <= AppLog.Capacity + 3; number++)
		{
			log.Add("Flight", $"line {number}");
		}

		_Clock.Advance(TimeSpan.FromMinutes(1));
		log.Add("Flight", $"line {AppLog.Capacity + 3}");
		log.Add(null, "  ");
		var entries = log.Read();
		Assert.Equal((AppLog.Capacity, 3L), (entries.Length, log.Dropped));
		Assert.Equal(("line 4", 1), (entries[0].Text, entries[0].Times));
		Assert.Equal(($"line {AppLog.Capacity + 3}", 2, TimeSpan.FromMinutes(1)), (entries[^1].Text, entries[^1].Times, entries[^1].At - entries[0].At));
	}

	[Theory]
	[InlineData("http://127.0.0.1:5000/#key=s3cret+1", "http://127.0.0.1:5000/#key=•••")]
	[InlineData("as s3cret%2B1 in an address", "as ••• in an address")]
	[InlineData(@"C:\Users\rob\sharpsticks\a.json is gone", @"~\sharpsticks\a.json is gone")]
	[InlineData("file:///c:/users/rob/a.json", "file:///~/a.json")]
	[InlineData(@"C:\Users\robert\a.json", @"C:\Users\robert\a.json")]
	[InlineData("\u001b[31mred\u001b[0m\tend", "red end")]
	public void KeysAndTheUsersFolder_NeverGetThere(string said, string kept)
	{
		var log = New("s3cret+1", string.Empty);
		log.Add(null, said);
		Assert.Equal(kept, log.Read()[0].Text);
	}

	[Fact]
	public void TheErrorOutput_AndTheRuns_AreKept_LineByLine()
	{
		var (log, runs) = (New(), new ProfileAutomationTests.Runs());
		var (before, real) = (new StringWriter(), Console.Error);
		Console.SetError(before);
		try
		{
			using (new LogKeeper(log).WithErrorOutput().With(runs))
			{
				Console.Error.Write("half ");
				Console.Error.WriteLine("a line");
				var entry = new ProfileEntry(Path.Combine(_Folder, "black.json"), "In the Black", true, "black");
				_ = runs.SwitchToAsync(entry, default);
				runs.PauseButton(true);
				runs.PauseButton(true);
				runs.PauseButton(false);
				runs.Fail(entry, "It has problems.");
				_ = runs.PauseAndSwitchToAsync(new(Path.Combine(_Folder, "other.json"), "Other", true, "other"), default);
				_ = runs.StopAsync(entry);
				_ = runs.StopAsync();
			}

			Console.Error.WriteLine("afterwards");
		}
		finally
		{
			Console.SetError(real);
		}

		Assert.Equal(
			[
				"-: half a line", "In the Black: Started.", "In the Black: Paused.", "In the Black: Goes on.", "In the Black: It has problems.",
				"In the Black: Paused.", "Other: Started.", "In the Black: Stopped.", "Other: Stopped.",
			],
			log.Read().Select(static entry => $"{entry.Source ?? "-"}: {entry.Text}"));
		Assert.Equal(["half a line", "afterwards"], before.ToString().ReplaceLineEndings("\n").Trim().Split('\n'));
	}

	[Theory]
	[InlineData("""{ "type": "device.disconnected", "alias": "stick" }""", "The device “stick” is not connected anymore.")]
	[InlineData("""{ "type": "device.reconnected" }""", "A device is connected again.")]
	[InlineData("""{ "type": "something" }""", null)]
	public void MessagesAboutDevices_AreSaidInWords(string message, string? text) => Assert.Equal(text, LogKeeper.TextOf(message));

	[Fact]
	public void AnEditor_ReadsIt_AndIsToldOnceUntilItReadsAgain()
	{
		var store = new ProfileStore(new(_Folder), static () => null);
		store.Create("Test", Json(ButtonRoute));
		var (log, told) = (New(), new List<string>());
		var session = new EditorSession(store, "secret") { Services = new() { Log = log }, Push = told.Add };
		session.Handle(EditorHello.Text);
		log.Add(null, "one");
		var reply = Ask();
		Assert.Equal(["one"], Texts(reply));
		Assert.False(reply["entries"]![0]!.AsObject().ContainsKey("source"));
		told.Clear();

		log.Add("Flight", "two");
		log.Add("Flight", "two");
		Assert.Equal(EditorSession.LogChanged, (string?)JsonNode.Parse(Assert.Single(told))!["type"]);
		reply = Ask();
		Assert.Equal(["one", "two"], Texts(reply));
		Assert.Equal(("Flight", 2), ((string?)reply["entries"]![1]!["source"], (int)reply["entries"]![1]!["times"]!));
		session.Dispose();
		log.Add(null, "three");
		Assert.Single(told);

		JsonNode Ask() => JsonNode.Parse(session.Handle("""{ "id": 2, "type": "log.get" }""")!)!;
		static string[] Texts(JsonNode reply) => [..reply["entries"]!.AsArray().Select(static entry => (string)entry!["text"]!)];
	}

	[Fact]
	public void ThePassphrases_OfTheConnections_AreSecrets()
	{
		var secrets = new LogSecrets(null, Path.Combine(_Folder, "connections.json"));
		Assert.Empty(secrets.All());
	}
}