namespace SharpSticks.ProfileEditor;

/// <summary>
/// The controls that the user has pressed or moved since a picker was opened, newest first. It only looks at
/// how they changed after that: a stick rests a little beside its center, a lever anywhere, and a button can
/// be a switch that is on all the time.
/// </summary>
public sealed class JustUsed
{
	/// <summary>More would push the rest of the list out of view.</summary>
	public const int Most = 5;

	// A tenth of the travel, which goes from -1 to 1.
	private const double Travel = 0.2;

	// An axis has to get that far in this time. Otherwise it drifts.
	private static readonly TimeSpan Within = TimeSpan.FromSeconds(1);

	// By reference: the value is a part of what makes two of these records equal.
	private readonly Dictionary<LiveControl, (double Value, TimeSpan At)> _Before = new(ReferenceEqualityComparer.Instance);
	private readonly List<LiveControl> _Found = [];

	public IReadOnlyList<LiveControl> Found => _Found;

	/// <summary>Looks at the controls once more.</summary>
	/// <param name="controls">Everything that is reported now.</param>
	/// <param name="now">Any clock that only goes forward.</param>
	/// <param name="accepts">Whether a control is a possible answer. Only asked about one that was used.</param>
	/// <param name="keepsOrder">Somebody chooses from the list already, so what is in it stays where it is.</param>
	/// <returns>Whether <see cref="Found"/> has changed.</returns>
	public bool Update(IEnumerable<LiveControl> controls, TimeSpan now, Func<LiveControl, bool> accepts, bool keepsOrder = false)
	{
		var hasChanged = false;
		foreach (var control in controls)
		{
			if (control is { Axis: null, Button: null } || control.Value is not { } value)
			{
				// Mouse, keyboard and computed inputs. A device that can't be read starts anew when it is back.
				_Before.Remove(control);
				continue;
			}

			if (!_Before.TryGetValue(control, out var before))
			{
				_Before[control] = (value, now);
				continue;
			}

			if (control.Button is not null)
			{
				_Before[control] = (value, now);
				if (value != 0.0 && before.Value == 0.0)
				{
					hasChanged |= Add(control, accepts, keepsOrder);
				}
			}
			else if (Math.Abs(value - before.Value) >= Travel)
			{
				_Before[control] = (value, now);

				// Moving on doesn't bring an axis to the front again: the two of a stick would change places all the time.
				if (!_Found.Contains(control))
				{
					hasChanged |= Add(control, accepts, keepsOrder);
				}
			}
			else if (now - before.At > Within)
			{
				_Before[control] = (value, now);
			}
		}

		return hasChanged;
	}

	private bool Add(LiveControl control, Func<LiveControl, bool> accepts, bool keepsOrder)
	{
		var at = _Found.IndexOf(control);
		if (at == 0 || at > 0 && keepsOrder || at < 0 && !accepts(control))
		{
			return false;
		}

		if (at > 0)
		{
			_Found.RemoveAt(at);
		}

		_Found.Insert(0, control);
		if (_Found.Count > Most)
		{
			_Found.RemoveAt(Most);
		}

		return true;
	}
}
