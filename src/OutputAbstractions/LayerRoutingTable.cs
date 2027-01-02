using System.Buffers;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.OutputAbstractions;

/// <param name="Origins">Null unless the profile has <see cref="LayerOverrides"/>.</param>
internal readonly record struct LayerRoute<T>(T Route, int LayerId, List<LayerRouteOrigin>? Origins = null) where T : IRoute;

internal readonly record struct LayerRouteInfo(int LayerId, object? Source, object? Target, List<LayerRouteOrigin>? Origins, bool ExclusiveTarget = false);

internal readonly record struct AxisSourceEvent(int DeviceId, Axis Axis)
{
	/// <summary>
	/// The key "same source" compares by: a joystick axis is the same source whatever its
	/// invert/deadzone settings, and so is a computed one; any other source compares by its own equality.
	/// </summary>
	public static object KeyOf(IAxisSource source) => source switch
	{
		AxisBinding binding => new AxisSourceEvent(binding.DeviceId, binding.Axis),
		ComputedAxisBinding computed => computed.Source,
		_ => source,
	};

	/// <summary>The steps of an axis are the axis, also if they are something else for the frame loop.</summary>
	public static object? KeyOf(IButtonSource? source) => source is ComparedState { Value: StepPresses steps } ? KeyOf(steps.Axis) : source;
}
internal readonly record struct MouseTargetEvent(MouseDirection Direction);
internal readonly record struct ScrollTargetEvent(ScrollAxis Axis, MouseScrollUnit Unit);

