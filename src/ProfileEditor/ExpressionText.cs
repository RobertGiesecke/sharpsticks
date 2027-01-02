using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>An expression as a text, such as "not Gear down and (BrakeLever &lt; 0.2 or Landing)". It is only shown: the profile has the parts.</summary>
public static class ExpressionText
{
	/// <summary>The name of a state is cut off here. Lists cut it further where they have less room.</summary>
	private const int MostInName = 60;

	/// <summary>The signs that an axis is compared with. It is hardly ever exactly at a place.</summary>
	public static string Sign(CompareSign sign) => sign switch
	{
		CompareSign.Less => "<", CompareSign.LessOrEqual => "≤", CompareSign.Greater => ">", CompareSign.GreaterOrEqual => "≥", CompareSign.Equal => "=", CompareSign.NotEqual => "≠",
		_ => "?",
	};

	public static string Group(CombinationKind kind) => kind switch
	{
		CombinationKind.All => "All of these", CombinationKind.Any => "Any of these", CombinationKind.None => "None of these", CombinationKind.NotAll => "Not all of these",
		_ => "Unknown",
	};

	/// <summary>Where an axis begins and ends, as the expression reads it.</summary>
	public static (double Low, double High) Range(Workspace work, AxisSourceDto axis) => (RouteReading.InModifier(work.Document, axis, work.Kinds) switch
	{
		DeviceAxisSourceDto { Mode: AxisMode.Unsigned } => 0.0,
		ComputedAxisSourceDto computed when ComputedInputs.IsUncentered(work.Document, work.Kinds, computed.Source) => 0.0,
		_ => -1.0,
	}, 1.0);

	/// <summary>All of it, for a text that somebody reads and doesn't edit.</summary>
	public static string Describe(ProfileDocument document, ButtonSourceDto tree) => Describe(document, tree, 0);

	internal static string Describe(ProfileDocument document, ButtonSourceDto tree, int depth) => Write(ExpressionTree.Tidy(tree), source => Name(document, source, depth), value => CustomNames.UnitOf(document, value), isInside: false);

	/// <summary>An input where there is no heading above it: without the extension, unless something else has the name too.</summary>
	public static string NameOf(ProfileDocument document, object source) =>
		DirectSources.IsDirect(ComputedInputs.IdIn(source)) ? Name(document, source, 0) : new RouteText(document).SourceOf(source).Full;

	/// <summary>Whether something that is read directly has to say which extension it is of, because something else has the name too.</summary>
	public static bool NeedsGroup(ProfileDocument document, object source) => IsTwice(document, new RouteText(document).SourceOf(source).Name, isState: false);

	public static string Cut(string text) => text.Length <= MostInName ? text : string.Concat(text.AsSpan(0, MostInName - 1).TrimEnd(), "…");

	private static string Write(ButtonSourceDto part, Func<object, string> nameOf, Func<AxisSourceDto, string?> unitOf, bool isInside)
	{
		switch (part)
		{
			case GroupSourceDto group:
				var parts = group.Parts.OrEmpty();
				var isTurned = group.Of is CombinationKind.None or CombinationKind.NotAll;
				var text = parts.IsEmpty ? "nothing yet"
					: string.Join(group.Of is CombinationKind.All or CombinationKind.NotAll ? " and " : " or ", parts.Select(inner => Write(inner, nameOf, unitOf, parts.Length > 1)));
				return isTurned ? parts.Length == 1 && parts[0] is not (GroupSourceDto or CompareSourceDto or RangeSourceDto or NotSourceDto) ? $"not {text}" : $"not ({text})"
					: isInside && parts.Length > 1 ? $"({text})" : text;
			case NotSourceDto not:
				return $"not {Write(not.Source, nameOf, unitOf, isInside: true)}";
			case CompareSourceDto compare:
				return $"{nameOf(compare.Value)} {Sign(compare.Sign)} {(compare.Other is { } other ? nameOf(other) : compare.Number is { } number ? WithUnit(number, compare.Value) : "?")}";
			case RangeSourceDto range:
				return $"{End(range.Lower)} {Than(range.Lower)} {nameOf(range.Value)} {Than(range.Upper)} {(range.Upper is { Other: null, Number: { } high } ? WithUnit(high, range.Value) : End(range.Upper))}";
			default:
				return nameOf(part);
		}

		string End(RangeLimitDto limit) => limit.Other is { } other ? nameOf(other) : limit.Number is { } number ? Number(number) : "?";

		string WithUnit(double number, AxisSourceDto value) => unitOf(value) is { } unit ? $"{Number(number)} {unit}" : Number(number);

		static string Than(RangeLimitDto limit) => Sign(limit.IsIncluded ? CompareSign.LessOrEqual : CompareSign.Less);
	}

