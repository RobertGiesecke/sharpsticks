using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>An inherited route that a row replaces: what it did, and from where it is replaced.</summary>
/// <param name="End">The output that the text starts with. Null if it names none.</param>
/// <param name="From">The mode that <paramref name="Why"/> names at its end. Null if it names none.</param>
public sealed record ReplacedRoute(string RouteId, string Text, string Why, Endpoint? End, string? From);

/// <summary>Everything one line of the route list shows, as text.</summary>
public sealed record RouteRowView
{
	public required RouteDto Route { get; init; }

	/// <summary>False for a route the mode inherits.</summary>
	public required bool IsOwn { get; init; }

	/// <summary>The mode or a parent switches the route off.</summary>
	public bool IsBlocked { get; init; }

	/// <summary>The device has no such input. What a program reads for it then is not the position of anything.</summary>
	public bool LacksInput { get; init; }

	public required string Input { get; init; }

	/// <summary><see cref="Input"/> in two parts, if it is a button that counts in another way than usual. Null if not.</summary>
	public NameWay? InputWay => field ??= NameWay.Of(Input, InputEnd.Way);

	/// <summary><see cref="Input"/> without the way it counts.</summary>
	public string InputName => InputWay?.Name ?? Input;

	public required string Device { get; init; }
	public required string Output { get; init; }

	/// <summary><see cref="Output"/> says that there is none yet.</summary>
	public bool LacksOutput { get; init; }

	/// <summary>The end of <see cref="Output"/> that counts the other outputs, such as " +1". Null for a route with one.</summary>
	public string? OutputMore { get; init; }

	/// <summary><see cref="Output"/> without that count.</summary>
	public string OutputName => OutputMore is { } more ? Output[..^more.Length] : Output;

	/// <summary>What <see cref="OutputMore"/> stands for, see <see cref="RouteText.Also"/>.</summary>
	public string? OutputAlso { get; init; }

	/// <summary>
	/// What stands small after the output: how many steps a macro has whose name is in <see cref="Output"/>, or which half of
	/// a split axis has no output yet. Null for all others.
	/// </summary>
	public string? Steps { get; init; }

	/// <summary>For a macro: the name of something that it holds down while the profile runs.</summary>
	public Func<ButtonTargetDto, string>? HeldName { get; init; }

	/// <summary>What the two names stand for, for their links.</summary>
	public required Endpoint InputEnd { get; init; }

	/// <summary>Null if <see cref="Output"/> names no output.</summary>
	public Endpoint? OutputEnd { get; init; }

	/// <summary>The curve as an SVG path of 26 by 18. Null if there is none to draw.</summary>
	public string? Spark { get; init; }

	public string Shape { get; init; } = string.Empty;

	/// <summary>The modifier that <see cref="Shape"/> names. Null for zones, macros and routes without one.</summary>
	public CardSubject? Modifier { get; init; }

	/// <summary>The right column: where the route comes from, or what is wrong with it.</summary>
	public string Note { get; init; } = string.Empty;

	/// <summary>More about <see cref="Note"/>, if that is only a hint: something is missing that the route works without. Null if not.</summary>
	public string? Hint { get; init; }

	/// <summary>The mode that <see cref="Note"/> names. Null if it names none.</summary>
	public string? NoteMode { get; init; }

	/// <summary>Set if a mode blocks the whole input: the note is then a link to the input, where that is set.</summary>
	public Endpoint? NoteEnd { get; init; }

	/// <summary>The input from outside that the route reads, see <see cref="OutsideInputs.Of"/>. While that has no data, the right column says so instead.</summary>
	public string? Outside { get; init; }

