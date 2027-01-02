using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Whether an expression, or a part of one, is true now. The app says that only for whole states, and not before the profile that
/// runs has the last changes. The page has everything that it reads.
/// </summary>
internal sealed class ExpressionNow
{
	private readonly Workspace _Work;
	private readonly Func<LiveValues, bool?> _Find;
	private readonly HashSet<string> _Keys = [];

	public ExpressionNow(Workspace work, ButtonSourceDto tree)
	{
		_Work = work;
		_Find = Of(tree);
		Keys = [.._Keys];
	}

	/// <summary>The inputs, by their <see cref="LiveControl.Key"/>. Modes are not in it.</summary>
	public ImmutableArray<string> Keys { get; }

	/// <returns>Null without data: then it is off, turned around or not.</returns>
	public bool? Find(LiveValues? values) => values is { IsRunning: true } or { IsWatch: true } ? _Find(values) : null;

	private Func<LiveValues, bool?> Of(ButtonSourceDto part)
	{
		switch (part)
		{
			case GroupSourceDto group:
				var parts = group.Parts.OrEmpty().Select(Of).ToArray();
				return values => Together(group.Of, parts, values);
			case NotSourceDto not:
				var turned = Of(not.Source);
				return values => !turned(values);
			case LayerSourceDto mode:
				var layers = _Work.Layers;
				return values => ModeTree.Find(layers, values.Mode ?? LayerDto.MainId) is { } active ? ModeTree.IsUnder(layers, active, mode.Layer) : null;
			case CompareSourceDto compare:
				var first = Place(compare.Value);
				AxisPlace? second = compare.Other is { } other ? Place(other) : null;
				return values => first.Read(values) is { } value && (second is null ? compare.Number : second.Value.Read(values)) is { } with ? Holds(compare.Sign, value, with) : null;
			case RangeSourceDto range:
				var (middle, lower, upper) = (Place(range.Value), Limit(range.Lower), Limit(range.Upper));
				return values => middle.Read(values) is { } at && lower(values) is { } from && upper(values) is { } to
					? Holds(range.Lower.IsIncluded ? CompareSign.GreaterOrEqual : CompareSign.Greater, at, from) == true && Holds(range.Upper.IsIncluded ? CompareSign.LessOrEqual : CompareSign.Less, at, to) == true
					: null;
			case PressSourceDto press:
				var button = Of(press.Source);
				// Only the running profile counts presses. But while the button is let go, these two are off for sure.
				return press.How is PressHow.HeldFor or PressHow.PressedTwice or PressHow.PressedWhile ? values => button(values) == false ? false : null : static _ => null;
			default:
				var key = ControlsModel.Find(_Work, new RouteText(_Work.Document).Source(part)) is { } spot ? LiveControl.KeyOf(spot.Group, spot.Origin) : null;
				if (key is not null)
				{
					_Keys.Add(key);
				}

				return values => values.Controls.Of(key) is { IsUnavailable: false, Value: { } value } ? value != 0.0 : null;
		}
	}

	private Func<LiveValues, double?> Limit(RangeLimitDto limit)
	{
		if (limit.Other is not { } other)
		{
			return _ => limit.Number;
		}

		var place = Place(other);
		return values => place.Read(values);
	}

	private AxisPlace Place(AxisSourceDto axis)
	{
		var place = new AxisPlace(_Work, axis);
		if (place.Key is { } key)
		{
			_Keys.Add(key);
		}

		return place;
	}

	private static bool? Together(CombinationKind kind, Func<LiveValues, bool?>[] parts, LiveValues values)
	{
		// One part that is true is enough for "any", and one that is false for "all". Otherwise a part without data leaves it open.
		var decides = kind is CombinationKind.Any or CombinationKind.None;
		bool? found = parts.Length == 0 ? null : !decides;
		foreach (var part in parts)
		{
			var now = part(values);
			if (now == decides)
			{
				found = decides;
				break;
			}

			found = now is null ? null : found;
		}

		return kind is CombinationKind.None or CombinationKind.NotAll ? !found : found;
	}

	// Without the margin of the running one, which only says when it changes back.
	private static bool? Holds(CompareSign sign, double value, double with) => sign switch
	{
		CompareSign.Less => value < with, CompareSign.LessOrEqual => value <= with, CompareSign.Greater => value > with, CompareSign.GreaterOrEqual => value >= with,
		CompareSign.Equal => value == with, CompareSign.NotEqual => value != with,
		_ => null,
	};
}
