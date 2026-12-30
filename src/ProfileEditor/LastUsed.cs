using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Which of some inputs was used last: a button while it is held, an axis while it moves, and both for a moment after that. A button goes
/// before an axis, so that a stick that moves along doesn't push it away.
/// </summary>
public sealed class LastUsed(TimeProvider clock)
{
	/// <summary>How long it stays after it was let go.</summary>
	public static readonly TimeSpan StaysFor = TimeSpan.FromSeconds(2);

	/// <summary>As "Listen" has it. The values go from -1 to 1.</summary>
	private const double Clearly = 2.0 * ListenDetector.MinTravel;

	// A button as it was, an axis where it counted last.
	private readonly Dictionary<string, double> _Seen = [];
	private bool _IsAxis;
	private bool _IsHeld;
	private long _At;

	/// <summary>Null if none was used lately.</summary>
	public string? Key { get; private set; }

	/// <summary>How long it still stays if nothing happens. Null while it is held, and without one.</summary>
	public TimeSpan? Left => Key is null || _IsHeld ? null : StaysFor - clock.GetElapsedTime(_At);

	/// <summary>Forgets one whose time is over, or that nobody asks about anymore. Before the values are read.</summary>
	public void Begin(ImmutableArray<string> keys)
	{
		if (Key is { } key && (Left <= TimeSpan.Zero || !keys.Contains(key)))
		{
			Key = null;
		}
	}

	/// <param name="key"><see cref="LiveControl.Key"/></param>
	/// <param name="isAxis">It has a position. Otherwise it is pressed or not.</param>
	/// <param name="value">Null while it can't be read.</param>
	public void Read(string key, bool isAxis, double? value)
	{
		if (value is not { } now)
		{
			_Seen.Remove(key);
			LetGo(key);
			return;
		}

		var isKnown = _Seen.TryGetValue(key, out var before);
		if (isAxis)
		{
			if (isKnown && Math.Abs(now - before) <= Clearly)
			{
				return;
			}

			_Seen[key] = now;
			if (isKnown && (Key is null || _IsAxis))
			{
				(Key, _IsAxis, _IsHeld, _At) = (key, true, false, clock.GetTimestamp());
			}

			return;
		}

		_Seen[key] = now;
		if (now == 0.0)
		{
			LetGo(key);
		}
		else if (before == 0.0)
		{
			(Key, _IsAxis, _IsHeld) = (key, false, true);
		}
	}

	private void LetGo(string key)
	{
		if (_IsHeld && Key == key)
		{
			(_IsHeld, _At) = (false, clock.GetTimestamp());
		}
	}
}