	/// <summary>The width of what each column shows.</summary>
	public double[] Widths => field ??=
	[
		TextWidth.Of(Input) + (Device.Length > 0 ? TextWidth.Of(" ") + TextWidth.Of(Device, TextWidth.Small) : 0.0),
		TextWidth.Of(Output) + (Steps is null ? 0.0 : TextWidth.Of(" ") + TextWidth.Of(Steps, TextWidth.Small)),
		// The little curve and the space after it.
		TextWidth.Of(Shape, TextWidth.Small) + (Spark is null ? 0.0 : 32.0),
		Math.Max(TextWidth.Of(Note, TextWidth.Small), Outside is null ? 0.0 : TextWidth.Of(OutsideInputs.NoData, TextWidth.Small)),
	];

	/// <summary>The messages of the problems. Null if the route has none.</summary>
	public string? Errors { get; init; }

	public ImmutableArray<ReplacedRoute> Replaced { get; init; } = [];

	public bool SameAs(RouteRowView other) =>
		ReferenceEquals(Route, other.Route) && IsOwn == other.IsOwn && IsBlocked == other.IsBlocked && LacksInput == other.LacksInput && Input == other.Input && Device == other.Device
		&& Output == other.Output && OutputAlso == other.OutputAlso && Spark == other.Spark && Shape == other.Shape && Modifier == other.Modifier && Note == other.Note && NoteMode == other.NoteMode && Outside == other.Outside && IsSame(NoteEnd, other.NoteEnd)
		&& IsSame(InputEnd, other.InputEnd) && IsSame(OutputEnd, other.OutputEnd)
		&& Errors == other.Errors && Hint == other.Hint && Replaced.SequenceEqual(other.Replaced, static (one, two) => one.RouteId == two.RouteId && one.Text == two.Text && one.Why == two.Why && one.From == two.From && IsSame(one.End, two.End));

	// Not the records themselves: how to rename a control is made anew for each of them. The names count too,
	// because the card takes them from here, also where the row has only the first of them.
	private static bool IsSame(Endpoint? one, Endpoint? two) => one is null || two is null
		? ReferenceEquals(one, two)
		: one.Name == two.Name && one.Group == two.Group && one.IsNamed == two.IsNamed && one.Points == two.Points && one.Control is null == two.Control is null;
}

/// <summary>A row that matches the filter, with the positions of the letters to highlight.</summary>
public readonly record struct FoundRoute(RouteRowView View, int[] InputHits, int[] OutputHits);

/// <summary>Turns the routes of a mode into rows. Everything the rows share is worked out once.</summary>
public sealed class RouteRowsBuilder
{
	private const int SparkSteps = 16;

	// Most routes share a few curves, and all rows are built again on every edit.
	private readonly Dictionary<CurveDto, string> _Sparks = [];

	public ImmutableArray<RouteRowView> Build(Workspace work)
	{
		// Dragging a curve makes a new one for each step.
		if (_Sparks.Count > 500)
		{
			_Sparks.Clear();
		}

		var document = work.Document;
		var text = new RouteText(document);
		var errors = work.Problems
			// Custom code that threw doesn't stop an Apply, but its route is marked all the same.
			.Where(static problem => problem.Severity == ProblemSeverity.Error || problem.Code == ModifierFailure.ThrownCode)
			.SelectMany(static problem => problem.Ids, static (problem, id) => (id, problem))
			.ToLookup(static error => error.id, static error => error.problem, ProfileIds.Comparer);
		return [..ModeRoutes.For(work).Select(row => View(work, text, errors, row))];
	}

	/// <summary>The name of a mode. Main has none in the file.</summary>
	public static string ModeName(LayerDto layer) =>
		layer.Name ?? (ProfileIds.IsMain(layer.Id) ? "Main" : "Unnamed mode");

