using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// A merged axis has three modifiers: one for each input, and one for what comes out of both. The running profile reports what
// goes into the first one and what the route sends, and with a modifier for what comes out also its steps, after the merge as
// the first of them. Where the second input is, only the devices say.
public sealed partial class LiveFlow
{
	private static LiveFlow OfMerged(Workspace work, MergedAxisRouteDto merged, string slot, LiveValues? values, Origin origin)
	{
		var running = values is not null && ReferenceEquals(values.Work, work) ? values.Source! : work.Applied;
		if (running.Routes.OrEmpty().FirstOrDefault(other => other.Id == merged.Id) is not MergedAxisRouteDto applied)
		{
			return new(origin, 0, origin.Steps.Length);
		}

		return slot switch
		{
			ModifierSlots.Result => OfResult(work, merged, applied, running, values, origin),
			ModifierSlots.Second => OfSecond(work, merged, values, origin),
			_ => OfFirst(work, merged, applied, running, origin),
		};
	}

	private static LiveFlow OfFirst(Workspace work, MergedAxisRouteDto merged, MergedAxisRouteDto applied, ProfileDocument running, Origin origin)
	{
		var document = work.Document;
		var (now, before) = (Reading.Of(document, merged, work.Kinds), Reading.Of(running, applied, work.Kinds));
		var steps = ModifierChains.StepsThatRun(running, applied.First.Modifier);
		return new(origin with
		{
			Input = now == before && !RouteReading.IsReadOtherwise(document, running, merged) ? static sample => sample.Scaled
				// After a change to another input, the reported position is still that of the old one.
				: now.Source is { } source && before.Source is { } old && DetailsInput.Key(source) == DetailsInput.Key(old) ? sample => sample.Raw is { } raw ? now.At(raw) : null
				: static _ => null,
			HasShare = origin.Steps is [var step] && steps is [var other] && AreSame(document, step, running, other),
		}, 0, origin.Steps.Length);
	}

	private static LiveFlow OfSecond(Workspace work, MergedAxisRouteDto merged, LiveValues? values, Origin origin)
	{
		var reading = new Reading(RouteReading.Source(work.Document, merged, RouteSources.Second, work.Kinds), merged.Second.Scale ?? 1.0, merged.Second.Offset ?? 0.0);
		return new(origin with
		{
			Input = _ => reading.Source is DeviceAxisSourceDto axis && values?.Controls.Of(axis) is { } raw ? reading.At(raw) : null,
		}, 0, origin.Steps.Length);
	}

	private static LiveFlow OfResult(Workspace work, MergedAxisRouteDto merged, MergedAxisRouteDto applied, ProfileDocument running, LiveValues? values, Origin origin)
	{
		var document = work.Document;
		// Whatever is different after the merge doesn't change what goes into it.
		var inputs = merged with { Modifier = null };
		var areInputsSame = inputs == applied with { Modifier = null, Target = merged.Target, Layer = merged.Layer, Replaces = merged.Replaces }
			&& !LivePreview.HasOtherCurves(document, running, inputs) && !RouteReading.IsReadOtherwise(document, running, inputs);
		var steps = ModifierChains.StepsThatRun(running, applied.Modifier);
		var same = 0;
		while (areInputsSame && same < origin.Steps.Length && same < steps.Length && AreSame(document, origin.Steps[same], running, steps[same]))
		{
			same++;
		}

		var (first, second) = (For(work, merged, string.Empty, values), For(work, merged, ModifierSlots.Second, values));
		var mode = merged.Mode ?? SettingFields.Combine.Usual;
		var hasReport = areInputsSame && steps.Length > 0;
		return new(origin with
		{
			IsReported = true, Before = steps.Length > 0 ? 1 : 0, Running = steps.Length, Same = same, RunsTrim = IsTrim(running, steps),
			Input = sample => areInputsSame && steps.IsEmpty ? sample.Modified
				: hasReport && sample.Steps.Count == steps.Length + 1 ? sample.Steps[0].Output
				: first.Value(sample, first._To) is { } one && second.Value(sample, second._To) is { } other ? MergeMath.Combine(mode, one, other)
				: null,
		}, 0, origin.Steps.Length);
	}
}
