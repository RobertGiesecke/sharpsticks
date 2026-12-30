using System.Collections.Immutable;

namespace SharpSticks.ProfileEditor;

/// <summary>A label of a picture that has no place of its own beside it, see <see cref="PlacedLabel.HasOwn"/>.</summary>
/// <param name="Id">That of its zone, or of the first one that shares it.</param>
/// <param name="Placed">Where it would be.</param>
/// <param name="IsSelected">Its input is the one that is selected.</param>
/// <param name="Inputs">What it is about: the key of each input, its name and what it does. That is null for one without a route.</param>
public sealed record LooseLabel(string Id, PlacedLabel Placed, bool IsSelected, ImmutableArray<(string Key, string Name, string? Use)> Inputs)
{
	/// <summary>The same for all labels of a group, of which only one is there at a time.</summary>
	public string Block { get; init; } = Id;
}

/// <summary>
/// Which labels without a place of their own are there now: the one that is pointed at or has the focus, then those of what is selected, then
/// that of the input that was used last. One that would cover another of them waits.
/// </summary>
public sealed class LooseLabels
{
	private string? _Pointed;
	private string? _Focused;

	/// <summary>The key of the input that was used last, see <see cref="LastUsed"/>.</summary>
	public string? Used { get; private set; }

	public event Action? Changed;

	/// <summary>The pointer comes to a zone or its label, or goes.</summary>
	/// <param name="id">See <see cref="LooseLabel.Id"/>.</param>
	public void Point(string id, bool isOn) => Set(ref _Pointed, id, isOn);

	/// <summary>The same for the keyboard.</summary>
	public void Focus(string id, bool isOn) => Set(ref _Focused, id, isOn);

	private void Set(ref string? now, string id, bool isOn)
	{
		// The next one can be told before this one goes.
		var next = isOn ? id : now == id ? null : now;
		if (now != next)
		{
			now = next;
			Changed?.Invoke();
		}
	}

	public void Use(string? key)
	{
		if (Used != key)
		{
			Used = key;
			Changed?.Invoke();
		}
	}

	/// <summary>Whether a label would be there if it has a place.</summary>
	/// <param name="id">See <see cref="LooseLabel.Id"/>.</param>
	/// <param name="isSelected">See <see cref="LooseLabel.IsSelected"/>.</param>
	/// <param name="keys">Those of its inputs.</param>
	public bool Wants(string id, bool isSelected, IEnumerable<string> keys) => isSelected || id == _Pointed || id == _Focused || Used is not null && keys.Contains(Used);

	/// <param name="id">See <see cref="LooseLabel.Id"/>.</param>
	/// <param name="all">Those of the same picture.</param>
	public bool IsThere(string id, ImmutableArray<LooseLabel> all)
	{
		var there = new List<LooseLabel>();
		foreach (var label in all.Where(label => label.Id == _Pointed).Concat(all.Where(label => label.Id == _Focused)).Concat(all.Where(static label => label.IsSelected)).Concat(all.Where(label => label.Inputs.Any(input => input.Key == Used))))
		{
			if (label.Placed.HasPlace && !there.Exists(other => other.Id != label.Id && (other.Block == label.Block || other.Placed.Rect.Overlaps(label.Placed.Rect))))
			{
				if (label.Id == id)
				{
					return true;
				}

				there.Add(label);
			}
		}

		return false;
	}
}