	private RouteRowView View(Workspace work, RouteText text, ILookup<string, ProfileProblem> errors, ModeRoute row)
	{
		var document = work.Document;
		var route = row.Line.Route;
		ProfileProblem[] problems = [..errors[route.Id], ..SharedCurves(Modifier(route)).Concat(ComputedInputs.Of(route)).SelectMany(id => errors[id])];
		// A lever that is gone doesn't stop the route, so only the device of its input counts here.
		var wait = DeviceWaits.OfInput(work, row.Line);
		var hint = row.Block is null && wait is null && problems.Length == 0 && route is MacroRouteDto macro ? work.Calls?.Missing(macro) : null;
		return new()
		{
			Route = route,
			HeldName = route is MacroRouteDto ? target => text.Target(target).Name : null,
			IsOwn = row.From is null,
			IsBlocked = row.Block is not null,
			LacksInput = wait?.Lacks is not null,
			Input = row.Line.Input.Name,
			Device = row.Line.Input.Group,
			Output = row.Block is null ? Output(text, row.Line) : "Blocked",
			LacksOutput = row.Block is null && route.SendsNothing() && (route is not ZonesRouteDto zones || ZoneLinks.Count(document, zones) == 0),
			OutputMore = row.Block is null && route is not SplitAxisRouteDto && text.Outputs(route) is [_, _, ..] several ? More(several) : null,
			OutputAlso = row.Block is null && route is not SplitAxisRouteDto ? text.Also(route) : null,
			Steps = row.Block is not null ? null : route is MacroRouteDto { Name: not null } ? row.Line.Output.Origin : RouteText.MissingHalf(route),
			InputEnd = row.Line.Input,
			OutputEnd = row.Block is null ? OutputEnd(text, row.Line) : null,
			Spark = row.Block is null ? Spark(document, route, work.Kinds) : null,
			Shape = row.Block is { } block ? OverrideText.Shape(route, block) : Shape(document, route),
			Modifier = row.Block is null && route is not ZonesRouteDto && HasShape(route)
				? new CardSubject.Modifier((Modifier(route) as CurveReferenceDto)?.Curve, route.Id)
				: null,
			NoteEnd = problems.Length == 0 && row.Block is { Route: null } ? row.Line.Input : null,
			Note = row.Block is null && wait is not null ? wait.Note
				: problems.Length > 0 ? Trouble(problems[0])
				: hint is not null ? "sound missing"
				: row.Block is { Route: null } ? $"in {ModeName(row.From ?? work.Layer)}"
				: row.From is { } from ? $"from {ModeName(from)}"
				: row.Hides.Count > 0 ? "overrides"
				: string.Empty,
			NoteMode = problems.Length == 0 && wait is null && hint is null ? row.From?.Id : null,
			Hint = hint,
			// As with a device that is gone, a lever doesn't count: the route works without it.
			Outside = row.Block is null && wait is null && problems.Length == 0 ? row.Line.Input.Links.Select(end => OutsideInputs.Of(work, end.Control)).FirstOrDefault(static id => id is not null) : null,
			Errors = string.Join('\n', problems.Select(problem => ProblemText.Message(work, problem)).Prepend(row.Block is null ? wait?.Text : null).OfType<string>()) is { Length: > 0 } trouble ? trouble : null,
			Replaced = row.From is null
				? [..row.Hides.Select(hidden => Replaced(document, text, hidden))]
				: [],
		};
	}

	private static ReplacedRoute Replaced(ProfileDocument document, RouteText text, HiddenRoute hidden)
	{
		var output = Output(text, hidden.Line);
		var shape = hidden.Line.Route is ZonesRouteDto ? string.Empty : Shape(document, hidden.Line.Route);
		return new(hidden.Line.Route.Id, hidden.WasBlocked ? "Blocked" : shape.Length > 0 ? $"{output}, {shape}" : output, hidden.Why(ModeName(hidden.From)),
			hidden.WasBlocked ? null : OutputEnd(text, hidden.Line), hidden.SameOutput ? null : hidden.From.Id);
	}

	// Short, so that it leaves the room to the names. The messages are in the tooltip.
	private static string Trouble(ProfileProblem problem) => problem.Code switch
	{
		"device.unknown" => "no device",
		"computed.unknown" => "no input",
		"unsupported" => "not available",
		"modifier.custom.unknown" or "source.custom.unknown" or "target.custom.unknown" or "action.custom.unknown" or "package.unknown" => "missing",
		_ => "to fix",
	};

