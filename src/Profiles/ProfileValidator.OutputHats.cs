namespace SharpSticks.Profiles;

// Hats as outputs, see OutputHatTargetDto.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		private void CheckOutputHat(string id, int hat, HatDirection direction, string path)
		{
			if (hat is < 1 or > OutputHatTargetDto.MaxHats)
			{
				Error("hat.number", $"{path}.hat", $"A virtual stick has up to {OutputHatTargetDto.MaxHats} hats, numbered from 1.");
			}

			if (!Enum.IsDefined(direction))
			{
				Error("hat.direction", $"{path}.direction", "A hat has eight directions.");
			}

			// A count that is wrong itself is reported at the output device, once.
			if (CheckOutput(id, $"{path}.output") is { HatCount: >= 0 and var count } output && hat > count)
			{
				Error("output.hat", $"{path}.hat", $"'{output.Name ?? id}' has {Only(count, "hat")}.");
			}
		}

		private void CheckHatsOf(OutputDto output, string path)
		{
			if (output.HatCount is < 0 or > OutputHatTargetDto.MaxHats)
			{
				Error("value.range", $"{path}.hatCount", $"A virtual stick has 0 to {OutputHatTargetDto.MaxHats} hats.");
			}

			CheckNumbers(output.HatNames?.Keys, $"{path}.hatNames", "hat");
			CheckDirections(output.HatNames, $"{path}.hatNames");
		}

		private void CheckDirections(ImmutableSortedDictionary<string, HatDto>? hats, string path)
		{
			foreach (var (number, hat) in hats ?? ImmutableSortedDictionary<string, HatDto>.Empty)
			{
				foreach (var direction in hat.Directions?.Keys ?? [])
				{
					if (!HatDto.TryParseDirection(direction, out _))
					{
						Error("hat.direction", $"{path}.{number}.directions.{direction}", $"A hat has no direction '{direction}'.");
					}
				}
			}
		}

		private CircleControl HatControl(string output, int hat, HatDirection direction) => ReadBackMarks.OfHat(output, OutputName(output), hat, direction);

		/// <summary>All that is pressed with a direction: a diagonal also presses the two beside it.</summary>
		private IEnumerable<CircleControl> HatControls(string output, int hat, HatDirection direction)
		{
			yield return HatControl(output, hat, direction);
			(HatDirection, HatDirection)? beside = direction switch
			{
				HatDirection.UpRight => (HatDirection.Up, HatDirection.Right),
				HatDirection.DownRight => (HatDirection.Down, HatDirection.Right),
				HatDirection.DownLeft => (HatDirection.Down, HatDirection.Left),
				HatDirection.UpLeft => (HatDirection.Up, HatDirection.Left),
				_ => null,
			};
			if (beside is var (one, other))
			{
				yield return HatControl(output, hat, one);
				yield return HatControl(output, hat, other);
			}
		}
	}
}
