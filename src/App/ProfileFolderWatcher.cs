using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Looks at the profile folder a moment after a file in it has changed, so that open editors hear of
/// changes that other programs make, to profiles and to shared device files. What the app writes itself is found to be
/// known already.
/// </summary>
internal sealed class ProfileFolderWatcher : IDisposable
{
	/// <summary>Programs write a file in several steps.</summary>
	private static readonly TimeSpan _Delay = TimeSpan.FromMilliseconds(300);

	/// <summary>Nothing says when somebody lets go of a file, or that nobody goes on writing it.</summary>
	private static readonly TimeSpan _NextLook = TimeSpan.FromSeconds(2);

	private readonly FileSystemWatcher _Files;
	private readonly Timer _Changed;

	public ProfileFolderWatcher(ProfileCatalog catalog, IProfileStore store, EditorSessions sessions)
	{
		catalog.EnsureFolder();

		// What is there now is what later changes are compared with.
		sessions.NoticeFiles(store);
		_Changed = new(_ =>
		{
			Look(store, sessions);
			LookAgain(store);
		});
		_Files = new(catalog.Folder, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
		_Files.Changed += (_, _) => Wait();
		_Files.Created += (_, _) => Wait();
		_Files.Deleted += (_, _) => Wait();
		_Files.Renamed += (_, _) => Wait();
		// Too much at once, as when a whole folder is replaced.
		_Files.Error += (_, _) => Wait();
		_Files.EnableRaisingEvents = true;
		LookAgain(store);
	}

	private void LookAgain(IProfileStore store)
	{
		if (store.HasToLookAgain)
		{
			Wait(_NextLook);
		}
	}

	private void Wait() => Wait(_Delay);

	private void Wait(TimeSpan delay)
	{
		try
		{
			_Changed.Change(delay, Timeout.InfiniteTimeSpan);
		}
		catch (ObjectDisposedException)
		{
			// The app ends.
		}
	}

	private static void Look(IProfileStore store, EditorSessions sessions)
	{
		try
		{
			sessions.NoticeFiles(store);
		}
		// This is a timer: an exception would end the app. The next change finds what this one missed.
		catch (Exception exception)
		{
			Console.Error.WriteLine($"Can't look for changed profiles: {exception.Message}");
		}
	}

	public void Dispose()
	{
		_Files.Dispose();
		_Changed.Dispose();
	}
}
