using System.Collections.Immutable;
using System.Net.WebSockets;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// An extension that fits a connected device is said once, and then only stands where that device is shown.
public partial class Editor
{
	private const string SuggestedNotice = "suggested";

	/// <summary>A connected device, and the best extension for it.</summary>
	private sealed record SuggestedDevice(string Name, string Key, ConnectedDevice Device, string Package);

	/// <summary>Those that this page has asked the app about already.</summary>
	private readonly HashSet<string> _AskedToSuggest = new(ProfileIds.Comparer);

	/// <summary>The notice that was shown last, which may be closed by now.</summary>
	private (Notice Shown, Workspace Work, ImmutableArray<SuggestedDevice> Devices)? _Suggested;

	/// <summary>As for newer versions: only while somebody is at this window.</summary>
	private async Task TellSuggestedAsync()
	{
		if (!_IsInFront || _Work is not { Code: { } code } work || code.Extensions.Rows is null)
		{
			return;
		}

		var news = ImmutableArray.CreateBuilder<SuggestedDevice>();
		// Only the best one of each device. The others are shown with it.
		foreach (var devices in ExtensionFits.Connected(work).SelectMany(device => code.Extensions.Suggestions.For(device.Device).Take(1).Select(package => new SuggestedDevice(device.Name, device.Key, device.Device, package.Id)))
			.GroupBy(static device => device.Package, ProfileIds.Comparer).ToArray())
		{
			if (!_AskedToSuggest.Add(devices.Key))
			{
				continue;
			}

			try
			{
				if (await code.Extensions.TellSuggestedAsync(devices.Key))
				{
					news.AddRange(devices);
				}
			}
			catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
			{
				// It still stands where the device is shown.
			}
		}

		if (news.Count > 0 && _Work == work)
		{
			ShowSuggested(work, news.ToImmutable());
		}
	}

	private void ShowSuggested(Workspace work, ImmutableArray<SuggestedDevice> devices)
	{
		if (_Suggested is var (shown, of, before) && of == work && _Notices.Items.Contains(shown))
		{
			// One notice for all of them.
			devices = [..before.Where(device => !devices.Any(other => other.Key == device.Key)), ..devices];
		}

		var suggestions = () => work.Code!.Extensions.Suggestions;
		var only = devices.Length == 1 ? devices[0] : null;
		var text = only is not null ? $"There is an extension for {only.Name}: {only.Package}"
			: devices.DistinctBy(static device => device.Package, ProfileIds.Comparer).Count() == 1 ? $"There is an extension for {devices.Length} of your devices: {devices[0].Package}"
			: $"There are extensions for {devices.Length} of your devices.";
		var notice = _Notices.Show(NoticeKind.Ask, text, SuggestedNotice, new NoticeAction("Show", "Open “Add extension”, where they stand first. Nothing is added yet.",
			() => _Asker.Open(only is not null ? ExtensionPages.AddFor(work, only.Name, suggestions().For(only.Device)) : ExtensionPages.AddFor(work, devices.Select(static device => device.Device)), $"tab-{_Tab.ToString().ToLowerInvariant()}"))
		{
			Name = only is not null ? $"Show the extension for {only.Name}" : "Show the extensions for your devices", Closes = true,
		});
		notice.IsStillTrue = () => _Work == work && (only is not null ? suggestions().For(only.Device).Any(package => ProfileIds.Comparer.Equals(package.Id, only.Package)) : devices.All(device => !suggestions().For(device.Device).IsEmpty));
		_Suggested = (notice, work, devices);
		StateHasChanged();
	}
}
