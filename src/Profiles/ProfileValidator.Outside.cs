namespace SharpSticks.Profiles;

// A state outside that the profile sets and reads itself, see INamesOutsideState. Only the code of an extension knows
// which one it is about, so this can only be found where that code is.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		/// <summary>By id under <c>computed</c>.</summary>
		private readonly Dictionary<string, CircleControl> _OutsideRead = [];

		private readonly Dictionary<CustomButtonTargetDto, CircleControl> _OutsideSet = [];

		/// <summary>By the step itself: two that look the same are two steps.</summary>
		private readonly Dictionary<MacroActionDto, ImmutableArray<CircleControl>> _OutsideSetBySteps = new(ReferenceEqualityComparer.Instance);

		/// <summary>Remembers which state it is about.</summary>
		/// <param name="custom">What the profile has.</param>
		/// <param name="made">The object made from it.</param>
		private void AddOutside(ICustomDto custom, object made)
		{
			if (made is IMacroAction action)
			{
				var targets = new List<ButtonTarget>();
				action.FillTargets(targets);
				if (custom is MacroActionDto step && targets.Select(CircleControl.OfOutside).OfType<CircleControl>().ToImmutableArray() is { IsEmpty: false } states)
				{
					_OutsideSetBySteps[step] = states;
				}
			}
			else if (CircleControl.OfOutside(made) is { } state)
			{
				switch (custom)
				{
					case CustomButtonTargetDto target:
						_OutsideSet[target] = state;
						break;
					case PressCustomDto press:
						_OutsideSet[press.Target] = state;
						break;
					case ComputedSourceDto source when _Computed.FirstOrDefault(entry => ReferenceEquals(entry.Value, source)).Key is { } id:
						_OutsideRead[id] = state;
						break;
				}
			}
		}

		private void CheckOutside()
		{
			// Nearly all profiles end here.
			var set = _OutsideSet.Values.Concat(_OutsideSetBySteps.Values.SelectMany(static states => states)).Select(static state => state.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
			if (!_OutsideRead.Values.Any(state => set.Contains(state.Id)))
			{
				return;
			}

			using var check = Cascades();
			foreach (var (circle, at) in check.Find([], out _))
			{
				// The others have been reported already.
				if (circle.IsOutside)
				{
					// What sets it comes first, because the problem is shown there. The rest is what leads to it.
					Report(circle with { Ids = [..IdsAt(at).Concat(circle.Ids).Distinct(ProfileIds.Comparer)] }, at);
				}
			}
		}
	}
}
