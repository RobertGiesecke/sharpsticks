using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Blocks of a whole input: a mode switches off everything inherited that one axis or button does. The use of
/// the input as a mode button, as a lever inside a modifier and as the second input of a merge goes on.
/// </summary>
public static class InputBlocks
{
	/// <summary>Says what a block of an input leaves alone.</summary>
	public const string NotBlocked = "Still works: this input as a mode button, as the lever of a blend or of a fine axis, and as the second input of a merged axis.";

	/// <summary>Whether a control of the Inputs tab is one that a mode can block.</summary>
	public static bool CanBlock(object? control) => control is AxisSourceDto or ButtonSourceDto and not IUnsupportedDto;

	/// <summary>Whether a block is one of the input, however the route reads it.</summary>
	public static bool IsOf(BlockDto block, object control) => (block, control) switch
	{
		({ Axis: DeviceAxisSourceDto blocked }, DeviceAxisSourceDto axis) => ProfileIds.Comparer.Equals(blocked.Device, axis.Device) && blocked.Axis == axis.Axis,
		({ Axis: ComputedAxisSourceDto blocked }, ComputedAxisSourceDto computed) => ProfileIds.Comparer.Equals(blocked.Source, computed.Source),
		({ Axis: { } blocked }, AxisSourceDto other) => blocked == other,
		({ Button: DeviceButtonSourceDto blocked }, DeviceButtonSourceDto button) => ProfileIds.Comparer.Equals(blocked.Device, button.Device) && blocked.Button == button.Button,
		({ Button: HatSourceDto blocked }, HatSourceDto hat) => blocked == hat with { Device = blocked.Device } && ProfileIds.Comparer.Equals(blocked.Device, hat.Device),
		({ Button: { } blocked }, ButtonSourceDto other) => blocked == other,
		_ => false,
	};

	/// <summary>The block of the input that the mode has itself.</summary>
	public static BlockDto? Own(LayerDto layer, object control) => layer.Blocks.OrEmpty().FirstOrDefault(block => IsOf(block, control));

	/// <summary>The nearest mode above this one that blocks the input, with its block.</summary>
	public static (LayerDto Layer, BlockDto Block)? Inherited(ProfileDocument document, LayerDto layer, object control)
	{
		var layers = document.Layers.OrEmpty();
		var current = Above(layer);
		for (var steps = 0; current is not null && steps <= layers.Length; steps++)
		{
			if (Own(current, control) is { } block)
			{
				return (current, block);
			}

			current = Above(current);
		}

		return null;

		LayerDto? Above(LayerDto below) => below.TakesOverNothing == true ? null : ModeTree.Find(layers, ModeTree.ParentId(below));
	}

	/// <summary>The input as a block names it: without the settings a route has for it.</summary>
	public static BlockDto? Of(object control) => control switch
	{
		DeviceAxisSourceDto axis => new() { Axis = new DeviceAxisSourceDto { Device = axis.Device, Axis = axis.Axis } },
		ComputedAxisSourceDto computed => new() { Axis = new ComputedAxisSourceDto { Source = computed.Source } },
		AxisSourceDto axis and not IUnsupportedDto => new() { Axis = axis },
		ButtonSourceDto button and not IUnsupportedDto => new() { Button = button },
		_ => null,
	};

	public static ProfileDocument Block(ProfileDocument document, string layerId, object control) =>
		ModeEdits.Change(document, layerId, layer => Own(layer, control) is not null || Of(control) is not { } block ? layer
			: layer with { Blocks = layer.Blocks.OrEmpty().Add(block) });

	public static ProfileDocument Unblock(ProfileDocument document, string layerId, object control) =>
		ModeEdits.Change(document, layerId, layer => layer.Blocks.OrEmpty().RemoveAll(block => IsOf(block, control)) is var rest && rest.Length == layer.Blocks.OrEmpty().Length ? layer
			: layer with { Blocks = rest.IsEmpty ? null : rest });

	/// <summary>The input that a block names, for the link to it. Null for a block of one route.</summary>
	public static object? Control(BlockDto block) => (object?)block.Axis ?? block.Button;
}