	public static string Number(double number) => number.ToString("0.#########", CultureInfo.InvariantCulture).Replace('-', '−');

	private static string Name(ProfileDocument document, object source, int depth)
	{
		if (source is LayerSourceDto mode)
		{
			var called = ModeTree.Name(document.Layers.OrEmpty(), mode.Layer);
			return IsTwice(document, called, isState: false) ? Of(PickerExpressions.ModesGroup, called) : Plain(called);
		}

		// A text inside of the text would read like a part of this one.
		if (ComputedInputs.IdIn(source) is { } id && States.Find(document, id) is { } state)
		{
			return States.ShortOf(document, source) ?? (States.Name(document, state, depth + 1) is var name && state.Name is { Length: > 0 } && IsTwice(document, name, isState: true) ? Of(States.GroupName, name) : Plain(name));
		}

		var end = new RouteText(document).SourceOf(source);
		return DirectSources.IsDirect(ComputedInputs.IdIn(source)) ? IsTwice(document, end.Name, isState: false) ? Of(end.Group, end.Name) : Plain(end.Name)
			: end.IsNamed && !IsTwice(document, end.Name, isState: false) || !end.IsNamed && States.AliasOf(source) is null ? Plain(end.Name) : Of(end.Group, end.Name);

		static string Of(string group, string name) => Plain($"{group}.{name}");

		// In brackets only if it would read like more than one part. A formula that somebody writes has them always.
		static string Plain(string name) => Formula.IsWritten(name) ? $"[{name}]" : name;
	}

	private static readonly ConditionalWeakTable<ProfileDocument, (HashSet<string> All, HashSet<string> States)[]> _Twice = [];

	/// <summary>Whether something else has the name too. A state only shares it with other states, because a formula takes the state then.</summary>
	private static bool IsTwice(ProfileDocument document, string name, bool isState)
	{
		var twice = _Twice.GetValue(document, static document =>
		{
			string?[] states = [..(document.Computed?.Values ?? []).Where(States.Is).Select(static state => state.Name)];
			var others = (document.Devices?.Values ?? []).SelectMany(static device => (IEnumerable<string?>)
				[
					..(device.Axes?.Values ?? []).Select(static axis => axis.Name), ..(device.Buttons?.Values ?? []).Select(static button => button.Name), ..(device.Hats?.Values ?? []).Select(static hat => hat.Name),
				])
				.Concat((document.Computed?.Values ?? []).Where(static source => !States.Is(source) && source.Name is { Length: > 0 }).Select(static source => source.Name))
				.Concat((document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).Where(static source => DirectSources.IsDirect(source.Key)).Select(source => CustomNames.Direct(document, source.Value).Name))
				.Concat(document.Layers.OrEmpty().Select(static layer => layer.Name));
			return [(Of(states.Concat(others)), Of(states))];
		})[0];
		return (isState ? twice.States : twice.All).Contains(FormulaScope.Key(name));

		static HashSet<string> Of(IEnumerable<string?> names) =>
			[..names.Where(static name => !string.IsNullOrEmpty(name)).GroupBy(static name => FormulaScope.Key(name!)).Where(static same => same.Skip(1).Any()).Select(static same => same.Key)];
	}
}
