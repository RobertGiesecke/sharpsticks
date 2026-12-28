using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>An inherited route that a row replaces: what it did, and from where it is replaced.</summary>
public sealed record ReplacedRoute(string RouteId, string Text, string Why);

/// <summary>Everything one line of the route list shows, as text.</summary>
public sealed record RouteRowView
{
	public required RouteDto Route { get; init; }

	/// <summary>False for a route the mode inherits.</summary>
	public required bool IsOwn { get; init; }

	/// <summary>The mode or a parent switches the route off.</summary>
	public bool IsBlocked { get; init; }

	public required string Input { get; init; }
	public required string Device { get; init; }
	public required string Output { get; init; }

	/// <summary>The curve as an SVG path of 26 by 18. Null if there is none to draw.</summary>
	public string? Spark { get; init; }

	public string Shape { get; init; } = string.Empty;

	/// <summary>The right column: where the route comes from, or what is wrong with it.</summary>
	public string Note { get; init; } = string.Empty;

	/// <summary>The messages of the problems. Null if the route has none.</summary>
	public string? Errors { get; init; }

	public ImmutableArray<ReplacedRoute> Replaced { get; init; } = [];

	public bool SameAs(RouteRowView other) =>
		ReferenceEquals(Route, other.Route) && IsOwn == other.IsOwn && IsBlocked == other.IsBlocked && Input == other.Input && Device == other.Device
		&& Output == other.Output && Spark == other.Spark && Shape == other.Shape && Note == other.Note
		&& Errors == other.Errors && Replaced.SequenceEqual(other.Replaced);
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
			.Where(static problem => problem.Severity == ProblemSeverity.Error)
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
		ProfileProblem[] problems = [..errors[route.Id], ..SharedCurves(Modifier(route)).SelectMany(id => errors[id])];
		return new()
		{
			Route = route,
			IsOwn = row.From is null,
			IsBlocked = row.Block is not null,
			Input = row.Line.Input.Name,
			Device = row.Line.Input.Group,
			Output = row.Block is null ? Output(text, row.Line) : "Blocked",
			Spark = row.Block is null ? Spark(document, route) : null,
			Shape = row.Block is { } block ? OverrideText.Shape(route, block) : Shape(document, route),
			//TODO: "no device" for a device that isn't connected, once the host tells the page which ones are.
			Note = problems.Length > 0 ? Trouble(problems[0])
				: row.From is { } from ? $"from {ModeName(from)}"
				: row.Hides.Count > 0 ? "overrides"
				: string.Empty,
			Errors = problems.Length > 0 ? string.Join('\n', problems.Select(problem => ProblemText.Message(work, problem))) : null,
			Replaced = row.From is null
				? [..row.Hides.Select(hidden => Replaced(document, text, hidden))]
				: [],
		};
	}

	private static ReplacedRoute Replaced(ProfileDocument document, RouteText text, HiddenRoute hidden)
	{
		var output = Output(text, hidden.Line);
		var shape = hidden.Line.Route is ZonesRouteDto ? string.Empty : Shape(document, hidden.Line.Route);
		return new(hidden.Line.Route.Id, hidden.WasBlocked ? "Blocked" : shape.Length > 0 ? $"{output}, {shape}" : output, hidden.SameOutput ? "hidden, same output" : $"replaced from {ModeName(hidden.From)}");
	}

	// The column has room for two words. The messages are in the tooltip.
	private static string Trouble(ProfileProblem problem) => problem.Code switch
	{
		"device.unknown" => "no device",
		"unsupported" or "modifier.custom.unknown" or "package.unknown" => "not available",
		_ => "check values",
	};

	private static string Output(RouteText text, RouteLine line) => line.Route is ZonesRouteDto { Zones: { IsDefaultOrEmpty: false } zones }
		? string.Join(", ", zones.Select(zone => text.Target(zone.Target).Name))
		: line.Output.Name;

	private static ModifierDto? Modifier(RouteDto route) => route is FineAxisRouteDto fine ? fine.Modifier : RouteModifier.Get(route);

	private static bool HasShape(RouteDto route) => route is FineAxisRouteDto || RouteModifier.Has(route);

	private static string Shape(ProfileDocument document, RouteDto route) => route switch
	{
		ZonesRouteDto { Zones: { IsDefaultOrEmpty: false } zones } => string.Join(", ", zones.Select(Range)),
		//TODO: the two inputs of merged axes have a modifier each. The prototype has no such route.
		_ => HasShape(route) ? Shape(document, Modifier(route)) : string.Empty,
	};

	private static string Shape(ProfileDocument document, ModifierDto? modifier) => modifier switch
	{
		BlendedCurveDto blended => $"{Shape(document, blended.Normal)} + {Shape(document, blended.Precision)}",
		// Without a name of its own a shared curve is described like any other, not by its id.
		CurveReferenceDto reference => document.Curves?.GetValueOrDefault(reference.Curve) is { } shared
			? shared.Name ?? (shared is CurveReferenceDto ? "Shared curve" : RouteModifier.Shape(document, shared))
			: "Missing curve",
		_ => RouteModifier.Shape(document, modifier),
	};

	private static string Range(ZoneDto zone) => $"{(zone.Inverted == true ? "outside " : null)}{Number(zone.Min)} to {Number(zone.Max)}";

	private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture).Replace('-', '−');

	private static IEnumerable<string> SharedCurves(ModifierDto? modifier) => modifier switch
	{
		CurveReferenceDto reference => [reference.Curve],
		BlendedCurveDto blended => SharedCurves(blended.Normal).Concat(SharedCurves(blended.Precision)),
		_ => [],
	};

	private string? Spark(ProfileDocument document, RouteDto route)
	{
		if (!HasShape(route))
		{
			return null;
		}

		// A blended curve is drawn as it is with the lever at rest.
		var modifier = Modifier(route) is BlendedCurveDto blended ? blended.Normal : Modifier(route);
		//TODO: modifiers other than plain curves, once the library's AxisSimulator can run them without a device.
		if (RouteModifier.Curve(document, modifier) is not { } curve)
		{
			return null;
		}

		var dto = curve.Dto ?? new CurveDto();
		if (!_Sparks.TryGetValue(dto, out var path))
		{
			_Sparks[dto] = path = Path(Curves.Runtime(Curves.ToCurve(dto)));
		}

		return path;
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
