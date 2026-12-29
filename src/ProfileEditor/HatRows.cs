using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Which rows the lists have for the hat switches of a device.</summary>
public static class HatRows
{
	/// <summary>Up, right, down and left: the four that a list of inputs always has.</summary>
	public static bool IsMain(HatDirection direction) =>
		direction is HatDirection.Up or HatDirection.Right or HatDirection.Down or HatDirection.Left;

	/// <summary>The hats that a device has rows for, in their order.</summary>
	/// <param name="count">How many the device is known to have. 0 if nobody knows, as for a profile from before hats were read.</param>
	/// <param name="named">The hats that the profile has names for, by their number as the file has it.</param>
	/// <param name="used">The hats that something in the profile uses.</param>
	/// <param name="reported">The hats that the live values have.</param>
	public static IEnumerable<int> Hats(int count, IEnumerable<string>? named, IEnumerable<int> used, IEnumerable<int> reported) =>
		Enumerable.Range(1, Math.Clamp(count, 0, HatStates.MaxHats))
			.Union((named ?? []).Select(static key => int.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0)
				.Where(static number => number > 0))
			.Union(used)
			.Union(reported)
			.Order();

	/// <summary>
	/// The row that a click on the zone of a whole hat means: that of the direction it is pushed to now. Null at rest and
	/// for a diagonal without a row, where the click means the hat as a whole.
	/// </summary>
	/// <param name="hat">The number of the hat.</param>
	/// <param name="pushed">Where it is now. Null at rest.</param>
	/// <param name="origins">The rows of the device, as the lists name them.</param>
	public static string? LineOf(int hat, HatDirection? pushed, IEnumerable<string> origins) =>
		pushed is { } direction && RouteText.HatName(hat, direction) is var name && origins.Contains(name) ? name : null;

	/// <summary>Whether a direction has a row: a diagonal only once something uses it or it has a name of its own.</summary>
	/// <param name="direction">The direction.</param>
	/// <param name="hat">The names of the hat. Null if it has none.</param>
	/// <param name="isUsed">Something in the profile uses the direction.</param>
	/// <param name="allDirections">For whoever chooses an input: every direction can be taken.</param>
	public static bool Has(HatDirection direction, HatDto? hat, bool isUsed, bool allDirections) =>
		allDirections || IsMain(direction) || isUsed || hat?.Directions?.ContainsKey(HatDto.Key(direction)) == true;
}

/// <summary>
/// One hat as the live values have it: the hat as a whole, and a control per direction that is pressed or not by the
/// rule of the runtime (up is also pressed on the two diagonals beside it).
/// </summary>
public sealed class LiveHatControls
{
	public LiveHatControls(string group, int number)
	{
		Whole = new(group, Origin(number)) { Hat = number };
		Directions = [..Enum.GetValues<HatDirection>().Select(direction => new LiveControl(group, RouteText.HatName(number, direction)) { Hat = number, Direction = direction })];
	}

	/// <summary>Its <see cref="LiveControl.Pushed"/> says where the hat is.</summary>
	public LiveControl Whole { get; }

	/// <summary>In the order of <see cref="HatDirection"/>.</summary>
	public ImmutableArray<LiveControl> Directions { get; }

	public IEnumerable<LiveControl> All => Directions.Prepend(Whole);

	/// <summary>A whole hat as the lists call it: "Hat 1".</summary>
	public static string Origin(int number) => $"Hat {number}";

	/// <summary>Takes in where the hat is now.</summary>
	/// <param name="pushed">Null at rest.</param>
	/// <param name="set">Gives a control its value: 1 or 0.</param>
	/// <param name="turned">The hat went from one place to another. Its value can be the same as before then, and its mark still has to turn.</param>
	/// <returns>
	/// What was used: the direction that the hat was pushed to, or the one it was let go from. That is the diagonal
	/// itself and not the two beside it. Null if the hat is where it was, and for the first report of it.
	/// </returns>
	public (LiveControl Control, bool IsPressed)? Read(HatDirection? pushed, Action<LiveControl, double> set, Action<LiveControl> turned)
	{
		var isFirst = Whole.Value is null;
		var before = Whole.Pushed;
		Whole.Pushed = pushed;
		if (before != pushed)
		{
			turned(Whole);
		}

		set(Whole, pushed is null ? 0.0 : 1.0);
		var state = default(HatStates).With(1, pushed);
		foreach (var direction in Directions)
		{
			direction.IsPushedTo = direction.Direction == pushed;
			set(direction, state.IsPressed(1, direction.Direction!.Value) ? 1.0 : 0.0);
		}

		return isFirst || before == pushed ? null
			: pushed is { } now ? (Directions[(int)now], true)
			: (Directions[(int)before!.Value], false);
	}
}
