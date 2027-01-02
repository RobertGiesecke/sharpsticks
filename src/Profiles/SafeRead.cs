using System.Diagnostics;

namespace SharpSticks.Profiles;

/// <summary>Reads a file that may be replaced at this moment. The app does that with a profile's file at each edit.</summary>
public static class SafeRead
{
	private const int SharingViolation = unchecked((int)0x80070020);

	/// <summary>EAGAIN of Linux, which .NET passes on as it is. Only programs that lock the file are seen there, such as another SharpSticks.</summary>
	private const int LockedOnLinux = 11;

	private static readonly TimeSpan _Wait = TimeSpan.FromMilliseconds(5);

	/// <summary>On a busy PC the one that replaces the file can be stopped in the middle of it, until it is its turn again.</summary>
	private static readonly TimeSpan _Limit = TimeSpan.FromSeconds(1);

	/// <summary>
	/// A file that another program replaces can be missing for a moment. For one that this process replaces, see
	/// <see cref="FileReplacements"/>.
	/// </summary>
	private static readonly TimeSpan _Gap = TimeSpan.FromMilliseconds(100);

	/// <summary>Somebody else has the file open. It is there, and most likely can be read again in a moment.</summary>
	public static bool IsInUse(IOException exception) => exception.HResult == (OperatingSystem.IsLinux() ? LockedOnLinux : SharingViolation);

	/// <summary>
	/// Whoever moves another file over this one has it open for deleting for a moment, and Windows only lets those read it then who
	/// allow that. Others can have it for themselves, such as a virus scanner, which is over in a moment.
	/// </summary>
	/// <exception cref="IOException">It can't be read, or somebody keeps it for longer.</exception>
	/// <exception cref="UnauthorizedAccessException">As above.</exception>
	public static string Text(string path) => Text(path, Thread.Sleep);

	/// <param name="wait">Lets this time pass after each time it couldn't be read.</param>
	/// <param name="read">Reads it without waiting. Null for <see cref="TextAtOnce"/>.</param>
	internal static string Text(string path, Action<TimeSpan> wait, Func<string, string>? read = null)
	{
		var search = new Search(path, _Gap);
		while (true)
		{
			try
			{
				return ReadNow(path, wait, read);
			}
			catch (FileNotFoundException) when (search.GoesOn())
			{
				wait(_Wait);
			}
		}
	}

	/// <summary>
	/// The text of a file that may not have been written yet. Whoever goes on without it and saves that later would lose what is in it,
	/// so null is only the answer if it really isn't there. One that was never there takes no time.
	/// </summary>
	/// <returns>Null if there is none.</returns>
	/// <exception cref="IOException">It can't be read, or another process is replacing it and doesn't come to an end.</exception>
	/// <exception cref="UnauthorizedAccessException">As above.</exception>
	public static string? TextOrNull(string path) => TextOrNull(path, Thread.Sleep);

	/// <param name="wait">Lets this time pass after each time it couldn't be read.</param>
	/// <param name="read">Reads it without waiting. Null for <see cref="TextAtOnce"/>.</param>
	internal static string? TextOrNull(string path, Action<TimeSpan> wait, Func<string, string>? read = null)
	{
		var search = new Search(path, TimeSpan.Zero);
		while (true)
		{
			// Asked first: most of these files are missing for long, and an exception each time takes longer.
			if (File.Exists(path))
			{
				try
				{
					return ReadNow(path, wait, read);
				}
				catch (FileNotFoundException)
				{
				}
			}

			if (!search.GoesOn())
			{
				return FileReplacements.IsUnderwayElsewhere(path) ? throw new IOException($"{path} is being replaced, and that takes too long.") : null;
			}

			if (search.IsReplaced)
			{
				wait(_Wait);
			}
		}
	}

	/// <summary>The same without waiting for whoever has the file, for one that somebody keeps.</summary>
	/// <exception cref="IOException">It can't be read.</exception>
	/// <exception cref="UnauthorizedAccessException">As above.</exception>
	public static string TextAtOnce(string path)
	{
		using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 1);
		using var reader = new StreamReader(stream);
		return reader.ReadToEnd();
	}

	private static string ReadNow(string path, Action<TimeSpan> wait, Func<string, string>? read)
	{
		var start = Stopwatch.GetTimestamp();
		while (true)
		{
			try
			{
				return read is null ? TextAtOnce(path) : read(path);
			}
			catch (IOException exception) when (IsInUse(exception) && Stopwatch.GetElapsedTime(start) < _Limit)
			{
				wait(_Wait);
			}
		}
	}

	/// <summary>Whether a file is there, also while it is replaced. That one is gone is only known after a moment.</summary>
	public static bool Exists(string path) => Exists(path, Thread.Sleep);

	/// <param name="wait">Lets this time pass after each time it wasn't there.</param>
	internal static bool Exists(string path, Action<TimeSpan> wait)
	{
		var search = new Search(path, _Gap);
		while (!File.Exists(path) && !FileReplacements.IsUnderway(path))
		{
			if (!search.GoesOn())
			{
				return false;
			}

			wait(_Wait);
		}

		return true;
	}

	/// <summary>Decides for how long a file that isn't there is looked for.</summary>
	/// <param name="gap">How long it may be missing without a sign that the app replaces it.</param>
	private struct Search(string path, TimeSpan gap)
	{
		private long? _MissingSince;

		/// <summary>The last look has found a sign of that.</summary>
		public bool IsReplaced { get; private set; }

		/// <summary>After each time it wasn't there. When the replacement seems to be over, it is always looked for once more.</summary>
		public bool GoesOn()
		{
			IsReplaced = FileReplacements.IsUnderway(path) || FileReplacements.IsSoonOverElsewhere(path);
			if (IsReplaced)
			{
				_MissingSince = null;
				return true;
			}

			if (_MissingSince is { } since)
			{
				return Stopwatch.GetElapsedTime(since) < gap;
			}

			_MissingSince = Stopwatch.GetTimestamp();
			return true;
		}
	}
}