using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What a part of a group is filled with.</summary>
/// <param name="Part">A key of <see cref="DeviceGroupDto.Parts"/>.</param>
/// <param name="Inputs">One, or a button and a direction of a hat that came together.</param>
/// <param name="Joins">The part has the first of them already, and the other one has come now. Both are one step for undo.</param>
public sealed record GroupAnswer(string Part, ImmutableArray<DeviceInput> Inputs, bool Joins);

/// <summary>
/// Fills the parts of a group with what is pressed or moved, one part after the other. It gets everything that is heard
/// on the device and says which of it is an answer to the part that is asked for.
/// </summary>
public sealed class GroupAsking
{
	/// <summary>A button and a direction of a hat that react within this time are one part that the device reports twice.</summary>
	public static readonly TimeSpan Together = TimeSpan.FromMilliseconds(30);

	// By round and candidate: how often it was pressed when it was last looked at. It is reported again when it is let go.
	private readonly Dictionary<(int, int), int> _Presses = [];
	private (string Part, DeviceInput Input, TimeSpan At)? _Filled;

	/// <summary>The part that is asked for. Null while nothing is.</summary>
	public string? Part { get; private set; }

	/// <summary>Why the last input was no answer: "Button 1 is Trigger stage 1. Press another". Null if there is nothing to say.</summary>
	public string? Refusal { get; private set; }

	/// <param name="part">Null to stop.</param>
	public void Ask(string? part) => (Part, Refusal) = (part, null);

	/// <summary>Listening begins anew, so what is heard counts from the start again.</summary>
	public void Restart()
	{
		_Presses.Clear();
		_Filled = null;
	}

	/// <summary>Something was heard on the device of the group.</summary>
	/// <param name="device">The device as it is now, with what was filled before.</param>
	/// <param name="id">The group.</param>
	/// <param name="candidate">What was heard.</param>
	/// <returns>Null if that fills nothing. <see cref="Refusal"/> may say why.</returns>
	public GroupAnswer? Hear(DeviceDto device, string id, ListenCandidate candidate)
	{
		if (device.Groups?.GetValueOrDefault(id) is not { } group || InputOf(candidate.Control) is not { } input)
		{
			return null;
		}

		var number = (candidate.Round, candidate.Number);
		if (input.Axis is null)
		{
			if (candidate.Presses <= _Presses.GetValueOrDefault(number))
			{
				return null;
			}

			_Presses[number] = candidate.Presses;
		}

		var place = InputNames.GroupOf(device, input);
		if (_Filled is var (filled, first, at) && (first.Button is null) != (input.Button is null) && first.Axis is null && input.Axis is null
		    && (candidate.At - at).Duration() <= Together)
		{
			// The second one of the same push, not the answer to the next part.
			_Filled = null;
			return place is null && Fits(group, filled, input) ? new(filled, [first, input], Joins: true) : null;
		}

		if (Part is not { } part || !Fits(group, part, input) || input.Axis is not null && candidate.Travel is not >= HeardList<object>.Meant)
		{
			return null;
		}

		if (place is not null && place.Id != id)
		{
			Refusal = $"{InputNames.Word(input)} is {InputNames.PartName(device, place)}. {(input.Axis is null ? "Press" : "Move")} another";
			return null;
		}

		if (place is not null && place.Kind.Key != part)
		{
			// Such as the first stage, which is held while the second one is pressed.
			return null;
		}

		Refusal = null;
		_Filled = (part, input, candidate.At);
		return new(part, [input], Joins: false);
	}

	/// <summary>Whether an input can be a part at all.</summary>
	private static bool Fits(DeviceGroupDto group, string part, DeviceInput input)
	{
		if (GroupParts.Find(group.Kind, part) is not { } kind || kind.IsAxis != input.Axis is not null)
		{
			return false;
		}

		if (input.Direction is not { } direction || group.Kind != DeviceGroupKind.Hat)
		{
			return true;
		}

		// On its way to one direction a hat can touch the ones beside it, and a push in its middle can touch any.
		return HatDto.TryParseDirection(part, out var asked) && IsDiagonal(asked) == IsDiagonal(direction);
	}

	private static bool IsDiagonal(HatDirection direction) => direction is HatDirection.UpRight or HatDirection.DownRight or HatDirection.DownLeft or HatDirection.UpLeft;

	/// <returns>Null for what is no input of a device.</returns>
	public static DeviceInput? InputOf(RuntimeControl control) => control.Kind switch
	{
		RuntimeControlKind.Axis => DeviceInput.Of((Axis)control.Number),
		RuntimeControlKind.Button => DeviceInput.OfButton(control.Number),
		RuntimeControlKind.Hat when ListenMessages.HatOf(control) is var (hat, direction) => DeviceInput.OfHat(hat, direction),
		_ => null,
	};
}
