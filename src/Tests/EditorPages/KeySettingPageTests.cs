using Microsoft.AspNetCore.Components.Web;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A key as a setting of own code: from the list, or by pressing it.</summary>
public sealed class KeySettingPageTests
{
	private const string Kind =
		"""
		{ "type": "globals.keyHeld", "category": "source", "output": "button", "properties": [ { "name": "hold", "value": "key", "required": true } ] }
		""";

	private static readonly ProfileDocument _Profile = Change("Keys",
		"""
		"computed": { "cs-1": { "name": "Held key", "type": "globals.keyHeld", "settings": { "hold": "F5" } } },
		"routes": [{ "kind": "button", "id": "computed", "layer": "main", "source": { "kind": "computed", "source": "cs-1" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }]
		""");

	private const string Field = "[id^=custom-computed-][id$=-settings-hold]";
	private const string Hear = "[id^=custom-computed-][id$=-settings-hold-hear]";

	private sealed class Listener : IInputListener
	{
		private Action<string>? _Send;
		private int _Candidate;

		public string? Accepts { get; private set; }

		public void Start(object receiver, ImmutableArray<RuntimeControlKind> accept, Action<string> send, IgnoredHardware? ignored = null)
		{
			(_Send, Accepts) = (send, string.Join(',', accept));
			send("""{ "type": "listen.listening", "round": 1, "system": "windows", "devices": [] }""");
		}

		public bool Restart(object receiver) => _Send is not null;

		public bool Stop(object receiver)
		{
			var listened = _Send is not null;
			(_Send, Accepts) = (null, null);
			return listened;
		}

		/// <summary>The app hears a key of the PC.</summary>
		public void Press(string key)
		{
			_Candidate++;
			foreach (var held in (string[])["true", "false"])
			{
				_Send!($$"""{ "type": "listen.candidate", "round": 1, "candidate": {{_Candidate}}, "control": { "kind": "key", "key": "{{key}}" }, "held": {{held}}, "presses": 1, "t": 1 }""");
			}
		}
	}

	private readonly Listener _Listener = new();

	private async Task<EditorPage> OpenAsync()
	{
		var host = new EditorHost(Kind, _Profile).With(Connected);
		host.Services = host.Services with { Listener = _Listener };
		var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => page.Has("main [data-route=computed] .link"));
		await page.ClickAsync("main [data-route=computed]");
		await page.ClickAsync(page.All("aside .q, aside .b").First(static link => link.Text == "Settings of Held key"));
		await page.UntilAsync(() => page.Has(Hear));
		return page;
	}

	private async Task ListenAsync(EditorPage page)
	{
		await page.ClickAsync(Hear);
		await page.UntilAsync(() => page.Text(Hear) == "Press it now…");
	}

	[Theory]
	[InlineData("Tab", "Tab")]
	[InlineData("Enter", "Enter")]
	[InlineData(" ", "Space")]
	[InlineData("k", "K")]
	public async Task PressIt_TakesTheKey_AndNothingElseDoes(string pressed, string stored)
	{
		await using var page = await OpenAsync();
		Assert.Equal(("F5", "Press it"), (page.Text(Field), page.Text(Hear)));
		await ListenAsync(page);
		Assert.Equal("Key", _Listener.Accepts);

		await page.PressAsync(pressed);
		Assert.True(page.HasTakenKey);
		_Listener.Press(stored);

		await page.UntilAsync(() => page.Text(Field) == stored);
		Assert.Equal("Press it", page.Text(Hear));
		Assert.Equal(page.One(Hear).Id, page.FocusedId);
		await page.UntilAsync(() => _Listener.Accepts is null);

		// Still held: it doesn't click the button.
		await page.PressAsync(new KeyboardEventArgs { Key = pressed, Repeat = true });
		Assert.Equal("Press it", page.Text(Hear));

		// Nor does another key get to the page, until the first one is up.
		await page.PressAsync("Ctrl+r");
		Assert.True(page.HasTakenKey);
		await page.ReleaseAsync(pressed);
		await page.PressAsync("Ctrl+r");
		Assert.False(page.HasTakenKey);

		// One step to undo.
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Text(Field) == "F5");
	}

	[Fact]
	public async Task AKeyThatIsStillHeld_DoesNothingInThePage()
	{
		await using var page = await OpenAsync();
		await ListenAsync(page);
		await page.PressAsync("Delete");
		_Listener.Press("Delete");
		await page.UntilAsync(() => page.Text(Field) == "Delete");

		await page.PressAsync(new KeyboardEventArgs { Key = "Delete", Repeat = true });
		Assert.True(page.HasTakenKey);
		Assert.Equal("Press it", page.Text(Hear));

		await page.ReleaseAsync("Delete");
		await page.PressAsync("Ctrl+k");
		Assert.True(page.Has("#search"));
	}

	[Fact]
	public async Task Escape_EndsTheListening_AndTheTooltipSaysSo()
	{
		await using var page = await OpenAsync();
		Assert.Equal("Press a key and it is taken. Escape ends the listening, so choose Escape from the list, and the Windows key too.", page.One(Hear)["title"]);
		await ListenAsync(page);

		await page.PressAsync("Escape");

		Assert.Equal(("F5", "Press it"), (page.Text(Field), page.Text(Hear)));
		await page.UntilAsync(() => _Listener.Accepts is null);

		await page.ClickAsync(Field);
		await page.FillAsync("#picker-text", "Escape");
		await page.PressAsync("Enter");
		Assert.Equal("Escape", page.Text(Field));
	}
}
