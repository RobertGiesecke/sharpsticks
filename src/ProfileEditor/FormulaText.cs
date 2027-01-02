using System.Collections.Immutable;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace SharpSticks.ProfileEditor;

/// <summary>A formula with its colors: what is one thing is a box, and what is true now is underlined.</summary>
public sealed class FormulaText : LivePart
{
	private (Workspace Work, Formula Formula)? _Shown;
	private ExpressionNow?[] _Parts = [];
	private bool[] _Now = [];
	private ImmutableArray<string> _Keys = [];

	[Parameter, EditorRequired] public Workspace Work { get; set; } = null!;
	[Parameter, EditorRequired] public Formula Formula { get; set; } = null!;

	/// <summary>Where something is missing at the end, a place for it is shown.</summary>
	[Parameter] public bool IsEdited { get; set; }

	/// <summary>A mistake isn't marked, because somebody is still writing there.</summary>
	[Parameter] public bool HidesMistake { get; set; }

	/// <summary>A box was clicked. All of them lie above the field, which gets everything else.</summary>
	[Parameter] public EventCallback<FormulaName> OnBox { get; set; }

	/// <summary>The card of a box opens while the pointer is on it.</summary>
	[CascadingParameter] public ControlCards? Cards { get; set; }

	private static int _Count;
	private readonly string _Id = $"formula-box-{Interlocked.Increment(ref _Count)}";

	protected override string Key => LiveValues.ModeKey;

	protected override ImmutableArray<string> MoreKeys => _Keys;

	protected override void OnParametersSet()
	{
		if (_Shown is not var (work, formula) || !ReferenceEquals(work, Work) || !ReferenceEquals(formula, Formula))
		{
			_Shown = (Work, Formula);
			_Parts = [..Formula.Names.Select(name => name.Part is { } part ? new ExpressionNow(Work, part) : null)];
			_Now = new bool[_Parts.Length];
			_Keys = [.._Parts.OfType<ExpressionNow>().SelectMany(static part => part.Keys).Distinct()];
			Update();
		}

		base.OnParametersSet();
	}

	protected override bool Update()
	{
		var hasChanged = false;
		for (var index = 0; index < _Parts.Length; index++)
		{
			var now = _Parts[index]?.Find(Values) == true;
			hasChanged |= now != _Now[index];
			_Now[index] = now;
		}

		return hasChanged;
	}

	protected override void BuildRenderTree(RenderTreeBuilder builder)
	{
		// By hand, because each space counts here.
		builder.OpenElement(0, "pre");
		builder.AddAttribute(1, "aria-hidden", "true");
		builder.AddAttribute(2, "class", "formula-text");
		foreach (var (from, to, look) in Looks())
		{
			builder.OpenElement(3, "span");
			builder.AddAttribute(4, "class", look);
			builder.AddContent(5, Formula.Text[from..to]);
			builder.CloseElement();
			if (!IsEdited && Formula.Units.FirstOrDefault(number => number.To == to) is { Unit: { } shown })
			{
				builder.OpenElement(6, "span");
				builder.AddAttribute(7, "class", "unit");
				builder.AddContent(8, $"\u00a0{shown}");
				builder.CloseElement();
			}
		}

		if (IsEdited && Formula.Units is [.., var (end, unit)] && Formula.Text.AsSpan(end).IsWhiteSpace())
		{
			// Only behind the last number: anywhere else, the rest of the text wouldn't be where the field has it.
			builder.OpenElement(6, "span");
			builder.AddAttribute(7, "class", "unit");
			builder.AddContent(8, $" {unit}");
			builder.CloseElement();
		}

		if (IsEdited && Formula.Problem is { IsMissing: true } && Formula.Tokens is not [.., { Kind: FormulaTokenKind.Number }] && (Formula.Text.Length == 0 || Formula.Text[^1] is '(' || char.IsWhiteSpace(Formula.Text[^1])))
		{
			builder.OpenElement(6, "span");
			builder.AddAttribute(7, "class", "ghost");
			builder.AddContent(8, "choose a value");
			builder.CloseElement();
		}

		// Without it, an empty last line has no height.
		builder.AddContent(9, "\n");
		builder.CloseElement();
		BuildBoxes(builder);
	}

