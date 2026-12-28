using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Changes that aren't applied, as the app keeps them. They were made on another state than the one stored now.</summary>
public sealed record OldDraft
{
	public required ProfileDocument Document { get; init; }
	public required DateTime SavedAt { get; init; }
}

// Changes that aren't applied go to the app a moment after the last one, so that they survive closing the page.
public partial class Editor
{
	private static readonly TimeSpan _DraftDelay = TimeSpan.FromSeconds(1);

	// What the app has of each profile: its draft, or the applied state if there is none.
	private readonly Dictionary<string, ProfileDocument> _Drafted = new(ProfileIds.Comparer);
	private CancellationTokenSource? _DraftWait;

	/// <summary>Waits for an answer. Until then nothing can be edited, which would replace the draft.</summary>
	private OldDraft? _OldDraft;

	// A page can't be told in C# that it is being closed. The pointer leaves it on the way to the tab's close button.
	//TODO: a reload with the keyboard within a second of the last change still loses that change.
	private EventCallback<MouseEventArgs> RootLeave => new(Quiet.Instance, (Func<MouseEventArgs, Task>)(_ => SaveDraftAsync()));

	private bool HasUnsavedDraft => _Work is { } work && !ReferenceEquals(work.Document, _Drafted.GetValueOrDefault(work.ProfileId));

	/// <summary>The profile as the app has it, with the changes that weren't applied when it was open last.</summary>
	private async Task<(Workspace Work, OldDraft? Old)> FetchAsync(string profileId)
	{
		var reply = await _Host!.AskAsync("profile.get", json => json.WriteString("profile", profileId));
		var work = new Workspace(profileId, reply.GetProperty("revision").GetInt32(), ProfileJson.Parse(reply.GetProperty("document").GetRawText()));
		OldDraft? old = null;
		if (reply.TryGetProperty("draft", out var draft))
		{
			var document = ProfileJson.Parse(draft.GetProperty("document").GetRawText());
			if (draft.GetProperty("baseRevision").ValueKind == JsonValueKind.Number)
			{
				// One step, because the single changes are not kept.
				work.Edit(_ => document);
			}
			else
			{
				old = new() { Document = document, SavedAt = draft.GetProperty("savedAt").GetDateTime() };
			}
		}

		_Drafted[profileId] = work.Document;
		return (work, old);
	}

	/// <summary>Starts the wait again if there is something to save. Selecting something is not.</summary>
	private void SaveDraftSoon()
	{
		if (!HasUnsavedDraft)
		{
			return;
		}

		_DraftWait?.Cancel();
		_DraftWait = new();
		_ = WaitAsync(_DraftWait.Token);

		async Task WaitAsync(CancellationToken cancellation)
		{
			try
			{
				await Task.Delay(_DraftDelay, cancellation);
			}
			catch (OperationCanceledException)
			{
				return;
			}

			await SaveDraftAsync();
		}
	}

	private async Task SaveDraftAsync()
	{
		_DraftWait?.Cancel();

		// Apply decides what is left to save. It comes back here.
		if (_Applying || !HasUnsavedDraft)
		{
			return;
		}

		var work = _Work!;
		var document = work.Document;
		var before = _Drafted.GetValueOrDefault(work.ProfileId);
		_Drafted[work.ProfileId] = document;
		try
		{
			await _Host!.AskAsync(work.Pending > 0 ? "draft.save" : "draft.discard", json =>
			{
				json.WriteString("profile", work.ProfileId);
				if (work.Pending > 0)
				{
					json.WriteNumber("baseRevision", work.Revision);
					json.WritePropertyName("document");
					json.WriteRawValue(ProfileJson.Write(document));
				}
			});
		}
		catch (HostException exception)
		{
			if (before is null)
			{
				_Drafted.Remove(work.ProfileId);
			}
			else
			{
				_Drafted[work.ProfileId] = before;
			}

			_Notice = $"Changes that aren’t applied can’t be kept: {exception.Message}";
			StateHasChanged();
		}
		catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The connection is gone, which the page says by itself.
		}
	}

	private void KeepOldDraft()
	{
		var draft = _OldDraft!;
		_OldDraft = null;
		_FocusNext = FocusList;

		// Saved again, now as one of the current state: the user has seen the question.
		_Work!.Edit(_ => draft.Document);
	}

	private async Task DiscardOldDraftAsync() => await Try(async () =>
	{
		await _Host!.AskAsync("draft.discard", json => json.WriteString("profile", _Work!.ProfileId));
		_OldDraft = null;
		_FocusNext = FocusList;
	});
}
