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
	private readonly record struct Condition(string? Key, string? Mode);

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
				LayerConditionDto mode => new Condition(null, mode.Layer),
				InputConditionDto input when ControlsModel.Find(work, text.Source(input.Source)) is { } spot => new(LiveControl.KeyOf(spot.Group, spot.Origin), null),
				_ => default,
			}),
		];
		Keys = [.._Conditions.Select(static condition => condition.Key).OfType<string>().Distinct()];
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
			var (key, mode) = _Conditions[index];
			if (key is null && mode is null)
			{
				return null;
			}

			if (mode is not null ? IsActive(mode, values.Mode ?? LayerDto.MainId) : values.Controls.Of(key)?.Value is { } value && value != 0.0)
			{
				return index;
			}
		}

		return -1;
	}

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
		var before = Now;
		Now = _Rules?.Rules.Find(Values);
		return Now != before;
	}
}
