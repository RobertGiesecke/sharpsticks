using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// Profiles that start with a program: how the open one starts, which of two goes first, the settings page, and
// telling the app while this page is in front.
public partial class Editor
{
	private StartCommands _Start = null!;
	private AppCommands _App = null!;
	private AutomationInfo? _Automation;
	private bool _ShowSettings;
	private bool _IsInFront;

	/// <summary>What the app knows. Null if it has to be told in any case.</summary>
	private (bool IsFocused, string? ProfileId)? _FocusTold;

	private StartCommands NewStartCommands() => new()
	{
		Profiles = () => _Profiles ?? [],
		Automation = () => _Automation,
		Set = SetStartAsync,
		Programs = ProgramsAsync,
		Order = (first, second, remember) => PrecedenceAsync(first, second, json => json.WriteBoolean("remember", remember)),
		Forget = (first, second) => PrecedenceAsync(first, second, static json => json.WriteBoolean("forget", true)),
		Automatic = AutomaticAsync,
		ShowSettings = () => ShowSettingsAt("settings-order"),
		WhenNoProgramFits = WhenNoProgramFitsAsync,
		IsLinux = () => _App.Settings.IsLinux,
	};

	/// <summary>What the header says in place of "Running" and "Not running". Null if one of those is right.</summary>
	private string? RunText
	{
		get
		{
			if (OpenProfile is not { } profile || _Work is not { } work)
			{
				return null;
			}

			// It was set up, and the app says in a moment that the profile can start.
			var isPlain = profile.Status.NeedsSetup && _Pc.Now is { CanMakeSticks: true } || profile.Status is { State: ProfileRunState.Stopped, Program: null } or { State: ProfileRunState.Running, IsEditorOnly: false, IsPausedByButton: false };
			return isPlain ? null : StartText.State(profile, work.Activation, _Profiles ?? []);
		}
	}

	/// <summary>What its tooltip begins with.</summary>
	private string? RunWhy => StartText.OrPaused(OpenProfile, _Work?.Document, RunText);

	/// <summary>A shorter text for where <see cref="RunText"/> doesn't fit. Null if there is none.</summary>
	private string? RunShort => RunText is { } text && StartText.State(OpenProfile!, _Work!.Activation, _Profiles ?? [], isShort: true) is var shorter && shorter != text ? shorter : null;

	/// <summary>What the header says of a profile that can't run. Null for every other one.</summary>
	private StartText.Bar? RunBar => !IsLost && ShowsRunning && RunText is { } text && OpenProfile is { Status: { State: ProfileRunState.Blocked } status } ? StartText.InHeader(text, RunShort, RunMore, status) : null;

	/// <summary>The panel with the whole message is open, and the message begins there.</summary>
	private double? _RunPanelAt;

	private void ShowWhy() => _RunPanelAt = ModeDom.Box(Js, "run-state")?.Left ?? 0;

	private void CloseWhy()
	{
		_RunPanelAt = null;
		// The one that is there. The other one is only for a sentence that doesn't fit.
		ModeDom.Focus(Js, "run-cut");
		ModeDom.Focus(Js, "run-text");
	}

	/// <summary>The profile can run by now, so nothing is left to say. What comes next is to start it.</summary>
	private void DropOldWhy()
	{
		if (_RunPanelAt is not null && RunBar is null)
		{
			_RunPanelAt = null;
			ModeDom.Focus(Js, "run");
		}
	}

	/// <summary>The header says that the profile can't run without the setup of this PC.</summary>
	private bool WaitsForSetup => !IsLost && ShowsRunning && _Pc.LacksSticks && OpenProfile is { Status: { State: ProfileRunState.Blocked, NeedsSetup: true } };

	/// <summary>What the tooltip of <see cref="RunText"/> says besides.</summary>
	private string? RunMore => OpenProfile is { } profile && _Work is { } work ? StartText.More(profile, _Profiles ?? [], StartMode.Text(work.Document)) : null;

	private void ListenToPrograms(HostConnection host)
	{
		// The process of a paused profile didn't answer. It is said on every page, whichever profile that shows.
		host.On("profile.ended", message => _Notices.Show(NoticeKind.Bad, message.GetProperty("text").GetString()!, $"ended.{message.GetProperty("profile").GetString()}"));
		// One that can't be ended may still be gone later, and then nothing of the notice is true anymore.
		host.On("profile.stuck", message =>
		{
			var about = $"stuck.{message.GetProperty("profile").GetString()}";
			if (message.TryGetProperty("text", out var text) && text.GetString() is { } stuck)
			{
				_Notices.Show(NoticeKind.Bad, stuck, about);
			}
			else
			{
				_Notices.Dismiss(about);
			}
		});
		host.On("profile.activation", message =>
		{
			TakeStart(message);
			StateHasChanged();
		});
		host.On("versionPrograms.changed", message => { _ = _App.Settings.OnProgramsChangedAsync(message); });
	}

	private async Task WatchFocusAsync()
	{
		// Neither goes away before the page does.
		var module = await Js.InvokeAsync<IJSObjectReference>("import", "./focus.js");
		_IsInFront = await module.InvokeAsync<bool>("watch", DotNetObjectReference.Create(this));
	}

	/// <summary>The window of the page has come to the front, or another one has.</summary>
	[JSInvokable]
	public void OnFocus(bool isInFront)
	{
		if (_IsGone)
		{
			return;
		}

		_IsInFront = isInFront;
		_ = TellFocusAsync();
		_ = TellNewerAsync();
		_ = TellSuggestedAsync();
		if (isInFront)
		{
			_ = _Pc.OnFrontAsync();
		}
	}

