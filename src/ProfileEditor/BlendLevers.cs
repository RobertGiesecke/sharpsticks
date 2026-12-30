using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The levers of a blend inside a modifier, at any depth, for a slider of their own.</summary>
/// <param name="Levers">As the blend has them.</param>
/// <param name="Axes">The axes that the slider moves.</param>
public sealed record BlendLevers(ImmutableArray<ModifierDto> Levers, LeverAxes Axes)
{
	/// <summary>
	/// Those of all blends, also of the sides and the steps that aren't shown: the values below the graph depend on them too.
	/// Blends with the same levers have one slider. There is none for a lever that isn't the value of an axis.
	/// </summary>
	public static ImmutableArray<BlendLevers> Of(ProfileDocument document, ModifierDto? modifier, CustomKinds? kinds) =>
	[
		..ModifierStages.Blends(document, modifier)
			.Select(blend => blend.Factors.OrEmpty())
			.Select(levers => LeverAxes.Of(document, levers, kinds) is { } axes ? new BlendLevers(levers, axes) : null)
			.OfType<BlendLevers>()
			.DistinctBy(static levers => levers.Axes.Key),
	];
}