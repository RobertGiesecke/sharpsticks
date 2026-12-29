using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// The device library (SharedDevices.cs). A workspace whose profile follows one has it in its document. What is changed
// there is written to the library's file before the profile is saved, and what others do to the file comes in without being
// a step for undo. A file has no drafts: while the profile runs, the new devices wait for Apply only in so far as the game
// goes on with the old ones.
public partial class Editor
{
	private const string DeviceFileStale = "deviceFile.stale";

	private SharedDevices Shared => SharedDevices.Current;
	private bool _IsFollowingDevices;

	private const string ChangesKey = "sharpsticks.deviceChanges";

	/// <summary>Where changes of a device go is remembered on this PC. It starts at the library.</summary>
	private void RememberChangesGoTo()
	{
		Shared.GoesToLibrary = ((IJSInProcessRuntime)Js).Invoke<string?>("localStorage.getItem", ChangesKey) != "profile";
		var known = Shared.GoesToLibrary;
		Shared.Changed += OnShared;
		_StopsListening = () => Shared.Changed -= OnShared;

		void OnShared()
		{
			if (known == Shared.GoesToLibrary)
			{
				return;
			}

			known = Shared.GoesToLibrary;
			((IJSInProcessRuntime)Js).InvokeVoid("localStorage.setItem", ChangesKey, known ? "library" : "profile");

			// Many places say it: the details of a device and of an input, the row above the pictures, and every field of a name.
			InvokeAsync(StateHasChanged);
		}
	}

	private Action? _StopsListening;

	private void ListenToDeviceFiles(HostConnection host)
	{
		RememberChangesGoTo();
		host.On("deviceFile.changed", message =>
		{
			var by = message.GetProperty("by").ValueKind == JsonValueKind.Null;
			var file = Shared.Take(message);
			_ = FollowDevicesAsync(by ? file.Name : null);
		});

		// Which profiles use a file changes with the profiles, and the file knows nothing of it.
		host.On("profile.changed", message => { _ = LoadUsersSoonAsync(); });
		host.On("profiles.changed", message => { _ = LoadUsersSoonAsync(); });
	}

	private bool _IsLoadingUsers;

	private async Task LoadUsersSoonAsync()
	{
		if (_IsLoadingUsers || !Shared.Files.Any())
		{
			return;
		}

		_IsLoadingUsers = true;
		try
		{
			// Several of these come together.
			await Task.Delay(TimeSpan.FromMilliseconds(300), Clock);
			_IsLoadingUsers = false;
			await LoadDeviceFilesAsync();
			_ = FollowDevicesAsync();
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// As old as the last change of a file then.
		}
		finally
		{
			_IsLoadingUsers = false;
		}
	}

	/// <exception cref="HostException">The app refused the request.</exception>
	private async Task LoadDeviceFilesAsync() => Shared.Load(await _Host!.AskAsync("deviceFiles.get"));

	private IEnumerable<Workspace> Workspaces => _Work is { } open ? [open, .._Unapplied.Values.Where(work => work != open)] : _Unapplied.Values;

