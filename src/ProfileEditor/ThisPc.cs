using System.Net.WebSockets;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What this PC lacks for SharpSticks, as the block "This PC" shows it. The app says it, and does what there is to do.</summary>
/// <param name="ask">Sends a request to the app.</param>
/// <param name="clock">For the time between two looks.</param>
public sealed class ThisPc(Func<string, Action<Utf8JsonWriter>?, Task<JsonElement>> ask, TimeProvider clock) : IDisposable
{
	/// <summary>How often the page looks whether virtual sticks were allowed in a terminal. The app only opens one file for that.</summary>
	private static readonly TimeSpan _LooksAfter = TimeSpan.FromSeconds(2);

	private bool _IsWatching;
	private bool _IsGone;

	/// <summary>Null while it isn't known, and where there is nothing to set up.</summary>
	public PcState? Now { get; private set; }

	/// <summary>The system asks for the password.</summary>
	public bool IsSettingUp { get; private set; }

	/// <summary>It was set up from this page. Said until another part of the page is shown.</summary>
	public bool IsDone { get; private set; }

	/// <summary>Why it wasn't, or why the last thing didn't work.</summary>
	public string? Problem { get; private set; }

	/// <summary>The user has closed the window for the password. That is no problem.</summary>
	public bool IsRefused { get; private set; }

	/// <summary>No profile with a virtual stick can run.</summary>
	public bool LacksSticks => Now is { CanMakeSticks: false };

	/// <summary>The user wants to see the command, or has to use it.</summary>
	public bool ShowsCommand { get; private set; }

	public bool IsShown => Now is { CanMakeSticks: false } or { LacksSdk: true } || IsDone;

	/// <summary>Raised when something is known or has changed.</summary>
	public event Action? Changed;

	public Task LoadAsync() => AskAsync("setup.get", null);

	/// <summary>Also for the SDK, which the app doesn't look for each time.</summary>
	public Task LookAgainAsync() => AskAsync("setup.get", static json => json.WriteBoolean("again", true));

	/// <summary>The window of the page is in front again: what was missing may have been set up in a terminal meanwhile.</summary>
	public Task OnFrontAsync() => Now is { CanMakeSticks: false } && !IsSettingUp ? LoadAsync() : Task.CompletedTask;

	public Task PutOffSdkAsync() => AskAsync("setup.noSdk", null);

	public async Task SetUpAsync()
	{
		if (IsSettingUp)
		{
			return;
		}

		(IsSettingUp, IsRefused, Problem) = (true, false, null);
		Changed?.Invoke();
		try
		{
			await AskAsync("setup.sticks", null);
		}
		finally
		{
			IsSettingUp = false;
			Changed?.Invoke();
		}
	}

	public void ToggleCommand()
	{
		ShowsCommand = !ShowsCommand;
		Changed?.Invoke();
	}

	/// <summary>Another part of the page is shown.</summary>
	public void Leave() => IsDone = false;

	public void Dispose() => _IsGone = true;

	/// <summary>Looks again and again while virtual sticks aren't allowed: the page can be in view beside the terminal, where nothing tells it.</summary>
	private async Task WatchAsync()
	{
		if (_IsWatching)
		{
			return;
		}

		_IsWatching = true;
		while (LacksSticks && !_IsGone)
		{
			await Task.Delay(_LooksAfter, clock);
			if (LacksSticks && !IsSettingUp && !_IsGone)
			{
				await LoadAsync();
			}
		}

		_IsWatching = false;
	}

	private async Task AskAsync(string type, Action<Utf8JsonWriter>? write)
	{
		var before = (Now, IsDone, IsRefused, Problem, ShowsCommand);
		try
		{
			var reply = await ask(type, write);
			Now = new()
			{
				CanMakeSticks = reply.GetProperty("sticks").GetBoolean(), CanSetUp = reply.GetProperty("canSetUp").GetBoolean(), Command = reply.GetProperty("command").GetString()!,
				LacksSdk = reply.GetProperty("noSdk").GetBoolean(), SdkPage = reply.GetProperty("sdkPage").GetString()!,
			};
			if (reply.TryGetProperty("end", out var end))
			{
				Take(end.GetString()!);
			}
			else if (Now.CanMakeSticks)
			{
				(IsRefused, Problem) = (false, null);
			}
		}
		catch (HostException exception) when (exception.Code == "setup.unavailable")
		{
			Now = null;
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The page says by itself that the connection is lost, and asks again when it is back.
			Problem = exception is HostException { Code: not HostConnection.ClosedCode } ? exception.Message : null;
		}

		if (before != (Now, IsDone, IsRefused, Problem, ShowsCommand))
		{
			Changed?.Invoke();
		}

		_ = WatchAsync();
	}

	private void Take(string end)
	{
		IsDone = end == "done";
		IsRefused = end == "refused";
		ShowsCommand |= end == "failed";
		Problem = end switch
		{
			"done" or "refused" => null,
			"restart" => "The rule is there, but SharpSticks still can’t make virtual sticks. Restart the PC.",
			_ => "That didn’t work. Run the command in a terminal instead.",
		};
	}
}
