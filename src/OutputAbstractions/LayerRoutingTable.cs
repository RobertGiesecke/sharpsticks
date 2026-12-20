using System.Buffers;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.OutputAbstractions;

internal readonly record struct LayerRoute<T>(T Route, int LayerId) where T : IRoute;

internal readonly record struct LayerRouteInfo(int LayerId, object? Source, object? Target, bool ExclusiveTarget = false);

internal readonly record struct AxisSourceEvent(int DeviceId, Axis Axis)
{
	/// <summary>
	/// The key "same source" compares by: a joystick axis is the same source whatever its
	/// invert/deadzone settings; any other source compares by its own equality.
	/// </summary>
	public static object KeyOf(IAxisSource source) =>
		source is AxisBinding binding ? new AxisSourceEvent(binding.DeviceId, binding.Axis) : source;
}
internal readonly record struct MouseTargetEvent(MouseDirection Direction);
internal readonly record struct ScrollTargetEvent(ScrollAxis Axis, MouseScrollUnit Unit);

internal sealed record LayerSelection(
	ImmutableArray<bool> Buttons,
	ImmutableArray<bool> Axes,
	ImmutableArray<bool> Macros,
	ImmutableArray<bool> Zones,
	ImmutableArray<bool> Mouse,
	ImmutableArray<bool> Scroll);

internal sealed record LayerLifecycleActions(
	ImmutableArray<IMacroAction> OnActivated,
	ImmutableArray<IMacroAction> OnDeactivated);

public sealed class LayerRoutingTable
{
	internal ImmutableArray<LayerSelection> Selections { get; }
	internal ImmutableArray<ImmutableArray<int>> Ancestries { get; }
	internal ImmutableArray<LayerLifecycleActions> LifecycleActions { get; }
	internal FrozenDictionary<LayerReference, int> LayerIds { get; }
	internal ImmutableArray<LayerCycleRoute> Cycles { get; }
	internal ImmutableArray<LayerHoldRoute> Holds { get; }

	private LayerRoutingTable(ImmutableArray<LayerSelection> selections, ImmutableArray<ImmutableArray<int>> ancestries,
		ImmutableArray<LayerLifecycleActions> lifecycleActions, FrozenDictionary<LayerReference, int> layerIds,
		ImmutableArray<LayerCycleRoute> cycles, ImmutableArray<LayerHoldRoute> holds)
	{
		Selections = selections;
		Ancestries = ancestries;
		LifecycleActions = lifecycleActions;
		LayerIds = layerIds;
		Cycles = cycles;
		Holds = holds;
	}

