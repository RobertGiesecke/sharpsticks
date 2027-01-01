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
	/// <summary>
	/// A button and a direction of a hat that react within this time are one part that the device reports twice. Some send the button as a
	/// short pulse, a moment later. No hand gets to the next part that soon. While the first one is held, the time doesn't matter.
	/// </summary>
	public static readonly TimeSpan Together = TimeSpan.FromMilliseconds(150);

	/// <summary>The same for the direction that the part is called by, which can hardly be the answer to another part.</summary>
	public static readonly TimeSpan TogetherByName = TimeSpan.FromSeconds(1);

	/// <summary>How long to wait with <see cref="Decide"/>. Each axis is reported by itself, and again only after <see cref="ListenDetector.UpdatePause"/>.</summary>
	public static readonly TimeSpan DecideAfter = ListenDetector.UpdatePause + TimeSpan.FromMilliseconds(20);

	/// <summary>A hand never moves one axis alone. The one that was meant went so many times as far as any other.</summary>
	private const double Clearly = 1.5;

	/// <summary>All that a stick can do that rests in the middle: half of the travel of its axis.</summary>
	private const double MostOfStick = 0.5;

	// How far each axis went since the part was asked for, and the round that it was heard in.
	private readonly Dictionary<DeviceInput, (int Round, double Travel)> _Travels = [];

	// By round and candidate: how often it was pressed when it was last looked at. It is reported again when it is let go.
	private readonly Dictionary<(int, int), int> _Presses = [];
	private (string Part, DeviceInput Input, TimeSpan At)? _Filled;

	/// <summary>What was filled last is still down, or was a moment ago.</summary>
	private bool _IsFilledHeld;
	private int _Round;

	/// <summary>The part that is asked for. Null while nothing is.</summary>
	public string? Part { get; private set; }

	/// <summary>Why the last input was no answer: "Button 1 is Trigger stage 1. Press another". Null if there is nothing to say.</summary>
	public string? Refusal { get; private set; }

	/// <summary>An axis went far enough to be the answer. <see cref="Decide"/> says whether it is, once the others had the time to be heard.</summary>
	public bool IsDeciding { get; private set; }

	/// <summary>
	/// Two axes went so far that none can get clearly farther anymore: how far one went never shrinks. The measuring has to
	/// begin anew, from where the stick is then.
	/// </summary>
	public bool IsStuck { get; private set; }

	/// <param name="part">Null to stop.</param>
	public void Ask(string? part)
	{
		(Part, Refusal, IsStuck, IsDeciding) = (part, null, false, false);
		_Travels.Clear();
	}

	/// <summary>Listening begins anew, so what is heard counts from the start again.</summary>
	public void Restart()
	{
		_Presses.Clear();
		_Travels.Clear();
		(_Filled, IsStuck, IsDeciding) = (null, false, false);
	}

	/// <summary>Something was heard on the device of the group.</summary>
	/// <param name="device">The device as it is now, with what was filled before.</param>
	/// <param name="id">The group.</param>
	/// <param name="candidate">What was heard.</param>
	/// <returns>Null if that fills nothing. <see cref="Refusal"/> may say why. Always null for an axis, see <see cref="IsDeciding"/>.</returns>
	public GroupAnswer? Hear(DeviceDto device, string id, ListenCandidate candidate)
	{
		if (device.Groups?.GetValueOrDefault(id) is not { } group || InputOf(candidate.Control) is not { } input)
		{
			return null;
		}

		if (_Filled is { } last && last.Input == input)
		{
			// One that blinks is pressed again and again while it is held.
			_IsFilledHeld = candidate.Held;
			_Filled = last with { At = candidate.At > last.At ? candidate.At : last.At };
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

		// A switch is always on somewhere, so moving it is no answer: one button goes on for the one that goes off. There somebody chooses.
		if (group.Kind == DeviceGroupKind.Switch && input.Axis is null)
		{
			return null;
		}

		var place = InputNames.GroupOf(device, input);
		if (_Filled is var (filled, first, at) && (first.Button is null) != (input.Button is null) && first.Axis is null && input.Axis is null
		    && (_IsFilledHeld || (candidate.At - at).Duration() <= (group.Kind == DeviceGroupKind.Hat && input.Direction is { } way && HatDto.TryParseDirection(filled, out var called) && called == way ? TogetherByName : Together)))
		{
			// The second one of the same push, not the answer to the next part.
			_Filled = null;
			return place is null && Fits(group, filled, input) ? new(filled, [first, input], Joins: true) : null;
		}

		if (Part is not { } part || !Fits(group, part, input))
		{
			return null;
		}

		if (input.Axis is not null)
		{
			_Travels[input] = (_Round = candidate.Round, candidate.Travel ?? 0.0);
			IsDeciding = Farthest(device, id, part).Most >= HeardList<object>.Meant;
			return null;
		}

		var answer = Take(device, id, part, input, candidate.At);
		if (answer is not null)
		{
			_IsFilledHeld = candidate.Held;
		}

		return answer;
	}

	/// <summary>Says which axis is the answer, after <see cref="IsDeciding"/> and <see cref="DecideAfter"/>.</summary>
	/// <param name="device">As for <see cref="Hear"/>.</param>
	/// <param name="id">The group.</param>
	/// <returns>Null if none is yet.</returns>
	public GroupAnswer? Decide(DeviceDto device, string id)
	{
		if (!IsDeciding || Part is not { } part || device.Groups?.GetValueOrDefault(id) is not { } group)
		{
			return null;
		}

		IsDeciding = false;
		var (moved, most, second) = Farthest(device, id, part);
		if (moved is not { } farthest || most < HeardList<object>.Meant)
		{
			return null;
		}

		if (most < Clearly * second)
		{
			if (IsStuck = second * Clearly > MostOfStick)
			{
				Refusal = $"Two axes moved. {GroupParts.Find(group.Kind, part)!.Asks}";
			}

			return null;
		}

		return Take(device, id, part, farthest, TimeSpan.Zero);
	}

	private GroupAnswer? Take(DeviceDto device, string id, string part, DeviceInput input, TimeSpan heardAt)
	{
		var place = InputNames.GroupOf(device, input);
		if (place is not null && place.Id != id)
		{
			Refusal = $"{InputNames.Hardware(input)} is {InputNames.PartName(device, place)}. {(input.Axis is null ? "Press" : "Move")} another";
			return null;
		}

		if (place is not null && place.Kind.Key != part)
		{
			// Such as the first stage, which is held while the second one is pressed.
			return null;
		}

		(Refusal, IsStuck) = (null, false);
		_Filled = (part, input, heardAt);
		return new(part, [input], Joins: false);
	}

	/// <summary>The axis that was moved farthest, how far that was, and how far the next one went. Those that are other parts of this group don't count: they move on their way back.</summary>
	private (DeviceInput? First, double Most, double Second) Farthest(DeviceDto device, string id, string part)
	{
		var (first, most, second) = ((DeviceInput?)null, 0.0, 0.0);
		foreach (var (axis, (heardIn, travel)) in _Travels)
		{
			if (heardIn != _Round || InputNames.GroupOf(device, axis) is { } place && place.Id == id && place.Kind.Key != part)
			{
				continue;
			}

			if (travel > most)
			{
				(first, most, second) = (axis, travel, most);
			}
			else
			{
				second = Math.Max(second, travel);
			}
		}

		return (first, most, second);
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
