using System.Text.Json;

namespace SharpSticks.Profiles;

// A page that was left open while the app was replaced by a newer version.
public sealed partial class EditorSession
{
	/// <summary>
	/// The oldest pages that are still let in. All that they ask is the same as today, except for live values. So such a page
	/// can save what was changed in it while the app was away: that is only in the page, and reloading it would lose it.
	/// </summary>
	private const int OldestProtocol = 1;

	private const string Updated = "SharpSticks was updated. Reload this page.";

	/// <summary>By then the page has asked what the app has now, and is saving what was changed in it.</summary>
	private static readonly TimeSpan _OldPageAfter = TimeSpan.FromSeconds(3);

	/// <summary>The page forgets the sentence with the next command, and goes on without live values.</summary>
	private static readonly TimeSpan _OldPageAgain = TimeSpan.FromMinutes(1);

	private bool _IsOldPage;

	/// <summary>The next question for a profile that the page has already gets <see cref="Updated"/> as its answer.</summary>
	private bool _SaysUpdated;

	private ITimer? _UpdatedTimer;
	private long? _UpdatedAt;

	/// <summary>
	/// Makes the page show <see cref="Updated"/>. No event has a text for the page of an older version, but after
	/// "events.dropped" it asks for its profiles again, and it shows why it didn't get one. It loses nothing by that.
	/// </summary>
	private void SayUpdatedSoon()
	{
		var clock = Services.Clock;
		if (Push is not { } push || _UpdatedAt is { } at && clock.GetElapsedTime(at) < _OldPageAgain)
		{
			return;
		}

		_UpdatedAt = clock.GetTimestamp();
		if (_UpdatedTimer is null)
		{
			_UpdatedTimer = clock.CreateTimer(_ =>
			{
				lock (_Handling)
				{
					_SaysUpdated = true;
				}

				push("""{"type":"events.dropped"}""");
			}, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
			OnClose(_UpdatedTimer.Dispose);
		}

		_UpdatedTimer.Change(_OldPageAfter, Timeout.InfiniteTimeSpan);
	}

	/// <summary>Null if the page gets the profile. It always gets one that it doesn't have yet, because it can't save without.</summary>
	private string? RefuseOldPage(BranchState state, long? id)
	{
		if (!_SaysUpdated || !_Given.ContainsKey(state.Key))
		{
			return null;
		}

		_SaysUpdated = false;
		return Error(id, "hello.protocol", Updated);
	}
}
