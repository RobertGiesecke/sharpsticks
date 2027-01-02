using System.Collections.Immutable;
using System.Net.WebSockets;
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// Ending the app from here, where it has no icon in the tray.
public partial class Editor
{
	private const string Ended = "SharpSticks has ended.";

	/// <summary>The app has no icon in the tray, so nothing else may end it.</summary>
	private bool _CanQuit;

	/// <summary>The app was asked to end, so it isn't lost when it is gone.</summary>
	private bool _IsQuitting;

	/// <summary>The user knows that the last changes aren't saved, and wants to quit all the same.</summary>
	private bool _QuitsUnsaved;

	/// <summary>Names what stops with it, because nobody is asked. Null if the app is ended elsewhere.</summary>
	private string? QuitText
	{
		get
		{
			if (!_CanQuit || IsLost)
			{
				return null;
			}

			// A paused one has its keys and sticks too, and goes on by itself otherwise.
			ImmutableArray<string> names = [..(_Profiles ?? []).Where(static profile => StartText.Word(profile) is not null).Select(static profile => profile.Name)];
			return names switch
			{
				[] => "Quit SharpSticks",
				[var name] => $"Quit SharpSticks and stop {name}",
				_ => $"Quit SharpSticks and stop {string.Join(", ", names[..^1])} and {names[^1]}",
			};
		}
	}

	private Task QuitAsync() => TryAndSayAsync(async () =>
	{
		if (!await SaveAllAsync() && !_QuitsUnsaved)
		{
			_QuitsUnsaved = true;
			throw new HostException("quit.unsaved", "Your last changes aren’t saved yet. Quit again to end SharpSticks without them.");
		}

		_IsQuitting = true;
		try
		{
			await _Host!.AskAsync("app.quit");
		}
		catch (HostException exception) when (exception.Code == HostConnection.ClosedCode)
		{
			// It was faster than its answer.
		}
		catch
		{
			_IsQuitting = false;
			throw;
		}
	});

	/// <summary>The app has ended because somebody wanted it. Nothing tries to reach it anymore.</summary>
	private async Task OnEndedAsync()
	{
		_Failure = Ended;
		_IsGone = true;
		_Pc.Dispose();
		_DraftWait?.Cancel();
		if (_AsksBeforeLeaving)
		{
			_AsksBeforeLeaving = false;
			((IJSInProcessRuntime)Js).InvokeVoid("sharpsticksAsksBeforeLeaving", false);
		}

		StateHasChanged();
		await _Host!.DisposeAsync();
	}
}