internal sealed record LayerSelection(
	ImmutableArray<bool> Buttons,
	ImmutableArray<bool> Axes,
	ImmutableArray<bool> Macros,
	ImmutableArray<bool> Zones,
	ImmutableArray<bool> Mouse,
	ImmutableArray<bool> Scroll,
	ImmutableArray<AxisOutputState> Outputs);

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
	internal ImmutableArray<LayerBackRoute> Backs { get; private init; }

	/// <summary>The layer that is chosen when the runtime starts.</summary>
	internal int Start { get; private init; }

	/// <summary>For each output axis one of the axis routes that write to it. In the order of <see cref="LayerSelection.Outputs"/>.</summary>
	internal ImmutableArray<int> AxisOutputs { get; }

	/// <summary>The layer that each axis route belongs to, in the order of <see cref="LayerSelection.Axes"/>.</summary>
	internal ImmutableArray<int> AxisLayers { get; private init; }

	internal ImmutableArray<int> MouseLayers { get; private init; }
	internal ImmutableArray<int> ScrollLayers { get; private init; }

	private LayerRoutingTable(ImmutableArray<LayerSelection> selections, ImmutableArray<ImmutableArray<int>> ancestries,
		ImmutableArray<LayerLifecycleActions> lifecycleActions, FrozenDictionary<LayerReference, int> layerIds,
		ImmutableArray<LayerCycleRoute> cycles, ImmutableArray<LayerHoldRoute> holds, ImmutableArray<int> axisOutputs)
	{
		Selections = selections;
		Ancestries = ancestries;
		LifecycleActions = lifecycleActions;
		LayerIds = layerIds;
		Cycles = cycles;
		Holds = holds;
		AxisOutputs = axisOutputs;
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
		ImmutableArray<LayerHoldRoute> holds,
		LayerOverrides? overrides = null,
		ImmutableArray<LayerBackRoute> backs = default,
		LayerReference? startLayer = null)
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
		overrides?.Resolve(layers, ancestries);

		var infos = new LayerRouteInfo[buttons.Length + axes.Length + macros.Length + zones.Length + mouse.Length + scroll.Length];
		var offset = 0;
		foreach (var entry in buttons)
			infos[offset++] = new(entry.LayerId, AxisSourceEvent.KeyOf(entry.Route.Source), entry.Route.Target, entry.Origins);
		foreach (var entry in axes)
			infos[offset++] = new(entry.LayerId, AxisSourceEvent.KeyOf(entry.Route.Source), entry.Route.OutputBinding, entry.Origins, true);
		foreach (var entry in macros)
			infos[offset++] = new(entry.LayerId, entry.Route.Binding, null, entry.Origins);
		foreach (var entry in zones)
			infos[offset++] = new(entry.LayerId, AxisSourceEvent.KeyOf(entry.Route.Source), entry.Route.Target, entry.Origins);
		foreach (var entry in mouse)
			infos[offset++] = new(entry.LayerId, AxisSourceEvent.KeyOf(entry.Route.Source), new MouseTargetEvent(entry.Route.Direction), entry.Origins);
		foreach (var entry in scroll)
			infos[offset++] = new(entry.LayerId, AxisSourceEvent.KeyOf(entry.Route.Source), new ScrollTargetEvent(entry.Route.Axis, entry.Route.Unit), entry.Origins);

		var selections = new LayerSelection[layers.Count];
		// The bases first: what a layer takes out depends on what works in its base.
		foreach (var root in Enumerable.Range(0, layers.Count).OrderBy(layerId => ancestries[layerId].Length))
		{
			var active = new bool[infos.Length];
			var takenOut = overrides?.FindTakenOut(infos, layers, root);
			var hiddenSources = new HashSet<object>();
			var hiddenTargets = new HashSet<object>();
			var claimedAxes = new HashSet<object>();
			for (var layerId = root; layerId >= 0; layerId = layers[layerId].TakesOverNothing ? -1 : baseIds[layerId])
			{
				for (var index = 0; index < infos.Length; index++)
				{
					var info = infos[index];
					if (
						info.LayerId != layerId
						|| takenOut?[index] == true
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

					if (layers[layerId].HideSameSource && info.Source is { } source && overrides?.HidesSameSource(info) != false)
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
			overrides?.SetActive(root, active);
			var start = 0;
			selections[root] = new LayerSelection(
				Slice(buttons.Length),
				Slice(axes.Length),
				Slice(macros.Length),
				Slice(zones.Length),
				Slice(mouse.Length),
				Slice(scroll.Length),
				[]);
			continue;

			ImmutableArray<bool> Slice(int length)
			{
				var result = new bool[length];
				Array.Copy(active, start, result, 0, length);
				start += length;
				return [..result];
			}
		}

		using var axisOutputs = new PooledList<int>();
		var axisInfos = infos.AsSpan(buttons.Length, axes.Length);
		using var outputPlaces = new PooledDictionary<object, int>();
		for (var axis = 0; axis < axisInfos.Length; axis++)
		{
			if (outputPlaces.TryAdd(axisInfos[axis].Target!, axisOutputs.Count))
				axisOutputs.Add(axis);
		}
		for (var layerId = 0; layerId < layers.Count; layerId++)
		{
			var outputs = new AxisOutputState[axisOutputs.Count];
			Array.Fill(outputs, new(-1, BlockedAxisOutput.Center));
			overrides?.FindRests(axisInfos, layerId, (layer, axis) => selections[layer].Axes[axis],
				(axis, rest) => outputs[outputPlaces[axes[axis].Route.OutputBinding]] = new(-1, rest));
			for (var axis = 0; axis < axisInfos.Length; axis++)
			{
				if (selections[layerId].Axes[axis])
					outputs[outputPlaces[axisInfos[axis].Target!]] = new(axis, BlockedAxisOutput.Center);
			}
			selections[layerId] = selections[layerId] with { Outputs = [..outputs] };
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
			holds,
			[..axisOutputs.Span])
		{
			AxisLayers = [..axes.Select(static entry => entry.LayerId)],
			MouseLayers = [..mouse.Select(static entry => entry.LayerId)],
			ScrollLayers = [..scroll.Select(static entry => entry.LayerId)],
			Backs = backs.IsDefault ? [] : backs,
			Start = startLayer is { } chosen ? Resolve(chosen) : 0,
		};

		int Resolve(LayerReference reference) => ids.TryGetValue(reference, out var id)
			? id
			: throw new InvalidOperationException($"Unknown layer '{reference.LayerName}'.");
	}
}