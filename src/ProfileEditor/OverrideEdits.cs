using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Changes to what the selected mode does with single inherited routes. Each is one undo step and selects
/// the row that it leaves.
/// </summary>
public static class OverrideEdits
{
	public static ModeRoute? Find(Workspace work, string routeId) =>
		ModeRoutes.For(work).FirstOrDefault(row => row.Line.Route.Id == routeId);

	/// <summary>Gives the selected mode its own copy of an inherited route. Does nothing with one of its own.</summary>
	public static void Override(Workspace work, string routeId)
	{
		if (Find(work, routeId) is not { From: not null, Line.Route: var inherited })
		{
			return;
		}

		var layerId = work.Layer.Id;
		var copy = inherited with { Id = ModeEdits.NewId(work.Document, "r"), Layer = layerId, Replaces = [inherited.Id] };
		if (copy is ZonesRouteDto zones)
		{
			copy = zones with { Zones = [..zones.Zones.OrEmpty().Select(zone => zone with { Id = ModeEdits.NewId(work.Document, "z") })] };
		}

		work.EndStep();
		work.Edit(document => document with { Routes = document.Routes.OrEmpty().Add(copy) });
		work.SelectRoute(copy.Id);
	}

	/// <summary>
	/// What Delete does with a row: removes a route of the mode, or lifts its block. If that brings an
	/// inherited route back, it gets selected. Does nothing with an inherited row.
	/// </summary>
	public static void Remove(Workspace work, string routeId)
	{
		if (Find(work, routeId) is not { From: null } row)
		{
			return;
		}

		work.EndStep();
		if (row.Block is { } block)
		{
			var layerId = work.Layer.Id;
			work.Edit(document => ModeEdits.Change(document, layerId, layer => layer with
			{
				Blocks = layer.Blocks.OrEmpty().Remove(block) is { IsEmpty: false } rest ? rest : null,
			}));
			work.SelectRoute(routeId);
			return;
		}

		work.Edit(document => OverrideReferences.WithoutRoute(document, routeId), describe: OverrideReferences.Describe);
		work.SelectRoute(row.Hides.Select(static hidden => hidden.Line.Route.Id).FirstOrDefault(id => Find(work, id) is not null));
	}

	/// <summary>
	/// Switches an inherited route off in the selected mode. The mode's own copy of one goes away for it.
	/// </summary>
	public static void Block(Workspace work, string routeId)
	{
		if (Find(work, routeId) is not { Block: null } row || row is { From: null, Hides.Count: 0 })
		{
			return;
		}

		var layer = work.Layer;
		var changed = work.Document;
		ImmutableArray<string> blocked = [routeId];
		if (row.From is null)
		{
			changed = OverrideReferences.WithoutRoute(changed, routeId);
			var names = row.Hides.Select(static hidden => hidden.Line.Route.Id).ToHashSet(ProfileIds.Comparer);
			blocked =
			[
				..LayerReport.For(changed, layer).Routes
					.Where(status => status.IsActive && names.Contains(status.Route.Id))
					.Select(static status => status.Route.Id)
					.Distinct(ProfileIds.Comparer),
			];
		}

		changed = ModeEdits.Change(changed, layer.Id, current => current with
		{
			Blocks = [..current.Blocks.OrEmpty(), ..blocked.Select(static id => new BlockDto { Route = id })],
		});
		work.EndStep();
		work.Edit(_ => changed, describe: OverrideReferences.Describe);
		work.SelectRoute(blocked is [var first, ..] ? first : row.Hides[0].Line.Route.Id);
	}

	/// <summary>Sets what the output axis does while the block is in force.</summary>
	/// <param name="key">Changes in a row with the same key are one undo step.</param>
	public static void SetOutput(Workspace work, BlockDto block, BlockedAxisBehavior behavior, double? value = null, string? key = null)
	{
		var changed = block with
		{
			// The center is what happens if the file says nothing.
			Output = behavior == BlockedAxisBehavior.Center ? null : behavior,
			Value = behavior == BlockedAxisBehavior.Value ? value ?? 0.0 : null,
		};
		var layerId = work.Layer.Id;
		work.Edit(document => ModeEdits.Change(document, layerId, layer => layer.Blocks.OrEmpty().IndexOf(block) is >= 0 and var index
			? layer with { Blocks = layer.Blocks.OrEmpty().SetItem(index, changed) }
			: layer), key);
	}
}

/// <summary>What the page says about a block.</summary>
public static class OverrideText
{
	public static bool HasOutputAxis(RouteDto route) =>
		route is AxisRouteDto or MergedAxisRouteDto or FineAxisRouteDto or AbsoluteRelativeRouteDto or SplitAxisRouteDto;

	/// <summary>What the output does, for the column of the curves. Empty for a route without an output axis.</summary>
	public static string Shape(RouteDto route, BlockDto block) => !HasOutputAxis(route)
		? string.Empty
		: block.Output switch
		{
			BlockedAxisBehavior.Keep => "keeps value",
			BlockedAxisBehavior.Min => "to minimum",
			BlockedAxisBehavior.Max => "to maximum",
			BlockedAxisBehavior.Value => $"to {DetailsText.Number(block.Value ?? 0.0).Replace('-', '−')}",
			_ => "to center",
		};
}
