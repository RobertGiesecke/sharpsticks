using System.Collections.Immutable;

namespace SharpSticks.ProfileEditor;

public enum NoticeKind
{
	/// <summary>Something has happened and nothing is left to do. Only these go away by themselves.</summary>
	Done,

	/// <summary>Something doesn't work. It stays until it is closed or replaced.</summary>
	Bad,

	/// <summary>The user has to decide something. It stays like <see cref="Bad"/>.</summary>
	Ask,
}

/// <summary>A button of a notice.</summary>
/// <param name="Label">What it says.</param>
/// <param name="Tip">Its tooltip.</param>
/// <param name="Run">What it does.</param>
public sealed record NoticeAction(string Label, string Tip, Func<Task> Run)
{
	/// <summary>The name of the action in the search. Null: the label.</summary>
	public string? Name { get; init; }

	/// <summary>Whether the notice goes away when the button is clicked.</summary>
	public bool Closes { get; init; }

	public NoticeAction(string label, string tip, Action run) : this(label, tip, () =>
	{
		run();
		return Task.CompletedTask;
	})
	{
	}
}

/// <summary>One message at the bottom right of the page.</summary>
public sealed class Notice
{
	internal Notice(long key, string? about, NoticeKind kind, string text, ImmutableArray<NoticeAction> actions)
	{
		(Key, About, Kind, Text, Actions) = (key, about, kind, text, actions);
	}

	/// <summary>Never used twice, so that a list of them keeps its elements.</summary>
	public long Key { get; }

	/// <summary>What it is about, such as a device. A newer notice about the same thing takes its place.</summary>
	public string? About { get; }

	public NoticeKind Kind { get; }
	public string Text { get; }

	/// <summary>What else there is to know, as the tooltip of the text. A notice lies over the details, so its text is short.</summary>
	public string? Tip { get; init; }
	public ImmutableArray<NoticeAction> Actions { get; }

	/// <summary>What is another now in the one thing that the text is about, in lines of their own below it.</summary>
	public ImmutableArray<ChangedSetting> Changes { get; init; } = [];

	/// <summary>
	/// For a text that says how something is now: whether it still is. The page asks after everything that happens, see
	/// <see cref="Notices.DropOutdated"/>. Null for a text about something that has happened, which stays true.
	/// </summary>
	public Func<bool>? IsStillTrue { get; set; }

	internal CancellationTokenSource? Leaving { get; set; }

	/// <summary>What keeps it from leaving now.</summary>
	internal NoticeHold Holds { get; set; }
}

/// <summary>What is on a notice.</summary>
[Flags]
public enum NoticeHold
{
	None = 0,
	Pointer = 1,
	Focus = 2,
}

/// <summary>
/// The messages about things that happened: a device was lost or is back, something was applied elsewhere, a command
/// failed, something can be undone. They stack at the bottom right, the newest last. Lasting states are not for here:
/// they belong into the header, with their action beside them.
/// </summary>
public sealed class Notices(TimeProvider? time = null) : IDisposable
{
	/// <summary>How long a <see cref="NoticeKind.Done"/> notice stays.</summary>
	public static readonly TimeSpan Stay = TimeSpan.FromSeconds(8);

	private readonly TimeProvider _Time = time ?? TimeProvider.System;
	private readonly List<Notice> _Items = [];
	private long _LastKey;

	public IReadOnlyList<Notice> Items => _Items;

	/// <summary>On the thread that changed them, which is the page's own.</summary>
	public event Action? Changed;

	/// <param name="kind">What it is. See <see cref="NoticeKind"/>.</param>
	/// <param name="text">Whole sentences.</param>
	/// <param name="about">See <see cref="Notice.About"/>.</param>
	/// <param name="actions">Its buttons, before the one that closes it.</param>
	public Notice Show(NoticeKind kind, string text, string? about = null, params ReadOnlySpan<NoticeAction> actions) => Show(kind, text, about, null, [..actions]);

	/// <param name="kind">What it is. See <see cref="NoticeKind"/>.</param>
	/// <param name="text">Whole sentences, as few as say what happened.</param>
	/// <param name="about">See <see cref="Notice.About"/>.</param>
	/// <param name="tip">See <see cref="Notice.Tip"/>.</param>
	/// <param name="actions">Its buttons, before the one that closes it.</param>
	/// <param name="changes">See <see cref="Notice.Changes"/>.</param>
	public Notice Show(NoticeKind kind, string text, string? about, string? tip, ImmutableArray<NoticeAction> actions, ImmutableArray<ChangedSetting> changes = default)
	{
		// It keeps its element, so the focus isn't lost and what is on it still holds it.
		var before = about is null ? null : _Items.FindLast(item => item.About == about);
		if (about is not null)
		{
			Remove(item => item.About == about);
		}

		var notice = new Notice(before?.Key ?? ++_LastKey, about, kind, text, actions) { Tip = tip, Changes = changes.OrEmpty(), Holds = before?.Holds ?? NoticeHold.None };
		_Items.Add(notice);
		if (notice.Holds == NoticeHold.None)
		{
			LeaveLater(notice);
		}

		Changed?.Invoke();
		return notice;
	}

	public void Dismiss(Notice notice)
	{
		if (Remove(item => item == notice))
		{
			Changed?.Invoke();
		}
	}

	/// <summary>Closes every notice that says what isn't so anymore, whichever way that has changed.</summary>
	public void DropOutdated()
	{
		if (Remove(static item => item.IsStillTrue?.Invoke() == false))
		{
			Changed?.Invoke();
		}
	}

	/// <summary>Closes every notice about this.</summary>
	public void Dismiss(string about)
	{
		if (Remove(item => item.About == about))
		{
			Changed?.Invoke();
		}
	}

	/// <summary>While the pointer or the focus is on a notice, it doesn't go away under it.</summary>
	public void Hold(Notice notice, NoticeHold by = NoticeHold.Pointer)
	{
		notice.Holds |= by;
		notice.Leaving?.Cancel();
		notice.Leaving = null;
	}

	/// <summary>The pointer or the focus has left. The time starts again when both have.</summary>
	public void Release(Notice notice, NoticeHold by = NoticeHold.Pointer)
	{
		notice.Holds &= ~by;
		if (_Items.Contains(notice) && notice is { Leaving: null, Holds: NoticeHold.None })
		{
			LeaveLater(notice);
		}
	}

	private void LeaveLater(Notice notice)
	{
		if (notice.Kind != NoticeKind.Done)
		{
			return;
		}

		var leaving = notice.Leaving = new();
		_ = LeaveAsync();

		async Task LeaveAsync()
		{
			try
			{
				await Task.Delay(Stay, _Time, leaving.Token);
			}
			catch (OperationCanceledException)
			{
				return;
			}

			Dismiss(notice);
		}
	}

	private bool Remove(Predicate<Notice> match)
	{
		foreach (var item in _Items.FindAll(match))
		{
			item.Leaving?.Cancel();
			item.Leaving = null;
		}

		return _Items.RemoveAll(match) > 0;
	}

	public void Dispose() => Remove(static _ => true);
}
