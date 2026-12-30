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

	private static bool IsFile(string? one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

	private const string OwnDevices = "ownDevices";

	/// <summary>
	/// Another branch, or an older version, can have its devices itself although the profile followed the library until now. That
	/// is said once, because names, groups and pictures of the library are missing then.
	/// </summary>
	/// <param name="before">What this window showed until now. Null if that was another profile.</param>
	private void SayOwnDevices(ProfileDocument? before)
	{
		// What it said may have been about the branch before.
		_Notices.Dismiss(OwnDevices);
		if (before is null || !LibraryEdits.Follows(before) || !LibraryEdits.HasOnlyOwn(_Work!.Document))
		{
			return;
		}

		var work = _Work;
		_Notices.Show(NoticeKind.Done, $"“{BranchName(OpenProfile, work.Branch)}” has its own devices and doesn’t follow the library.", OwnDevices,
			new NoticeAction("Show", "Open the Devices tab.", () =>
			{
				Show(EditorTab.Devices);
				StateHasChanged();
			}) { Name = "Show the devices of this branch", Closes = true }).IsStillTrue = () => work == _Work && LibraryEdits.HasOnlyOwn(work.Document);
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

	/// <exception cref="HostException">The app refused the request, or doesn't answer.</exception>
	private async Task LoadDeviceFilesAsync() => Shared.Load(await AskInTimeAsync("deviceFiles.get"));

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

	/// <summary>See <see cref="LibraryEdits.ChangedRoutesAsync"/>. Also null if nobody knows.</summary>
	private async Task<string?> ChangedRoutesAsync(Workspace work, SharedDeviceFile file, DeviceFileDocument document)
	{
		try
		{
			return await LibraryEdits.ChangedRoutesAsync(AskInTimeAsync, work, file.Name, file.Devices!, document);
		}
		catch (HostException)
		{
			return null;
		}
	}

	/// <summary>Where the axes of the library rested, up to now, as long as only this page has changed it.</summary>
	private readonly List<string> _RestsBefore = [];

	/// <summary>Whether other profiles become what they were before, as after Undo. Then nothing of them is different.</summary>
	private bool IsWayBack(string before, string after)
	{
		if (_RestsBefore is not [.., var last] || last != before)
		{
			_RestsBefore.Clear();
			_RestsBefore.Add(before);
		}

		var at = _RestsBefore.IndexOf(after);
		if (at < 0)
		{
			_RestsBefore.Add(after);
			return false;
		}

		_RestsBefore.RemoveRange(at + 1, _RestsBefore.Count - at - 1);
		return true;
	}

	/// <summary>Writes the devices to their file if they were changed here. The file is saved before the profile.</summary>
	/// <returns>
	/// Not saved if the profile has to wait: the file could not be written, or is another one by now. With the reason if the
	/// app refuses it.
	/// </returns>
	private async Task<(bool IsSaved, string? Refusal)> SaveDevicesAsync(Workspace work)
	{
		if (Shared.HasUnanswered(work))
		{
			// Whether the app has what it was sent last shows in the file.
			await LoadDeviceFilesAsync();
			FollowDevices(work);
			Shared.ForgetUnanswered(work);
		}

		FollowDevices(work);
		if (Shared.ToSave(work) is not var (file, document))
		{
			return (true, null);
		}

		// The app may have it or not, unless it says so.
		var isSent = false;
		try
		{
			_Underway = (work, work.Document);

			// Asked before the file is another one, and said when it is.
			var routes = await ChangedRoutesAsync(work, file, document);
			isSent = !IsLost;
			var reply = await AskInTimeAsync("deviceFile.save", json =>
			{
				json.WriteString("name", file.Name);
				json.WriteNumber("baseRevision", file.Revision);
				json.WritePropertyName("document");
				json.WriteRawValue(ProfileJson.Write(document));
			});
			Shared.Saved(file.Name, reply.GetProperty("revision").GetInt32(), document);
			isSent = false;
			Shared.Note(work);
			if (_Synced.TryGetValue(work.Key, out var synced) && SharedDevices.Text(synced.Document) == SharedDevices.Text(work.Document))
			{
				// Nothing older waits in the profile itself.
				NoteSaved(work);
			}

			// The notice about the change itself may say it already.
			var rests = LibraryEdits.Rests(document.Devices);
			if (routes is not null && !IsWayBack($"{file.Name}\n{LibraryEdits.Rests(file.Devices)}", $"{file.Name}\n{rests}") && work.Notice?.Text.Contains(routes, StringComparison.Ordinal) != true)
			{
				_Notices.Show(NoticeKind.Done, routes, "deviceFile.routes").IsStillTrue = () =>
					LibraryEdits.Rests((IsFile(work.Document.DeviceFile, file.Name) ? work.Document.Followed?.Library : null) ?? Shared.Find(file.Name)?.Devices) == rests;
			}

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
			isSent = false;
			await LoadDeviceFilesAsync();
			FollowDevices(work);
			SaveDraftSoon();
			return (false, null);
		}
		catch (HostException exception) when (exception.Code != HostConnection.ClosedCode)
		{
			isSent = false;
			return (false, $"The device settings can’t be saved to {file.Name}: {exception.Message}");
		}
		finally
		{
			if (isSent)
			{
				Shared.NoteUnanswered(work, file.Name, document.Devices!);
			}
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
