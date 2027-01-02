using System.Collections.Immutable;
using System.Text;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Something that a formula can name: a state, a button, a mode or an axis.</summary>
/// <param name="Group">The device, or "States" or "Modes".</param>
/// <param name="Name">The user's name for it. Null if it has none.</param>
/// <param name="Control">The word that the device has for it. Null if it has none of its own.</param>
/// <param name="Source">An <see cref="AxisSourceDto"/> or a <see cref="ButtonSourceDto"/>, as an expression has it.</param>
public sealed record FormulaTerm(string Group, string? Name, string? Control, object Source)
{
	/// <summary>What the formula calls it. No two have the same.</summary>
	public string Label { get; init; } = string.Empty;

	/// <summary>Where an axis begins and ends. Null for a value, which has no ends, and for what is only true or false.</summary>
	public (double Low, double High)? Range { get; init; }

	/// <summary>Why it can't be in this formula. Null if it can.</summary>
	public string? Refusal { get; init; }

	/// <summary>The control as the lists have it, if the expression reads it with settings of its own.</summary>
	public object? Plainly { get; init; }

	/// <summary>A state without a name of its own is called by what makes it true, which is often the name of something else.</summary>
	public bool IsUnnamed { get; init; }

	/// <summary>"Expression 1", if it is an expression without a name. Its <see cref="Name"/> is its whole formula then.</summary>
	public string? Short { get; init; }

	/// <summary>All of the formula then, which the name cuts off.</summary>
	public string? Whole { get; init; }

	/// <summary>What its number is like, if it is a value.</summary>
	public NumberFacts? Number { get; init; }

	/// <summary>It is an axis or a value, and so neither true nor false by itself.</summary>
	public bool IsCompared => Source is AxisSourceDto;

	/// <summary>Without its group.</summary>
	public string Plain => Short ?? Name ?? Control ?? Label;

	/// <summary>As the formula has it: the brackets make one thing of it, and its spaces don't break the line.</summary>
	public string Written => $"[{Label.Replace(' ', '\u00a0')}]";

	internal IEnumerable<string> Paths => ((string?[])[Name, Short, Control]).OfType<string>().Distinct().SelectMany(name => (string[])[name, $"{Group}.{name}"]);
}

/// <summary>Everything that the formula of one expression can name.</summary>
public sealed class FormulaScope
{
	private readonly ImmutableArray<FormulaTerm> _Terms;
	private readonly Dictionary<string, FormulaTerm> _ByLabel = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<object, FormulaTerm> _BySource = [];

	// What extensions offer and the profile doesn't read yet. It only counts where nothing of the profile fits.
	private Dictionary<object, FormulaTerm> _Offered = [];
	private ILookup<string, FormulaTerm> _OfferedByPath = Array.Empty<FormulaTerm>().ToLookup(static _ => string.Empty);

	/// <param name="terms">They get their labels here. An earlier one gets the shorter one.</param>
	public FormulaScope(IEnumerable<FormulaTerm> terms)
	{
		var all = terms.ToArray();
		var names = Count(all.Where(static term => !term.IsUnnamed).Select(static term => term.Name));
		// A state is made to be used here, so it can have the same short name as its button.
		var states = Count(all.Where(static term => term is { Group: States.GroupName, IsUnnamed: false }).Select(static term => term.Name));
		var unnamed = Count(all.Where(static term => term.IsUnnamed).Select(static term => term.Name));
		var paths = Count(all.Select(static term => $"{term.Group}.{term.Plain}"));
		_Terms =
		[
			..all.Select(term =>
			{
				string[] wanted =
				[
					..term.Short is { } small && !names.ContainsKey(Key(small)) ? [small] : Array.Empty<string>(),
					..term is { Name: { } name, IsUnnamed: false } && (names[Key(name)] == 1 || term.Group == States.GroupName && states[Key(name)] == 1) ? [name] : Array.Empty<string>(),
					..term is { Name: { } own, IsUnnamed: true } && unnamed[Key(own)] == 1 && !names.ContainsKey(Key(own)) ? [own] : Array.Empty<string>(),
					..paths[Key($"{term.Group}.{term.Plain}")] == 1 ? [$"{term.Group}.{term.Plain}"] : Array.Empty<string>(),
					$"{term.Group}.{term.Control ?? term.Plain}",
				];
				var label = wanted.Select(Clean).FirstOrDefault(name => !_ByLabel.ContainsKey(name));
				for (var number = 2; label is null; number++)
				{
					label = $"{Clean(wanted[^1])} {number}" is var next && !_ByLabel.ContainsKey(next) ? next : null;
				}

				var named = term with { Label = label };
				_ByLabel.Add(label, named);
				_BySource.TryAdd(term.Source, named);
				if (term.Plainly is { } plainly)
				{
					_BySource.TryAdd(plainly, named);
				}

				return named;
			}),
		];

		static Dictionary<string, int> Count(IEnumerable<string?> names) => names.OfType<string>().GroupBy(Key).ToDictionary(static same => same.Key, static same => same.Count());
	}