	/// <summary>For parts of the page that aren't drawn together with the header, which has the message.</summary>
	private async Task TryAndSayAsync(Func<Task> action)
	{
		await Try(action);
		StateHasChanged();
	}

	/// <param name="section">The id of the section to show.</param>
	private void ShowSettingsAt(string section)
	{
		ShowSettings();
		_FocusNext = () => { _Arriving = ModeDom.Arrive(Js, section) ? null : section; };
	}

	/// <summary>A section of the settings that a link led to before the app had answered what is in it.</summary>
	private string? _Arriving;

	private async void OnSettingsChanged()
	{
		if (_Arriving is not { } section)
		{
			return;
		}

		// The section draws itself for the same event.
		await Task.Yield();
		if (_Arriving == section && _ShowSettings && IsFocused("body, #frame"))
		{
			_Arriving = ModeDom.Arrive(Js, section) ? null : section;
		}
	}

	private void ShowSettings() => ShowOver(OverPage.Settings);

	private void CloseSettings()
	{
		_Arriving = null;
		_ShowSettings = false;
		StateHasChanged();
	}

	private IEnumerable<Workspace> WorksOf(string profileId) =>
		_Unapplied.Values.Append(_Work).OfType<Workspace>().Distinct().Where(work => ProfileIds.Comparer.Equals(work.ProfileId, profileId));

	/// <param name="message">The event profile.activation, or the reply to the request.</param>
	private void TakeStart(JsonElement message)
	{
		var activation = message.GetProperty("activation") is { ValueKind: JsonValueKind.Object } element ? ProfileJson.ParseActivation(element.GetRawText()) : null;
		var (branch, revision, previous) = (message.GetProperty("branch").GetString(), message.GetProperty("revision").GetInt32(), message.GetProperty("previousRevision").GetInt32());
		foreach (var work in WorksOf(message.GetProperty("profile").GetString()!))
		{
			// The stored profile is another one now, and nothing but this has changed in it.
			work.SetStart(activation, work.Branch == branch && work.Revision == previous ? revision : null);
		}
	}

	/// <summary>Another program has changed the profile's file, and with it perhaps how it starts.</summary>
	private void TakeStartFromFile(JsonElement message)
	{
		if (message.TryGetProperty("cause", out var cause) && cause.GetString() == "file" && message.TryGetProperty("document", out var document)
		    && document.ValueKind == JsonValueKind.Object)
		{
			var activation = document.TryGetProperty("activation", out var element) && element.ValueKind == JsonValueKind.Object
				? ProfileJson.ParseActivation(element.GetRawText())
				: null;
			foreach (var work in WorksOf(message.GetProperty("profile").GetString()!))
			{
				work.SetStart(activation, null);
			}
		}
	}

	private Task SetStartAsync(Workspace work, ActivationDto? activation) => Try(async () =>
	{
		// The edits first: the app keeps the ones that wait as edits of the profile with the new start.
		await SaveDraftAsync(work);
		var reply = await _Host!.AskAsync("profile.activation", json =>
		{
			json.WriteString("profile", work.ProfileId);
			json.WritePropertyName("activation");
			if (activation is null)
			{
				json.WriteNullValue();
			}
			else
			{
				json.WriteRawValue(ProfileJson.Write(activation));
			}
		});
		TakeStart(reply);
		TakeProfiles(reply);
	});

	private async Task<ImmutableArray<ListedProgram>> ProgramsAsync()
	{
		try
		{
			var reply = await _Host!.AskAsync("processes.get");
			return [..reply.GetProperty("programs").EnumerateArray().Select(static program => new ListedProgram(program.GetProperty("name").GetString()!, program.GetProperty("running").GetBoolean()))];
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			return [];
		}
	}

	private Task PrecedenceAsync(string first, string second, Action<Utf8JsonWriter> write) => Try(async () =>
		TakeProfiles(await _Host!.AskAsync("profile.precedence", json =>
		{
			json.WriteString("first", first);
			json.WriteString("second", second);
			write(json);
		})));

	/// <param name="profileId">The profile to run then. Null for none.</param>
	private Task WhenNoProgramFitsAsync(string? profileId) => Try(async () =>
		TakeProfiles(await _Host!.AskAsync("profiles.whenNoProgramFits", json =>
		{
			if (profileId is not null)
			{
				json.WriteString("profile", profileId);
			}
		})));

	private Task AutomaticAsync() => Try(async () =>
		await _Host!.AskAsync("profile.run", static json => json.WriteString("mode", "automatic")));

	/// <summary>
	/// Tells the app while this page is in front, and which profile it shows: a profile that pauses out of focus keeps
	/// running then, to watch and adjust it. A page that is closed says nothing anymore, which the app takes as not in front.
	/// </summary>
	private async Task TellFocusAsync()
	{
		if (_Automation is null || _Host is not { IsLost: false } host)
		{
			return;
		}

		var now = (_IsInFront, _Work?.ProfileId);
		if (now == _FocusTold)
		{
			return;
		}

		if (_IsInFront && _FocusTold is not { IsFocused: true } && Shows(OverPage.Settings))
		{
			// The menu of the icon next to the clock has some of the settings too, and was perhaps just used.
			_ = _App.Settings.ReloadAsync();
		}

		_FocusTold = now;
		try
		{
			await host.AskAsync("editor.focus", json =>
			{
				json.WriteBoolean("focused", now.Item1);
				if (now.Item2 is { } profileId)
				{
					json.WriteString("profile", profileId);
				}
			});
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The connection is gone, which the page says by itself. The app is told again once it is back.
		}
	}
}