	// Both halves of a split axis are as much its output, so the row names both.
	private static Endpoint? OutputEnd(RouteText text, RouteLine line) =>
		line.Route is SplitAxisRouteDto && !line.Route.SendsNothing() ? line.Output : text.Outputs(line.Route).FirstOrDefault();

	// A macro without a name has its number of steps there.
	private static string Output(RouteText text, RouteLine line) => text.Outputs(line.Route) switch
	{
		_ when line.Route is SplitAxisRouteDto => line.Output.Name,
		[var first, _, ..] outputs => first.Name + More(outputs),
		[var only] => only.Name,
		_ => line.Output.Name,
	};

	private static string More(ImmutableArray<Endpoint> outputs) => $" +{(outputs.Length - 1).ToString(CultureInfo.InvariantCulture)}";

	private static ModifierDto? Modifier(RouteDto route) => route is FineAxisRouteDto fine ? fine.Modifier : RouteModifier.Get(route);

	private static bool HasShape(RouteDto route) => route is FineAxisRouteDto || RouteModifier.Has(route);

	private static string Shape(ProfileDocument document, RouteDto route) => route switch
	{
		ZonesRouteDto { Zones: { IsDefaultOrEmpty: false } zones } => string.Join(", ", zones.Select(Range)),
		// Each of the two inputs has its own.
		MergedAxisRouteDto merged => $"{InRow(document, merged.First.Modifier)} / {InRow(document, merged.Second.Modifier)}{(merged.Modifier is null ? null : $", then {InRow(document, merged.Modifier)}")}",
		SplitAxisRouteDto split => $"{InRow(document, split.Lower.Modifier)} / {InRow(document, split.Upper.Modifier)}",
		StepsRouteDto steps => StepsFields.Say(steps),
		_ => HasShape(route) ? InRow(document, Modifier(route)) : string.Empty,
	};

	private static string InRow(ProfileDocument document, ModifierDto? modifier) => RouteModifier.InRow(document, modifier) ?? Shape(document, modifier);

	/// <summary>A modifier in a few words.</summary>
	internal static string Shape(ProfileDocument document, ModifierDto? modifier) => modifier switch
	{
		BlendedCurveDto blended => RouteModifier.Sides(document, blended),
		_ => RouteModifier.Shape(document, modifier),
	};

	private static string Range(ZoneDto zone) => $"{(zone.Inverted == true ? "outside " : null)}{Edges(zone.Min, zone.Max)}{zone.From switch { ComesFrom.Below => " from below", ComesFrom.Above => " from above", _ => null }}";

	/// <summary>The edges of a zone, as all lists write them.</summary>
	public static string Edges(double min, double max) => $"{Number(min)} to {Number(max)}";