	public ImmutableArray<FormulaTerm> Terms => _Terms;

	public FormulaTerm? Of(object source) => _BySource.GetValueOrDefault(source) ?? _Offered.GetValueOrDefault(source);

	private FormulaScope WithOffers(IEnumerable<FormulaTerm> offers)
	{
		_Offered = offers.Where(offer => !_BySource.ContainsKey(offer.Source)).Select(static offer => offer with { Label = Clean($"{offer.Group}.{offer.Plain}") }).DistinctBy(static offer => offer.Source).ToDictionary(static offer => offer.Source);
		_OfferedByPath = _Offered.Values.ToLookup(static offer => Key(offer.Label));
		return this;
	}

	/// <summary>What a text means. Several if it isn't clear. Upper and lower case, spaces and signs don't count, unless that makes a difference.</summary>
	public ImmutableArray<FormulaTerm> Find(string text)
	{
		var wanted = text.Replace('\u00a0', ' ').Trim();
		if (_ByLabel.TryGetValue(wanted, out var known))
		{
			return [known];
		}

		var key = Key(WithoutKind(wanted));
		if (key.Length == 0)
		{
			return [];
		}

		ImmutableArray<FormulaTerm> found = [.._Terms.Where(term => term.Paths.Any(path => Key(path) == key))];
		if (found.IsEmpty)
		{
			return Pressed(wanted) is { } pressed ? [pressed] : [.._OfferedByPath[key]];
		}

		found = First(First(found, static term => !term.IsUnnamed), static term => term.Refusal is null);
		// As in the labels.
		return found.Length > 1 && found.Where(static term => term.Group == States.GroupName).ToImmutableArray() is [_] state ? state : found;
	}

	/// <summary>"Trigger, pressed twice", if only the trigger itself is in the lists. Null for everything else.</summary>
	private FormulaTerm? Pressed(string text)
	{
		if (text.LastIndexOf(',') is not (> 0 and var comma) || PressWays.All.FirstOrDefault(way => way.How is not (null or PressHow.PressedWhile) && Key(way.Short) == Key(text[comma..])) is not { How: { } how } called)
		{
			return null;
		}

		return Find(text[..comma]) is [{ Source: ButtonSourceDto button and not LayerSourceDto } term]
			? term with { Source = PressWays.With(button, how), Label = $"{term.Label}, {called.Short}", Name = term.Name is { } name ? $"{name}, {called.Short}" : null, Control = $"{term.Control}, {called.Short}", Short = null, Whole = null, Plainly = null }
			: null;
	}

	/// <summary>Only those that fit, unless none does.</summary>
	private static ImmutableArray<FormulaTerm> First(ImmutableArray<FormulaTerm> found, Func<FormulaTerm, bool> fits) => found.Length > 1 && found.Any(fits) ? [..found.Where(fits)] : found;

	/// <summary>What was probably meant. Null if nothing is close enough.</summary>
	public FormulaTerm? Near(string text)
	{
		var wanted = Key(WithoutKind(text));
		var best = _Terms.Where(static term => term.Refusal is null).SelectMany(term => term.Paths.Append(term.Label).Select(path => (Term: term, Far: Distance(wanted, Key(path))))).OrderBy(static one => one.Far).FirstOrDefault();
		return best.Term is not null && best.Far <= Math.Max(2, wanted.Length / 4) && best.Far < wanted.Length ? best.Term : null;
	}

	/// <summary>"RightStick.Axes.BrakeLever", as the script of the profile has it.</summary>
	private static string WithoutKind(string text) => text.Replace(".Axes.", ".", StringComparison.OrdinalIgnoreCase).Replace(".Buttons.", ".", StringComparison.OrdinalIgnoreCase);

	/// <summary>What of a name counts when it is typed.</summary>
	public static string Key(string name)
	{
		var key = new StringBuilder(name.Length);
		foreach (var letter in name)
		{
			if (char.IsLetterOrDigit(letter))
			{
				key.Append(char.ToLowerInvariant(letter));
			}
		}

		return key.ToString();
	}

	// The brackets end it, and a formula is no place for a line break.
	private static string Clean(string name) => string.Concat(name.Select(static letter => letter switch { '[' => '(', ']' => ')', '\u00a0' => ' ', _ => char.IsControl(letter) ? ' ' : letter })).Trim();

	private static int Distance(string from, string to)
	{
		var row = Enumerable.Range(0, to.Length + 1).ToArray();
		for (var i = 1; i <= from.Length; i++)
		{
			var last = row[0];
			row[0] = i;
			for (var j = 1; j <= to.Length; j++)
			{
				var old = row[j];
				row[j] = Math.Min(Math.Min(row[j], row[j - 1]) + 1, last + (from[i - 1] == to[j - 1] ? 0 : 1));
				last = old;
			}
		}

		return row[^1];
	}

