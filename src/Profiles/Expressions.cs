namespace SharpSticks.Profiles;

/// <summary>Where a profile can have an expression, see <see cref="ExpressionSourceDto"/>.</summary>
public static class Expressions
{
	public static bool IsIn(ProfileDocument document) =>
		document.Computed?.Values.Any(static source => source is { Type: BuiltInSources.Expression, Package: null }) == true
		|| document.LayerControls.OrEmpty().Any(static control => control.Source is ExpressionSourceDto)
		|| document.ValueOutputs.OrEmpty().Any(static output => output.Rules.OrEmpty().Any(static rule => rule.When is InputConditionDto { Source: ExpressionSourceDto }));

	/// <summary>The one that is true while the other one is false. What has an opposite of its own gets no <see cref="NotSourceDto"/>.</summary>
	public static ButtonSourceDto Not(ButtonSourceDto source) => source switch
	{
		NotSourceDto not => not.Source,
		GroupSourceDto group => group with { Of = CombinedState.Opposite(group.Of) },
		CompareSourceDto compare => compare with { Sign = ComparedState.Opposite(compare.Sign) },
		_ => new NotSourceDto { Source = source },
	};

	/// <summary>Everything in the expression that isn't a part of one itself: buttons, states, and the modes and comparisons.</summary>
	public static IEnumerable<ButtonSourceDto> Leaves(ButtonSourceDto source) => source switch
	{
		GroupSourceDto group => group.Parts.OrEmpty().SelectMany(Leaves),
		NotSourceDto not => Leaves(not.Source),
		_ => [source],
	};

	/// <summary>The inputs that it reads: buttons and states, and the axes that are compared. Not the modes.</summary>
	public static IEnumerable<object> Inputs(ButtonSourceDto source) => Leaves(source).SelectMany(static leaf => leaf switch
	{
		CompareSourceDto { Other: { } other } compare => (object[])[compare.Value, other],
		CompareSourceDto compare => [compare.Value],
		LayerSourceDto => [],
		_ => [leaf],
	});
}