	private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture).Replace('-', '−');

	private static IEnumerable<string> SharedCurves(ModifierDto? modifier) => modifier switch
	{
		CurveReferenceDto reference => [reference.Curve],
		BlendedCurveDto blended => SharedCurves(blended.Normal).Concat(SharedCurves(blended.Precision)),
		ModifierChainDto chain => chain.Steps.OrEmpty().SelectMany(SharedCurves),
		_ => [],
	};

	private string? Spark(ProfileDocument document, RouteDto route, CustomKinds? kinds) => HasShape(route) ? Spark(document, Modifier(route), kinds, _Sparks) : null;

	/// <summary>The small curve of a modifier. Null if the page can't draw it.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="modifier">Null is a straight line.</param>
	/// <param name="kinds">The custom types.</param>
	/// <param name="known">The small curves that were made already.</param>
	internal static string? Spark(ProfileDocument document, ModifierDto? modifier, CustomKinds? kinds, Dictionary<CurveDto, string>? known = null)
	{
		// A blended curve is drawn as it is with the lever at rest.
		if (SharedModifiers.Resolve(document, modifier) is BlendedCurveDto blended)
		{
			modifier = blended.Normal;
		}

		if (RouteModifier.Curve(document, modifier) is not { } curve)
		{
			// Any other modifier the page can run, with its levers at rest and its buttons released.
			return RouteSimulation.For(document, modifier, kinds) is { } simulation ? Path(simulation) : null;
		}

		var dto = curve.Dto ?? new CurveDto();
		if (known?.TryGetValue(dto, out var path) == true)
		{
			return path;
		}

		path = Path(Curves.Runtime(Curves.ToCurve(dto)));
		known?.Add(dto, path);
		return path;
	}

	private static string Path(RouteSimulation simulation)
	{
		Span<double> outputs = stackalloc double[SparkSteps + 1];
		simulation.Sweep(outputs);
		var path = new StringBuilder(SparkSteps * 10);
		for (var step = 0; step <= SparkSteps; step++)
		{
			var x = -1.0 + 2.0 * step / SparkSteps;
			path.Append(CultureInfo.InvariantCulture, $"{(step == 0 ? 'M' : 'L')}{13 + 12 * x:0.0} {9 - 8 * outputs[step]:0.0}");
		}

		return path.ToString();
	}

	private static string Path(IRuntimeAxisModifier modifier)
	{
		var path = new StringBuilder(SparkSteps * 10);
		for (var step = 0; step <= SparkSteps; step++)
		{
			var x = -1.0 + 2.0 * step / SparkSteps;
			var y = Math.Clamp(modifier.Apply(x, null!, ApplyMode.Peek), -1.0, 1.0);
			path.Append(CultureInfo.InvariantCulture, $"{(step == 0 ? 'M' : 'L')}{13 + 12 * x:0.0} {9 - 8 * y:0.0}");
		}

		return path.ToString();
	}
}

/// <summary>Type to filter: letters may have gaps ("abf" finds "abcdef"), and the closest letters are highlighted.</summary>
public static class RouteRowsFilter
{
	public static List<FoundRoute> Apply(ImmutableArray<RouteRowView> rows, string filter)
	{
		var found = new List<FoundRoute>(rows.Length);
		foreach (var row in rows)
		{
			if (filter.Length == 0)
			{
				found.Add(new(row, [], []));
				continue;
			}

			var input = Find(row.Input, filter);
			var output = Find(row.Output, filter);
			if (input is not null || output is not null)
			{
				found.Add(new(row, input ?? [], output ?? []));
			}
			else if (Find($"{row.Input} {row.Output}", filter) is { } both)
			{
				// Starts in the input and goes on in the output.
				var start = row.Input.Length + 1;
				found.Add(new(row, [..both.Where(at => at < row.Input.Length)],
					[..both.Where(at => at >= start).Select(at => at - start)]));
			}
		}

		return found;
	}

	/// <summary>The positions of the letters found, or null.</summary>
	private static int[]? Find(string text, string filter)
	{
		var at = text.IndexOf(filter, StringComparison.OrdinalIgnoreCase);
		if (at >= 0)
		{
			return [..Enumerable.Range(at, filter.Length)];
		}

		int[]? best = null;
		for (var start = Next(0, 0); start >= 0; start = Next(0, start + 1))
		{
			var hits = new int[filter.Length];
			hits[0] = start;
			for (var letter = 1; letter < filter.Length; letter++)
			{
				var next = Next(letter, hits[letter - 1] + 1);
				if (next < 0)
				{
					// A later start has even less text left.
					return best;
				}

				hits[letter] = next;
			}

			// Only clearly closer letters win over earlier ones.
			if (best is null || hits[^1] - hits[0] < best[^1] - best[0] - 3)
			{
				best = hits;
			}
		}

		return best;

		int Next(int letter, int from) => text.IndexOf(filter.AsSpan(letter, 1).ToString(), from, StringComparison.OrdinalIgnoreCase);
	}
}