	/// <summary>Everything in the profile that an expression can have.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="tree">The expression. What it has and the profile hasn't gets a name too, so that it isn't lost.</param>
	/// <param name="self">The state that it is of. Null if it is of something else.</param>
	public static FormulaScope Of(Workspace work, ButtonSourceDto? tree, string? self)
	{
		var text = new RouteText(work.Document);
		var used = tree is null ? [] : Expressions.Leaves(tree).OfType<LayerSourceDto>().Concat(Expressions.Inputs(tree)).Distinct().ToList();
		var terms = new List<FormulaTerm>();
		foreach (var group in ControlsModel.Inputs(work, allDirections: true))
		{
			foreach (var control in group.Lines.Select(static line => line.Control).OfType<object>().Where(static control => control is ButtonSourceDto || PickerStates.IsAxis(control)))
			{
				// An axis of the expression can have settings of its own, which stay.
				var own = used.Where(source => source is not LayerSourceDto && IsSame(text.SourceOf(source), text.SourceOf(control))).ToList();
				foreach (var source in own.Count > 0 ? own : [control])
				{
					used.Remove(source);
					terms.Add(Make(source, null) with { Plainly = control });
				}
			}
		}

		terms.AddRange(work.Layers.Where(static layer => !ProfileIds.IsMain(layer.Id)).Select(layer =>
		{
			object source = used.OfType<LayerSourceDto>().FirstOrDefault(known => ProfileIds.Comparer.Equals(known.Layer, layer.Id)) ?? new LayerSourceDto { Layer = layer.Id };
			used.Remove(source);
			return Make(source, null);
		}));
		terms.AddRange(used.Select(source => Make(source, source is LayerSourceDto ? "This mode was deleted. Choose another one." : null)));
		// Beside the button alone, which the formula can have too.
		terms.AddRange((tree is null ? [] : Expressions.Leaves(tree)).OfType<PressSourceDto>().Distinct().Select(press => Make(press, null)));
		return new FormulaScope(terms.OrderByDescending(static term => term.Group == States.GroupName).ThenByDescending(static term => term.Group == PickerExpressions.ModesGroup)).WithOffers(Offers());

		IEnumerable<FormulaTerm> Offers() =>
			from entry in DirectOffers.All(work)
			// A state of the same is what the lists show.
			where ComputedInputs.IdOf(work.Document, entry.Value) is null
			let schema = entry.Value.Schema
			let called = DirectOffers.NameOf(work.Document, work.Kinds, new() { Type = schema.Type, Package = schema.Package, Settings = entry.Value.NewValues(work.Document) })
			select new FormulaTerm(called.Group, null, called.Name, DirectOffers.Reference(schema, entry.Key))
			{
				Range = schema.Output == CustomOutputs.Axis ? (schema.Centered == false ? 0.0 : -1.0, 1.0) : null,
				Number = schema.Output == CustomOutputs.Value ? OfferedEntries.NumberOf(schema, entry.Value.NewValues(work.Document)) ?? new() : null,
				Refusal = PickerExpressions.WhyNot(work, schema)?.Whole,
			};

		static bool IsSame(Endpoint one, Endpoint other) => (one.Group, one.Origin) == (other.Group, other.Origin);

		FormulaTerm Make(object source, string? missing)
		{
			if (source is LayerSourceDto mode)
			{
				return new(PickerExpressions.ModesGroup, ModeTree.Name(work.Layers, mode.Layer), null, source) { Refusal = missing };
			}

			var end = text.SourceOf(source);
			if (ComputedInputs.IdIn(source) is { } read && DirectSources.IsDirect(read))
			{
				DirectOffers.Remember(work, read);
				var direct = ComputedInputs.NumberOf(work, source);
				return new(end.Group, null, end.Name, source) { Number = direct, Range = source is AxisSourceDto place && direct is null ? ExpressionText.Range(work, place) : null, Refusal = PickerExpressions.WhyNot(work, source)?.Whole };
			}

			var number = ComputedInputs.NumberOf(work, source);
			var (hardware, isNamed) = (end.Origin[end.DeviceLength..], end.IsNamed || ComputedInputs.IdIn(source) is not null);
			if (source is PressSourceDto press)
			{
				hardware = $"{hardware}, {PressWays.Text(work.Document, press)}";
			}

			return new(ComputedInputs.IdIn(source) is { } id && States.Find(work.Document, id) is not null ? States.GroupName : end.Group.Length > 0 ? end.Group : "Inputs", isNamed ? end.Name : null, ComputedInputs.IdIn(source) is not null ? null : isNamed ? hardware : end.Name, source)
			{
				IsUnnamed = ComputedInputs.IdIn(source) is { } state && ComputedInputs.Find(work.Document, state)?.Name is null or "",
				Short = States.ShortOf(work.Document, source),
				Whole = States.WholeOf(work.Document, source),
				Number = number, Range = source is AxisSourceDto axis && number is null ? ExpressionText.Range(work, axis) : null,
				Refusal = PickerExpressions.Reads(work, source, self) ? "An expression can’t be a part of itself." : PickerExpressions.WhyNot(work, source)?.Whole,
			};
		}
	}
}
