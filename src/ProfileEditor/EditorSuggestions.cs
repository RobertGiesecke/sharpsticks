using System.Collections.Immutable;
using System.Net.WebSockets;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// An extension that fits a connected device is said once, and then only stands in the row of that device.
public partial class Editor
{
	/// <summary>Those that this page has asked the app about already.</summary>
	private readonly HashSet<string> _AskedToSuggest = new(ProfileIds.Comparer);

	/// <summary>As for newer versions: only while somebody is at this window.</summary>
	private async Task TellSuggestedAsync()
	{
		if (!_IsInFront || _Work is not { Code: { } code } work || code.Extensions.Rows is null)
		{
			return;
		}

		foreach (var (name, key, device) in Connected(work))
		{
			// Only the best one. The others are in the row too.
			if (code.Extensions.Suggestions.For(device) is not [var package, ..] || !_AskedToSuggest.Add(package.Id))
			{
				continue;
			}

			try
			{
				if (await code.Extensions.TellSuggestedAsync(package.Id) && _Work == work)
				{
					ShowSuggested(work, name, key, device, package.Id);
				}
			}
			catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
			{
				// The row still says it.
			}
		}
	}

	/// <summary>The connected devices of the profile, and then the others that it doesn't ignore. Each with its key in the Devices tab.</summary>
	private static ImmutableArray<(string Name, string Key, ConnectedDevice Device)> Connected(Workspace work)
	{
		var view = DevicesView.Of(work);
		return
		[
			..view.Devices.Where(device => view.StateOf(device.Key) == DeviceState.Connected).Select(device => (Name: device.Value.Name ?? device.Key, Key: PlaceText.DeviceKey(device.Key), Device: view.Current(device.Key)))
				.Where(static device => device.Device is not null).Select(static device => (device.Name, device.Key, device.Device!)),
			..OtherDevices.Of(work).Select(static match => (OtherDevices.NameOf(match), DevicesChoices.HardwareKey(match.Current!), match.Current!)),
		];
	}

	private void ShowSuggested(Workspace work, string name, string key, ConnectedDevice device, string packageId)
	{
		_Notices.Show(NoticeKind.Ask, $"There is an extension for {name}: {packageId}", $"suggested.{packageId}", new NoticeAction("Show", "Open the device in the Devices tab. Nothing is added yet.",
			() => _ = GoAsync(PlaceOf(work, EditorTab.Devices) with { Tab = EditorTab.Devices, Device = key })) { Name = $"Show the extension for {name}", Closes = true }).IsStillTrue = () =>
			_Work == work && work.Code!.Extensions.Suggestions.For(device).Any(package => ProfileIds.Comparer.Equals(package.Id, packageId));
		StateHasChanged();
	}
}