	internal static LayerRoutingTable Build(
		IReadOnlyList<Layer> layers,
		ImmutableArray<LayerRoute<ButtonToTargetRoute>> buttons,
		ImmutableArray<LayerRoute<AxisRoute>> axes,
		ImmutableArray<LayerRoute<ButtonMacroRoute>> macros,
		ImmutableArray<LayerRoute<AxisZoneRoute>> zones,
		ImmutableArray<LayerRoute<AxisToMouseRoute>> mouse,
		ImmutableArray<LayerRoute<AxisToScrollRoute>> scroll,
		ImmutableArray<LayerCycleRoute> cycles,
		ImmutableArray<LayerHoldRoute> holds)
	{
		using var ids = new PooledDictionary<LayerReference, int>(LayerReference.LayerNameComparer);
		for (var i = 0; i < layers.Count; i++)
		{
			if (string.IsNullOrWhiteSpace(layers[i].Name) || !ids.TryAdd(layers[i], i))
			{
				throw new InvalidOperationException($"Layer name '{layers[i].Name}' is empty or defined more than once.");
			}
		}

		using var baseIds = new PooledList<int>(layers.Count);
		using var ancestries = new PooledList<ImmutableArray<int>>(layers.Count);
		baseIds.Add(-1);
		for (var i = 1; i < layers.Count; i++)
		{
			var layer = layers[i];
			baseIds.Add(Resolve(layer.BaseLayer ?? Layer.Main));
		}

		for (var i = 1; i < layers.Count; i++)
		{
			var seen = new bool[layers.Count];
			for (var next = i; next >= 0; next = baseIds[next])
			{
				if (seen[next])
				{
					throw new InvalidOperationException($"Layer '{layers[i].Name}' has a cycle in its base layers.");
				}
				seen[next] = true;
			}
		}
		ancestries.Add([0]);
		for (var i = 1; i < layers.Count; i++)
		{
			using var path = new PooledList<int>();
			for (var ancestor = i; ancestor >= 0; ancestor = baseIds[ancestor])
				path.Add(ancestor);
			var ancestry = new int[path.Count];
			for (var index = 0; index < path.Count; index++)
				ancestry[index] = path[path.Count - index - 1];
			ancestries.Add([..ancestry]);
		}

		foreach (var cycle in cycles)
		{
			if (cycle.Layers.IsDefaultOrEmpty)
			{
				throw new InvalidOperationException("A layer cycle must have at least one layer.");
			}
			foreach (var reference in cycle.Layers)
				Resolve(reference);
		}
		foreach (var hold in holds)
			Resolve(hold.Layer);

		var infos = new LayerRouteInfo[buttons.Length + axes.Length + macros.Length + zones.Length + mouse.Length + scroll.Length];
		var offset = 0;
		foreach (var entry in buttons)
			infos[offset++] = new(entry.LayerId, entry.Route.Source, entry.Route.Target);
		foreach (var entry in axes)
			infos[offset++] = new(entry.LayerId, AxisSourceEvent.KeyOf(entry.Route.Source), entry.Route.OutputBinding, true);
		foreach (var entry in macros)
			infos[offset++] = new(entry.LayerId, entry.Route.Binding, null);
		foreach (var entry in zones)
			infos[offset++] = new(entry.LayerId, AxisSourceEvent.KeyOf(entry.Route.Source), entry.Route.Target);
		foreach (var entry in mouse)
			infos[offset++] = new(entry.LayerId, AxisSourceEvent.KeyOf(entry.Route.Source), new MouseTargetEvent(entry.Route.Direction));
		foreach (var entry in scroll)
			infos[offset++] = new(entry.LayerId, AxisSourceEvent.KeyOf(entry.Route.Source), new ScrollTargetEvent(entry.Route.Axis, entry.Route.Unit));

		var selections = new LayerSelection[layers.Count];
		for (var root = 0; root < layers.Count; root++)
		{
			var active = new bool[infos.Length];
			var hiddenSources = new HashSet<object>();
			var hiddenTargets = new HashSet<object>();
			var claimedAxes = new HashSet<object>();
			for (var layerId = root; layerId >= 0; layerId = baseIds[layerId])
			{
				for (var index = 0; index < infos.Length; index++)
				{
					var info = infos[index];
					if (
						info.LayerId != layerId
						|| (info.Source is { } source && hiddenSources.Contains(source))
						|| (
							info.Target is { } target && (hiddenTargets.Contains(target)
							|| info.ExclusiveTarget && claimedAxes.Contains(target))
						)
					)
					{
						continue;
					}

					active[index] = true;
				}
				for (var index = 0; index < infos.Length; index++)
				{
					var info = infos[index];
					if (!active[index] || info.LayerId != layerId)
					{
						continue;
					}

					if (layers[layerId].HideSameSource && info.Source is { } source)
					{
						hiddenSources.Add(source);
					}

					if (layers[layerId].HideSameTarget && info.Target is { } target)
					{
						hiddenTargets.Add(target);
					}

					if (info is { ExclusiveTarget: true, Target: { } axisTarget })
					{
						claimedAxes.Add(axisTarget);
					}
				}
			}
			var start = 0;
			selections[root] = new LayerSelection(
				Slice(buttons.Length),
				Slice(axes.Length),
				Slice(macros.Length),
				Slice(zones.Length),
				Slice(mouse.Length),
				Slice(scroll.Length));
			continue;

			ImmutableArray<bool> Slice(int length)
			{
				var result = new bool[length];
				Array.Copy(active, start, result, 0, length);
				start += length;
				return [..result];
			}
		}

		using var lifecycleActionsOwner =  MemoryPool<LayerLifecycleActions>.Shared.Rent(layers.Count);
		var lifecycleActions = lifecycleActionsOwner.Memory.Span[..layers.Count];

		for (var index = 0; index < layers.Count; index++)
			lifecycleActions[index] = new(layers[index].OnActivated, layers[index].OnDeactivated);

		return new LayerRoutingTable(
			[.. selections],
			[.. ancestries],
			[.. lifecycleActions],
			ids.ToFrozenDictionary(LayerReference.LayerNameComparer),
			cycles,
			holds);

		int Resolve(LayerReference reference) => ids.TryGetValue(reference, out var id)
			? id
			: throw new InvalidOperationException($"Unknown layer '{reference.LayerName}'.");
	}
}