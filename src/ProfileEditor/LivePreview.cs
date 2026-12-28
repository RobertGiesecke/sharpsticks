using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// A route with changes that are not applied yet. What the running profile reports then doesn't fit
/// the curve on screen, so the live position of the input goes through the edited route instead.
/// </summary>
public sealed class LivePreview
{
	/// <summary>With values of the edited route.</summary>
	private const string PreviewNote = "Preview. The game gets the applied values until Apply.";

	/// <summary>With values of the applied route, because the page can't work out the edited one.</summary>
	private const string AppliedNote = "The game gets the applied values until Apply.";

	private readonly ProfileDocument _Document;
	private readonly RouteDto _Route;
	private readonly DetailsShape? _Shape;
	private readonly double? _Share;
	private readonly bool _HasSameInput;

	// Several parts ask for the same values with each message.
	private ((double Raw, double? Blend) For, AxisStages? Stages)? _Last;

	private LivePreview(Workspace work, RouteDto applied, RouteDto route, DetailsShape? shape, double? share)
	{
		_Document = work.Document;
		_Route = route;
		_Shape = shape;
		_Share = share;
		Applied = work.Applied;
		AppliedShape = DetailsShape.Of(Applied, RouteModifier.Get(applied));

		// After a change to another input, the reported position is still that of the old one.
		_HasSameInput = RouteModifier.Source(route) is { } source && RouteModifier.Source(applied) is { } before
		                                                         && DetailsInput.Key(source) == DetailsInput.Key(before);
	}

	/// <summary>The profile that the live values come from.</summary>
	public ProfileDocument Applied { get; }

	/// <summary>The curves that the live share of the precision curve belongs to.</summary>
	public DetailsShape? AppliedShape { get; }

	/// <param name="share">The share of the precision curve at the simulated lever, for when the real one isn't known.</param>
	/// <returns>Null if the route works as it was applied, or if the running profile doesn't have it yet.</returns>
	public static LivePreview? For(Workspace work, RouteDto route, DetailsShape? shape = null, double? share = null)
	{
		if (ReferenceEquals(work.Document, work.Applied)
		    || work.Applied.Routes.OrEmpty().FirstOrDefault(other => other.Id == route.Id) is not { } applied)
		{
			return null;
		}

		// Range, invert and deadzone of the input are part of the route, but where its axis rests is not.
		return applied != route || HasOtherCurves(work, route) || RouteReading.IsReadOtherwise(work.Document, work.Applied, route) ?new(work, applied, route, shape, share) : null;
	}

	/// <summary>The values of the edited route for the live input. Null if the page can't work them out.</summary>
	public AxisStages? Stages(LiveSample sample)
	{
		if (!_HasSameInput || _Shape is null || sample.Raw is not { } raw)
		{
			return null;
		}

		var key = (raw, sample.Blend);
		if (_Last is { } last && last.For == key)
		{
			return last.Stages;
		}

		var stages = AxisMath.Stages(_Document, _Route, raw);
		var curved = _Shape.Apply(stages.Scaled, Share(sample) ?? _Share);
		AxisStages? result = double.IsNaN(curved) ? null : stages with { Curved = curved, Output = Math.Clamp(curved, -1.0, 1.0) };
		_Last = (key, result);
		return result;
	}

	/// <summary>The share of the precision curve in the edited blend at the live lever. Null if the lever isn't known.</summary>
	public double? Share(LiveSample sample) => sample.Blend is { } blend && AppliedShape is { Blend: not null } applied
		? _Shape?.Share(_Document, Lever(applied.Blend, LiveLever.LeverAt(applied, Applied, blend)))
		: null;

	/// <summary>What the edited blend reads from the lever where the applied one reads this value.</summary>
	private double Lever(BlendedCurveDto applied, double value) =>
		_Shape?.Blend is { } blend && RouteReading.Lever(Applied, applied) is { } before && RouteReading.Lever(_Document, blend) is { } now
		&& before != now && DetailsInput.Key(before) == DetailsInput.Key(now)
			? Math.Clamp(AxisMath.Normalize(DetailsInput.Raw(value, before), now), 0.0, 1.0)
			: value;

	public string Note(LiveSample sample) => Stages(sample) is null ? AppliedNote : PreviewNote;

	private static bool HasOtherCurves(Workspace work, RouteDto route)
	{
		var (now, applied) = (work.Document.Curves, work.Applied.Curves);
		return !ReferenceEquals(now, applied)
		       && (now?.Keys ?? []).Union(applied?.Keys ?? [], ProfileIds.Comparer)
		       .Any(id => !Equals(now?.GetValueOrDefault(id), applied?.GetValueOrDefault(id)) && DetailsCurves.IsUsedBy(work.Document, route, id));
	}
}
