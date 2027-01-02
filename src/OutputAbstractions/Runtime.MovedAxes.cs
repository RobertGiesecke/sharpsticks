namespace SharpSticks.OutputAbstractions;

// Axes that stay where they are, when another runtime takes the place of this one. See MovedAxis.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	private IEnumerable<MovedAxisRuntime> MovedAxes => _ComputedSlots.Select(static slot => slot.Axis).OfType<MovedAxisRuntime>();

	private static string NameOfMoved(string id) => $"moved {id}";

	private void ContinueMovedAxes(Runtime<TInputDevice, TOutputDevice> old)
	{
		using var before = old.MovedAxes.ToPooledList();
		if (before.Count == 0)
		{
			return;
		}

		// Two can be moved by the same inputs, for example to other ends. The one that hasn't changed at all is surely the same.
		using var changed = new PooledList<MovedAxisRuntime>();
		foreach (var axis in MovedAxes)
		{
			if (!Continue(axis, other => other.Axis == axis.Axis))
			{
				changed.Add(axis);
			}
		}

		foreach (var axis in changed)
		{
			Continue(axis, other => axis.IsSameAs(other.Axis));
		}

		bool Continue(MovedAxisRuntime axis, Func<MovedAxisRuntime, bool> isSame)
		{
			for (var index = 0; index < before.Count; index++)
			{
				if (isSame(before[index]))
				{
					axis.ContinueFrom(before[index]);
					before.RemoveAt(index);
					return true;
				}
			}

			return false;
		}
	}
}
