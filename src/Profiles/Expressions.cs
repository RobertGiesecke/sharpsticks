namespace SharpSticks.Profiles;

/// <summary>Where a profile can have an expression, see <see cref="ExpressionSourceDto"/>.</summary>
public static class Expressions
{
	public static bool IsIn(ProfileDocument document) =>
		document.Computed?.Values.Any(static source => source is { Type: BuiltInSources.Expression, Package: null }) == true
		|| document.LayerControls.OrEmpty().Any(static control => control.Source is ExpressionSourceDto)
		|| document.PausedWhile is ExpressionSourceDto
		|| document.ValueOutputs.OrEmpty().Any(static output => output.Rules.OrEmpty().Any(static rule => rule.When is InputConditionDto { Source: ExpressionSourceDto }));

	/// <summary>The one that is true while the other one is false. What has an opposite of its own gets no <see cref="NotSourceDto"/>.</summary>
	public static ButtonSourceDto Not(ButtonSourceDto source) => source switch
	{
		NotSourceDto not => not.Source,
		GroupSourceDto group => group with { Of = CombinedState.Opposite(group.Of) },
		CompareSourceDto compare => compare with { Sign = ComparedState.Opposite(compare.Sign) },
		// What isn't in a range is below it or above it, and no other range says that.
		RangeSourceDto => new GroupSourceDto { Of = CombinationKind.None, Parts = [source] },
		_ => new NotSourceDto { Source = source },
	};

	/// <summary>Whether it has something that versions before <see cref="ProfileDocument.RangeFormatVersion"/> don't know.</summary>
	internal static bool HasRange(ProfileDocument document) =>
		document.Computed?.Values.Any(static source => source is { Type: BuiltInSources.Expression, Package: null } && Has(BuiltInSources.ConditionIn(source))) == true
		|| document.LayerControls.OrEmpty().Any(static control => Has(control.Source))
		|| Has(document.PausedWhile)
		|| document.ValueOutputs.OrEmpty().Any(static output => output.Rules.OrEmpty().Any(static rule => Has((rule.When as InputConditionDto)?.Source)));

	private static bool Has(ButtonSourceDto? source) => source is ExpressionSourceDto && Leaves(source).Any(static leaf => leaf is RangeSourceDto);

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
		PressSourceDto { While: { } condition } press => Inputs(press.Source).Concat(Inputs(condition)),
		PressSourceDto press => Inputs(press.Source),
		CompareSourceDto { Other: { } other } compare => [compare.Value, other],
		CompareSourceDto compare => [compare.Value],
		RangeSourceDto range => [range.Value, ..((AxisSourceDto?[])[range.Lower.Other, range.Upper.Other]).OfType<AxisSourceDto>()],
		LayerSourceDto => [],
		_ => (object[])[leaf],
	});
}
