using System.Text.Json;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>
/// The page of an older version, which was left open while the app was replaced. It can't be changed anymore, so this asks
/// what the pages of debug29 and debug30 ask when the app is there again.
/// </summary>
public sealed class OldPageTests : IDisposable
{
	private const string Sentence = "SharpSticks was updated. Reload this page.";
	private const string Subscribe = """{ "type": "telemetry.subscribe", "id": 9, "profile": "test", "routes": ["fire"], "maxHz": 60, "controls": true }""";
	private const string Get = """{ "type": "profile.get", "id": 3, "profile": "test" }""";

	private readonly ManualTimers _Clock = new();
	private readonly EditorHost _Host = new(EditorProfiles.Flight with { Id = "test", Name = "test" });
	private readonly List<string> _Pushed = [];
	private readonly EditorSession _Session;

	public OldPageTests()
	{
		_Session = new(_Host.Store, EditorHost.Token)
		{
			Services = _Host.Services with { Clock = _Clock },
			Push = _Pushed.Add,
			PushLive = static _ => Assert.Fail("It can't read these."),
		};
		Assert.Equal("reply", TypeOf(Ask("""{ "type": "hello", "id": 1, "protocol": 1, "token": "TOKEN" }""".Replace("TOKEN", EditorHost.Token))));
		_Pushed.Clear();
	}

	public void Dispose()
	{
		_Session.Dispose();
		_Host.Dispose();
	}

	private JsonElement Ask(string request)
	{
		using var document = JsonDocument.Parse(_Session.Handle(request));
		return document.RootElement.Clone();
	}

	private static string? TypeOf(JsonElement reply) => reply.GetProperty("type").GetString();

	private void SaysTheSentence(JsonElement reply)
	{
		Assert.Equal("error", TypeOf(reply));
		Assert.Equal(Sentence, reply.GetProperty("message").GetString());
		Assert.False(_Session.IsRefused);
	}

	[Fact]
	public void GetsItsProfileFirst_AndThenTheSentence()
	{
		SaysTheSentence(Ask(Subscribe));
		Assert.Equal("reply", TypeOf(Ask(Get)));
		Assert.Empty(_Pushed);

		_Clock.Pass(TimeSpan.FromSeconds(3));
		Assert.Equal("events.dropped", TypeOf(JsonDocument.Parse(Assert.Single(_Pushed)).RootElement));
		SaysTheSentence(Ask(Get));

		// It goes on working, so nothing that is changed after that is lost either.
		Assert.Equal("reply", TypeOf(Ask(Get)));
	}

	/// <summary>It has the curve of own code open, and asks for the next step as text.</summary>
	[Theory]
	[InlineData("modifier.step")]
	[InlineData("modifier.sweep")]
	[InlineData("source.step")]
	[InlineData("action.step")]
	public void ThatStepsOwnCode_GetsTheSentence_AndGoesOnSaving(string type)
	{
		SaysTheSentence(Ask($$"""{ "type": "{{type}}", "id": 7, "instance": 1, "elapsedMs": 4 }"""));
		Assert.Equal("reply", TypeOf(Ask(Get)));
	}

	/// <summary>A window in the background is slow. It can't save before it knows what the app has.</summary>
	[Fact]
	public void ThatIsSlow_StillGetsItsProfileFirst()
	{
		Ask(Subscribe);
		_Clock.Pass(TimeSpan.FromSeconds(3));

		Assert.Equal("reply", TypeOf(Ask(Get)));
		SaysTheSentence(Ask(Get));
	}

	[Fact]
	public void SavesWhatWasChangedInIt()
	{
		var stored = Ask(Get);
		var changed = stored.GetProperty("document").GetRawText().Replace("\"name\": \"test\"", "\"name\": \"Changed\"");
		Assert.Contains("Changed", changed);

		var saved = Ask($$"""{ "type": "draft.save", "id": 4, "profile": "test", "baseRevision": {{stored.GetProperty("revision").GetInt32()}}, "serial": {{stored.GetProperty("serial").GetInt64()}}, "document": {{changed}} }""");

		Assert.Equal("reply", TypeOf(saved));
		Assert.Contains("Changed", Ask(Get).GetRawText());
	}

	/// <summary>Not with everything that it shows, but it is told again: the next command takes the sentence away.</summary>
	[Fact]
	public void IsToldAgain_AfterAMinute()
	{
		Ask(Subscribe);
		Ask(Subscribe);
		_Clock.Pass(TimeSpan.FromSeconds(3));
		Ask(Subscribe);
		_Clock.Pass(TimeSpan.FromSeconds(30));
		Assert.Single(_Pushed);

		_Clock.Pass(TimeSpan.FromSeconds(30));
		Ask(Subscribe);
		_Clock.Pass(TimeSpan.FromSeconds(3));
		Assert.Equal(2, _Pushed.Count);
	}
}
