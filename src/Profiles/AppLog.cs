using System.Text;

namespace SharpSticks.Profiles;

/// <summary>One thing that the app or a profile has said.</summary>
/// <param name="At">When it said it last.</param>
/// <param name="Source">The name of the profile. Null for the app itself.</param>
/// <param name="Text">In one or more lines, without keys, passphrases and the user's folders.</param>
/// <param name="Times">How often it was said in a row.</param>
public sealed record LogEntry(DateTimeOffset At, string? Source, string Text, int Times = 1);

/// <summary>
/// What the app and the running profile have said since the app was started, for the page "Log". Only the last entries are kept, in
/// memory: there is no file that grows. What must not leave this PC is taken out before an entry is kept, because people
/// copy the log to ask others for help.
/// </summary>
/// <param name="clock">For the time of an entry.</param>
public sealed class AppLog(TimeProvider? clock = null)
{
	/// <summary>How many entries are kept.</summary>
	public const int Capacity = 500;

	/// <summary>A longer text is cut. Some errors of builds have pages.</summary>
	public const int LongestText = 4000;

	private readonly TimeProvider _Clock = clock ?? TimeProvider.System;
	private readonly Lock _Gate = new();
	private readonly LogEntry?[] _Entries = new LogEntry?[Capacity];
	private long _Count;

	/// <summary>The keys and passphrases that there are. Asked for each entry, so it has to be fast. None of them is ever kept.</summary>
	public Func<IEnumerable<string>>? Secrets { get; set; }

	/// <summary>Folders of this PC, and what stands for each of them. The first one that fits counts.</summary>
	public ImmutableArray<(string Folder, string Shown)> Folders { get; init; } = LogText.FoldersHere();

	/// <summary>Raised on any thread, outside of any lock.</summary>
	public event Action? Changed;

	/// <summary>How many entries had to make room for newer ones.</summary>
	public long Dropped
	{
		get
		{
			lock (_Gate)
			{
				return Math.Max(0, _Count - Capacity);
			}
		}
	}

	/// <param name="source">The name of the profile. Null for the app itself.</param>
	/// <param name="text">As it was said. Nothing but white space is no entry.</param>
	public void Add(string? source, string text)
	{
		var clean = LogText.Clean(text, Secrets?.Invoke() ?? [], Folders);
		if (clean.Length == 0)
		{
			return;
		}

		clean = clean.Length > LongestText ? $"{clean[..LongestText]}…" : clean;
		var now = _Clock.GetLocalNow();
		lock (_Gate)
		{
			ref var last = ref _Entries[(int)((_Count + Capacity - 1) % Capacity)];
			if (_Count > 0 && last is not null && last.Text == clean && last.Source == source)
			{
				// Something that fails again and again must not push everything else out.
				last = last with { At = now, Times = last.Times + 1 };
			}
			else
			{
				_Entries[(int)(_Count++ % Capacity)] = new(now, source, clean);
			}
		}

		Changed?.Invoke();
	}

	/// <summary>All that are kept, the oldest one first.</summary>
	public ImmutableArray<LogEntry> Read()
	{
		lock (_Gate)
		{
			var kept = (int)Math.Min(_Count, Capacity);
			var entries = ImmutableArray.CreateBuilder<LogEntry>(kept);
			for (var number = _Count - kept; number < _Count; number++)
			{
				entries.Add(_Entries[(int)(number % Capacity)]!);
			}

			return entries.MoveToImmutable();
		}
	}
}

/// <summary>Takes out of a text what is nobody else's business.</summary>
public static class LogText
{
	/// <summary>Stands for a key or a passphrase.</summary>
	public const string Hidden = "•••";

	/// <summary>The user's folder, with the folder for temporary files first because it is usually inside.</summary>
	public static ImmutableArray<(string Folder, string Shown)> FoldersHere()
	{
		var folders = ImmutableArray.CreateBuilder<(string, string)>();
		foreach (var (folder, shown) in (ReadOnlySpan<(string, string)>)
		         [(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), "(temp)"), (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~")])
		{
			if (folder.Length > 3)
			{
				folders.Add((folder, shown));
			}
		}

		return folders.ToImmutable();
	}

	public static string Clean(string text, IEnumerable<string> secrets, ImmutableArray<(string Folder, string Shown)> folders)
	{
		// The longest first, or what is left of one that contains another would give it away.
		foreach (var secret in secrets.Where(static secret => !string.IsNullOrWhiteSpace(secret)).Distinct().OrderByDescending(static secret => secret.Length))
		{
			text = text.Replace(secret, Hidden, StringComparison.Ordinal);
			if (Uri.EscapeDataString(secret) is var escaped && escaped != secret)
			{
				text = text.Replace(escaped, Hidden, StringComparison.OrdinalIgnoreCase);
			}
		}

		foreach (var (folder, shown) in folders)
		{
			// As the system writes it, as in an address, and as in JSON.
			foreach (var spelling in new[] { folder, folder.Replace('\\', '/'), folder.Replace("\\", "\\\\") }.Distinct())
			{
				text = ReplaceFolder(text, spelling, shown);
			}
		}

		return WithoutControls(text);
	}

	/// <summary>Only the whole folder: the one of "Rob" is not the beginning of that of "Robert".</summary>
	private static string ReplaceFolder(string text, string folder, string shown)
	{
		for (var from = 0; text.IndexOf(folder, from, StringComparison.OrdinalIgnoreCase) is >= 0 and var at;)
		{
			var end = at + folder.Length;
			if (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '-'))
			{
				from = end;
				continue;
			}

			text = string.Concat(text.AsSpan(0, at), shown, text.AsSpan(end));
			from = at + shown.Length;
		}

		return text;
	}

	/// <summary>Keeps line breaks. Colors for a terminal go with their whole code.</summary>
	private static string WithoutControls(string text)
	{
		text = text.ReplaceLineEndings("\n").Trim();
		if (!text.AsSpan().ContainsAnyInRange('\0', '\t') && !text.AsSpan().ContainsAnyInRange('\v', '\x1f'))
		{
			return text;
		}

		var clean = new StringBuilder(text.Length);
		for (var index = 0; index < text.Length; index++)
		{
			var letter = text[index];
			if (letter == '\x1b' && index + 1 < text.Length && text[index + 1] == '[')
			{
				for (index += 2; index < text.Length && text[index] is < '@' or > '~'; index++)
				{
				}
			}
			else if (letter == '\t')
			{
				clean.Append(' ');
			}
			else if (letter == '\n' || !char.IsControl(letter))
			{
				clean.Append(letter);
			}
		}

		return clean.ToString().Trim();
	}
}