	/// <summary>The boxes again, where the pointer can find them: the field lies above the text.</summary>
	private void BuildBoxes(RenderTreeBuilder builder)
	{
		if (!Formula.Names.Any(static name => name.IsBox))
		{
			return;
		}

		builder.OpenElement(10, "pre");
		builder.AddAttribute(11, "aria-hidden", "true");
		builder.AddAttribute(12, "class", "formula-tips");
		var (at, number) = (0, 0);
		foreach (var name in Formula.Names.Where(static name => name.IsBox))
		{
			var id = $"{_Id}-{number++}";
			builder.AddContent(13, WithUnits(at, name.From));
			builder.OpenElement(14, "span");
			builder.SetKey(number);
			builder.AddAttribute(15, "id", id);
			builder.AddAttribute(16, "class", "formula-box");
			builder.AddAttribute(17, "title", name.Term.Short is null ? null : name.Term.Whole);
			builder.AddMultipleAttributes(18, Cards?.On(id, SubjectOf(name.Term), CardOn.Text));
			if (OnBox.HasDelegate)
			{
				builder.AddAttribute(19, "onclick", EventCallback.Factory.Create(this, () => OnBox.InvokeAsync(name)));
				// The text keeps the focus.
				builder.AddAttribute(20, "onmousedown", EventCallback.Factory.Create(this, static () => { }));
				builder.AddEventPreventDefaultAttribute(21, "onmousedown", true);
			}

			builder.AddContent(22, Formula.Text[name.From..name.To]);
			builder.CloseElement();
			at = name.To;
		}

		builder.AddContent(23, WithUnits(at, Formula.Text.Length));
		builder.CloseElement();
	}

	private CardSubject? SubjectOf(FormulaTerm term) => term.Source is LayerSourceDto mode
		? ModeTree.Find(Work.Layers, mode.Layer) is null ? null : new CardSubject.Mode(mode.Layer)
		: new RouteText(Work.Document).SourceOf(term.Source) is { Control: not null } end ? end : null;

	/// <summary>A part of the text as it is shown. The units aren't in the text itself.</summary>
	private string WithUnits(int from, int to)
	{
		var text = Formula.Text[from..to];
		foreach (var (end, unit) in Formula.Units.Where(number => !IsEdited && number.To > from && number.To <= to).OrderByDescending(static number => number.To))
		{
			text = text.Insert(end - from, $"\u00a0{unit}");
		}

		return text;
	}

	/// <summary>The text in pieces of one look each.</summary>
	private IEnumerable<(int From, int To, string? Look)> Looks()
	{
		var marks = new List<(int From, int To, string Look)>();
		for (var index = 0; index < Formula.Names.Count; index++)
		{
			var name = Formula.Names[index];
			if (name.IsBox)
			{
				// The device before the name is of less interest.
				var group = name.Term.Group.Length + 1;
				if (name.Term.Label.Length > group && name.Term.Label[group - 1] == '.' && name.Term.Label.StartsWith(name.Term.Group, StringComparison.Ordinal))
				{
					marks.Add((name.From + 1, name.From + 1 + group, "of"));
				}
			}

			if (_Now.ElementAtOrDefault(index))
			{
				marks.Add((name.PartFrom, name.PartTo, "yes"));
			}
		}

		// Also what the profile doesn't have any more.
		marks.AddRange(Formula.Tokens.Where(token => token.Kind == FormulaTokenKind.Name && Formula.Text[token.From] == '[')
			.SelectMany(static token => ((int, int, string)[])[(token.From, token.To, "chip"), (token.From, token.From + 1, "first"), (token.To - 1, token.To, "last")]));
		marks.AddRange(Formula.Tokens.Where(static token => token.Kind is FormulaTokenKind.And or FormulaTokenKind.Or or FormulaTokenKind.Not or FormulaTokenKind.True or FormulaTokenKind.False).Select(static token => (token.From, token.To, "kw")));
		if (!HidesMistake && Formula.Problem is { IsMissing: false } problem)
		{
			marks.Add((problem.From, problem.To, "wrong"));
		}

		int[] ends = [..marks.SelectMany(static mark => (int[])[mark.From, mark.To]).Concat(Formula.Units.Select(static number => number.To)).Append(0).Append(Formula.Text.Length).Distinct().Order()];
		return ends.Zip(ends.Skip(1)).Select(piece =>
		{
			var look = string.Join(' ', marks.Where(mark => mark.From <= piece.First && mark.To >= piece.Second).Select(static mark => mark.Look));
			return (piece.First, piece.Second, look.Length == 0 ? null : look);
		});
	}
}
