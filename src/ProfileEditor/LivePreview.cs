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
	private readonly CustomKinds _Kinds;
	private readonly RouteDto _Route;
	private readonly DetailsShape? _Shape;
	private readonly double? _Share;
	private readonly bool _HasSameInput;
	private readonly BlendSimulation? _Blend;

	// Several parts ask for the same values with each message.
	private ((double Raw, double? Blend, double? Lever) For, AxisStages? Stages)? _Last;

	private readonly LiveControls? _Controls;
	private readonly DeviceAxisSourceDto? _Lever;

	// Where a lever that can't be read counts as being, as in the running profile.
	private readonly double? _LetGo;

	private LivePreview(Workspace work, ProfileDocument running, RouteDto applied, RouteDto route, DetailsShape? shape, double? share, LiveControls? controls, BlendSimulation? blend)
	{
		_Blend = blend;
		_Controls = controls;
		_Lever = shape?.Blend is { } blended ? RouteReading.Lever(work.Document, blended) as DeviceAxisSourceDto : null;
		_LetGo = _Lever is not null && DeviceWaits.IsGone(work, _Lever) ? DetailsInput.Rest(work.Document, _Lever, work.Kinds) : null;
		_Document = work.Document;
		_Kinds = work.Kinds;
		_Route = route;
		_Shape = shape;
		_Share = share;
		Applied = running;
		AppliedShape = DetailsShape.Of(Applied, RouteModifier.Get(applied));

		// After a change to another input, the reported position is still that of the old one.
		_HasSameInput = RouteModifier.Source(route) is { } source && RouteModifier.Source(applied) is { } before
		                                                         && DetailsInput.Key(source) == DetailsInput.Key(before);
	}

	/// <summary>The profile that the live values come from.</summary>
	public ProfileDocument Applied { get; }

	/// <summary>The curves that the live share of the precision curve belongs to.</summary>
	public DetailsShape? AppliedShape { get; }

	/// <param name="work">The profile.</param>
	/// <param name="route">The route as it is edited.</param>
	/// <param name="shape">Its curves.</param>
	/// <param name="share">The share of the precision curve at the simulated lever, for when the real one isn't known.</param>
	/// <param name="values">Knows which state of the profile runs, and has the lever if the devices report it.</param>
	/// <param name="blend">The edited blend, kept running at the live input and lever.</param>
	/// <returns>Null if the route works as it was applied, or if the running profile doesn't have it yet.</returns>
	public static LivePreview? For(Workspace work, RouteDto route, LiveValues? values, DetailsShape? shape = null, double? share = null, BlendSimulation? blend = null)
	{
		// Right after an edit was saved, the values are still those of the state before.
		var running = values is not null && ReferenceEquals(values.Work, work) ? values.Source! : work.Applied;
		if (ReferenceEquals(work.Document, running)
		    || running.Routes.OrEmpty().FirstOrDefault(other => other.Id == route.Id) is not { } applied)
		{
			return null;
		}

		// Range, invert and deadzone of the input are part of the route, but where its axis rests is not.
		return applied != route || HasOtherCurves(work.Document, running, route) || RouteReading.IsReadOtherwise(work.Document, running, route)
			? new(work, running, applied, route, shape, share, values?.Controls, blend)
			: null;
	}

	/// <summary>The values of the edited route for the live input. Null if the page can't work them out.</summary>
	public AxisStages? Stages(LiveSample sample)
	{
		if (!_HasSameInput || _Shape is null || sample.Raw is not { } raw)
		{
			return null;
		}

		var key = (raw, sample.Blend, LeverRaw);
		// A blend that fades gives another value for the same input.
		if (_Last is { } last && last.For == key && _Blend is not { IsSettling: true })
		{
			return last.Stages;
		}

		var stages = AxisMath.Stages(_Document, _Route, raw, _Kinds);
		var curved = _Blend is not null && LeverOf(sample) is { } lever
			? _Blend.Move(stages.Scaled, lever)
			: _Shape.Apply(stages.Scaled, Share(sample) ?? _Share);
		AxisStages? result = double.IsNaN(curved) ? null : stages with { Curved = curved, Output = Math.Clamp(curved, -1.0, 1.0) };
		_Last = (key, result);
		return result;
	}

	/// <summary>The share of the precision curve in the edited blend at the live lever. Null if the lever isn't known.</summary>
	public double? Share(LiveSample sample) => LeverOf(sample) is { } lever ? _Shape?.Share(_Document, lever) : null;

	/// <summary>What goes into the curves of the edited route, and where the lever of the edited blend is, from 0 to 1. Null if one isn't known.</summary>
	public (double Input, double Lever)? At(LiveSample sample) =>
		_HasSameInput && sample.Raw is { } raw && LeverOf(sample) is { } lever
			? (AxisMath.Stages(_Document, _Route, raw, _Kinds).Scaled, lever)
			: null;

	private double? LeverOf(LiveSample sample)
	{
		if (sample.Blend is not { } blend || _Shape?.Blend is null)
		{
			return null;
		}

		// The lever itself where its device reports it: the applied blend may ignore a part of its way.
		return LeverRaw is { } raw ? BlendLever.Read(raw, _Lever!)
			: AppliedShape is { Blend: not null } applied ? Lever(applied.Blend, LiveLever.LeverAt(applied, Applied, blend))
			: null;
	}

	/// <summary>Where the lever of the edited blend is, if its device has reported that. The applied blend may ignore a part of its way.</summary>
	private double? LeverRaw => _Lever is null ? null : _LetGo ?? _Controls?.Of(_Lever);

	/// <summary>What the edited blend reads from the lever where the applied one reads this value.</summary>
	private double Lever(BlendedCurveDto applied, double value) =>
		_Shape?.Blend is { } blend && RouteReading.Lever(Applied, applied) is { } before && RouteReading.Lever(_Document, blend) is { } now
		&& before != now && DetailsInput.Key(before) == DetailsInput.Key(now)
			? BlendLever.Read(DetailsInput.Raw(value, before), now)
			: value;

	public string Note(LiveSample sample) => Stages(sample) is null ? AppliedNote : PreviewNote;

	internal static bool HasOtherCurves(ProfileDocument document, ProfileDocument running, RouteDto route)
	{
		var (now, applied) = (document.Curves, running.Curves);
		return !ReferenceEquals(now, applied)
		       && (now?.Keys ?? []).Union(applied?.Keys ?? [], ProfileIds.Comparer)
		       .Any(id => !Equals(now?.GetValueOrDefault(id), applied?.GetValueOrDefault(id)) && DetailsCurves.IsUsedBy(document, route, id));
	}
}
