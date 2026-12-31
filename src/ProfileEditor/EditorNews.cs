using System.Collections.Immutable;
using System.Net.WebSockets;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// Newer versions of the extensions: a dot on the Profile tab as long as there is one, and one notice for each version.
public partial class Editor
{
	/// <summary>Those that this page has asked the app about already.</summary>
	private readonly HashSet<string> _AskedToTell = new(ProfileIds.Comparer);

	/// <summary>The extensions that can be updated.</summary>
	private ImmutableArray<Extension> Newer => [..(_Work?.Code?.Extensions.Rows).OrEmpty().Where(static row => row.Available is not null)];

	/// <summary>Why there is a dot on the Profile tab. Null if there is none.</summary>
	private string? NewerText => Newer switch
	{
		[] => null,
		[var only] => TextOfNewer(only),
		var several => $"There are newer versions of {several.Length} extensions: {string.Join(", ", several.Select(static row => $"{row.Id} {row.Available}"))}.",
	};

	private static string TextOfNewer(Extension row) => $"{row.Id} {row.Available} is available.";

	/// <summary>
	/// Only while somebody is at this window: it is said once, and nothing should come up while the user is in a game.
	/// </summary>
	private async Task TellNewerAsync()
	{
		if (!_IsInFront || _Work?.Code is not { } code)
		{
			return;
		}

		foreach (var row in Newer)
		{
			if (!_AskedToTell.Add($"{row.Id} {row.Available}"))
			{
				continue;
			}

			try
			{
				if (await code.Extensions.TellAsync(row))
				{
					ShowNewer(row);
				}
			}
			catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
			{
				// The dot still says it.
			}
		}
	}

	/// <summary>Undo takes back an update of this profile, but the list for all profiles is in none, so that has a button.</summary>
	private void ShowUpdated(Workspace work, ExtensionUpdated updated)
	{
		var (row, version) = (updated.Before, updated.Version);
		var back = new NoticeAction($"Back to {row.Version}", $"Use {row.Version} again{(row.IsGlobal ? " in all profiles" : null)}.", () => work.Code!.Extensions.PinAsync(row, row.Version!))
		{
			Name = $"Go back to {row.Id} {row.Version}", Closes = true,
		};
		var about = $"updated.{row.Id}";
		if (updated.IsBuilt)
		{
			_Notices.Show(NoticeKind.Done, $"{row.Id} is {version} now{(row.IsGlobal ? ", for all profiles" : null)}.", about, row.IsGlobal ? [back] : []);
		}
		else
		{
			var show = new NoticeAction("Show", "Open the list of what is to fix.", _App.ShowProblems) { Name = $"Show why {row.Id} can’t be built" };
			_Notices.Show(NoticeKind.Bad, $"{row.Id} {version} can’t be built.", about, show, back).IsStillTrue = () =>
				_Work != work || work.Code?.Extensions.Find(row.Id)?.Version is not { } now || ProfileIds.Comparer.Equals(now, version) && work.Custom is not { Status: CustomBuildStatus.Ok, Newer: null };
		}

		StateHasChanged();
	}

	private void ShowNewer(Extension row)
	{
		_Notices.Show(NoticeKind.Ask, TextOfNewer(row), $"newer.{row.Id}", new NoticeAction("Show", "Open its details in the Profile tab. Nothing changes yet.", () =>
		{
			(_ShowSettings, _ShowProblems) = (false, false);
			Show(EditorTab.Profile);
			PaneSelection.Of(_Work!).SelectExtension(row.Id);
			StateHasChanged();
		}) { Name = $"Show the newer version of {row.Id}", Closes = true }).IsStillTrue = () =>
			// Until the list of another profile is there, nobody knows.
			_Work?.Code?.Extensions.Rows is not { } rows || rows.Any(now => ProfileIds.Comparer.Equals(now.Id, row.Id) && now.Available == row.Available);
		StateHasChanged();
	}
}
