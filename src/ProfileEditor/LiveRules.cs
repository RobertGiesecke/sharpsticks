using System.Collections.Immutable;
using Microsoft.AspNetCore.Components;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Which rule of an output counts now. No live value says that, but the page has everything that the rules read.</summary>
internal sealed class RulesNow
{
	/// <summary>Works it out from the inputs and the mode.</summary>
	/// <param name="Key">Of the input. Null for a mode, and for an input that isn't among the live values.</param>
	/// <param name="Mode">Null for an input.</param>
	/// <param name="IsKnown">False for one that this page can't work out.</param>
	private readonly record struct Condition(string? Key, string? Mode, bool IsKnown, AxisPlace? Along, ImmutableArray<OutputZoneDto> Zones)
	{
		/// <summary>In place of a key and a mode.</summary>
		public ExpressionNow? Expression { get; init; }

		/// <summary>Without the margin at the edges that the running profile has. Where nobody can tell, it holds.</summary>
		public bool IsInZone(LiveValues values) => Zones.IsDefault || Along?.Read(values) is not { } at || RuleZones.At(Zones, at) >= 0;
	}

	private readonly ImmutableArray<Condition> _Conditions;
	private readonly ImmutableArray<LayerDto> _Modes;

	public RulesNow(Workspace work, ValueOutputDto output)
	{
		var text = new RouteText(work.Document);
		_Modes = work.Layers;
		_Conditions =
		[
			..output.Rules.OrEmpty().Select(rule => rule.When switch
			{
				LayerConditionDto mode => new Condition(null, mode.Layer, true, Along(rule), rule.Zones ?? default),
				InputConditionDto { Source: ExpressionSourceDto expression } => new(null, null, true, Along(rule), rule.Zones ?? default) { Expression = new(work, expression) },
				InputConditionDto input when ControlsModel.Find(work, text.Source(input.Source)) is { } spot => new(LiveControl.KeyOf(spot.Group, spot.Origin), null, true, Along(rule), rule.Zones ?? default),
				null when rule.Along is not null => new(null, null, true, Along(rule), rule.Zones ?? default),
				_ => default,
			}),
		];
		Keys = [.._Conditions.Select(static condition => condition.Key).Concat(_Conditions.Select(static condition => condition.Along?.Key)).OfType<string>().Concat(_Conditions.SelectMany(static condition => condition.Expression?.Keys ?? [])).Distinct()];

		AxisPlace? Along(OutputRuleDto rule) => rule.Along is { } axis ? new AxisPlace(work, axis) : null;
	}

	/// <summary>The inputs, by their <see cref="LiveControl.Key"/>.</summary>
	public ImmutableArray<string> Keys { get; }

	/// <returns>-1 if none counts. Null if nobody can tell.</returns>
	public int? Find(LiveValues? values)
	{
		if (values is not ({ IsRunning: true } or { IsWatch: true }))
		{
			return null;
		}

		for (var index = 0; index < _Conditions.Length; index++)
		{
			var condition = _Conditions[index];
			var (key, mode, isKnown, along, _) = condition;
			if (!isKnown)
			{
				return null;
			}

			var holds = condition.Expression is { } expression ? expression.Find(values) == true : mode is not null ? IsActive(mode, values.Mode ?? LayerDto.MainId) : key is null || (values.Controls.Of(key)?.Value is { } value && value != 0.0);
			if (holds && along?.HasData(values) != false && condition.IsInZone(values))
			{
				return index;
			}
		}

		return -1;
	}

	/// <summary>Where the axis of a rule is, see <see cref="AxisPlace.Find"/>. Null for a rule without one.</summary>
	public double? PlaceOf(int rule, LiveValues? values) =>
		values is { IsRunning: true } or { IsWatch: true } && rule >= 0 && rule < _Conditions.Length ? _Conditions[rule].Along?.Find(values) : null;

	/// <summary>A mode is also active while one is that is based on it.</summary>
	private bool IsActive(string mode, string active)
	{
		string? current = active;
		for (var steps = 0; current is not null && steps <= _Modes.Length; steps++)
		{
			if (ProfileIds.Comparer.Equals(current, mode))
			{
				return true;
			}

			current = ModeTree.Find(_Modes, current) is { } layer ? ModeTree.ParentId(layer) : null;
		}

		return false;
	}
}

/// <summary>A small component about the rule of an output that counts now.</summary>
public abstract class LiveRulePart : LivePart
{
	private (ProfileDocument Document, ValueOutputDto Output, RulesNow Rules)? _Rules;

	[Parameter, EditorRequired] public Workspace Work { get; set; } = null!;
	[Parameter, EditorRequired] public ValueOutputDto Output { get; set; } = null!;

	/// <summary>See <see cref="RulesNow.Find"/>.</summary>
	protected int? Now { get; private set; }

	/// <summary>Where the axis of that rule is, see <see cref="RulesNow.PlaceOf"/>.</summary>
	protected double? At { get; private set; }

	/// <summary>The same for any rule, whether it counts or not.</summary>
	protected double? PlaceOf(int rule) => _Rules?.Rules.PlaceOf(rule, Values);

	protected override string Key => LiveValues.ModeKey;

	protected override ImmutableArray<string> MoreKeys => _Rules is { } known ? known.Rules.Keys : [];

	protected override void OnParametersSet()
	{
		if (_Rules is not { } known || !ReferenceEquals(known.Document, Work.Document) || !ReferenceEquals(known.Output, Output))
		{
			_Rules = (Work.Document, Output, new(Work, Output));
		}

		base.OnParametersSet();
	}

	protected override bool Update()
	{
		var before = (Now, At);
		Now = _Rules?.Rules.Find(Values);
		At = Now is { } rule ? PlaceOf(rule) : null;
		return (Now, At) != before;
	}
}