	/// <summary>Whether the game has the profile as this workspace had it applied.</summary>
	private bool Runs(Workspace work) =>
		_Profiles?.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, work.ProfileId)) is { IsRunning: true } profile && profile.Open == work.Branch;

	/// <summary>Takes over what somebody else did to a device file, as soon as nothing here is in the middle of something.</summary>
	/// <param name="outside">The file that another program has changed, to say so.</param>
	private async Task FollowDevicesAsync(string? outside = null)
	{
		if (outside is not null && _Work?.Document.DeviceFile is { } open && string.Equals(open, outside, StringComparison.OrdinalIgnoreCase))
		{
			_Notices.Show(NoticeKind.Done, $"{outside} was changed outside of SharpSticks.", "deviceFile");
		}

		if (_IsFollowingDevices)
		{
			return;
		}

		_IsFollowingDevices = true;
		try
		{
			while (IsBusy || IsHolding)
			{
				await Task.Delay(_Turn, Clock);
			}

			foreach (var work in Workspaces.ToList())
			{
				FollowDevices(work);
			}
		}
		finally
		{
			_IsFollowingDevices = false;
		}

		StateHasChanged();
	}

	private void FollowDevices(Workspace work)
	{
		LibraryNews? news = null;
		if (!Shared.IsLost(work) && (news = Shared.Newer(work)) is null)
		{
			return;
		}

		var hasSynced = _Synced.TryGetValue(work.Key, out var synced);
		var wasSynced = hasSynced && ReferenceEquals(synced.Document, work.Document);

		// What is stored has it too. Only a game that runs goes on with the old one, until Apply.
		work.FollowLibrary(news?.Library, news?.Stored, keepsApplied: Runs(work));
		if (hasSynced)
		{
			_Synced[work.Key] = synced with { Document = wasSynced && news?.IsMerged != true ? work.Document
				: FollowedDevices.IsSameFile(synced.Document, work.Document) ? FollowedDevices.Of(synced.Document, news?.Stored) : synced.Document };
		}

		if (news?.IsMerged == true)
		{
			if (work == _Work)
			{
				SaveDraftSoon();
			}
			else
			{
				_ = SaveDraftAsync(work);
			}
		}
	}
	/// <summary>Writes the devices to their file if they were changed here. The file is saved before the profile.</summary>
	/// <returns>False if the profile has to wait: the file could not be written, or is another one by now.</returns>
	private async Task<bool> SaveDevicesAsync(Workspace work)
	{
		FollowDevices(work);
		if (Shared.ToSave(work) is not var (file, document))
		{
			return true;
		}

		try
		{
			var reply = await _Host!.AskAsync("deviceFile.save", json =>
			{
				json.WriteString("name", file.Name);
				json.WriteNumber("baseRevision", file.Revision);
				json.WritePropertyName("document");
				json.WriteRawValue(ProfileJson.Write(document));
			});
			Shared.Saved(file.Name, reply.GetProperty("revision").GetInt32(), document);
			Shared.Note(work);
			_Notices.Dismiss("deviceFile.save");

			// Other profiles that were open here use the file too.
			foreach (var other in Workspaces.Where(other => other != work).ToList())
			{
				FollowDevices(other);
			}

			// What was changed or taken back while the file was written, so that the profile never comes before its devices.
			return await SaveDevicesAsync(work);
		}
		catch (HostException exception) when (exception.Code == DeviceFileStale)
		{
			// Somebody else was faster. Their state comes together with what was changed here, and is saved then.
			try
			{
				await LoadDeviceFilesAsync();
				FollowDevices(work);
				SaveDraftSoon();
			}
			catch (Exception inner) when (inner is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
			{
				// The next change tries again.
			}

			return false;
		}
		catch (HostException exception)
		{
			_Notices.Show(NoticeKind.Bad, $"The device settings can’t be saved to {file.Name}: {exception.Message}", "deviceFile.save");
			return false;
		}
		catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The connection is gone, which the page says by itself.
			return false;
		}
	}

	/// <summary>
	/// Whether only devices of a shared file were changed, which the profile's own file doesn't have. Then there is
	/// nothing to send for the profile. It counts as stored, unless a game runs it with the old devices.
	/// </summary>
	private bool SettleDevicesOnly(Workspace work)
	{
		if (!_Synced.TryGetValue(work.Key, out var synced) || ReferenceEquals(synced.Document, work.Document)
		    || work.Document.DeviceFile is null || SharedDevices.Text(synced.Document) != SharedDevices.Text(work.Document))
		{
			return false;
		}

		var document = work.Document;
		_Synced[work.Key] = synced with { Document = document };
		if (!Runs(work) && SharedDevices.Text(work.Stored) == SharedDevices.Text(document))
		{
			work.MarkSaved(work.Revision, document);
		}

		StateHasChanged();
		return true;
	}
}
