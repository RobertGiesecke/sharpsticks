using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The profile being edited. Every change goes through <see cref="Edit"/>, so that undo, the
/// problems and the number of changes to apply stay right.
/// </summary>
public sealed class Workspace
{
	private readonly List<ProfileDocument> _Undo = [];
	private readonly List<ProfileDocument> _Redo = [];
	private ProfileDocument _Applied;
	private int _AppliedDepth;
	private string? _LastKey;

	public Workspace(string profileId, int revision, ProfileDocument document)
	{
		ProfileId = profileId;
		Revision = revision;
		Document = _Applied = document;
		Check();
	}

	public string ProfileId { get; }
	public int Revision { get; private set; }
	public ProfileDocument Document { get; private set; }
	public ImmutableArray<ProfileProblem> Problems { get; private set; } = [];
	public string LayerId { get; private set; } = LayerDto.MainId;
	public string? RouteId { get; private set; }

	/// <summary>What the last change did besides what was asked for. Gone with the next change, undo or Apply.</summary>
	public string? Notice { get; private set; }

	/// <summary>The <see cref="Notice"/> is about new problems, so it leads to their list.</summary>
	public bool NoticeAsks { get; private set; }

	public event Action? Changed;

	public bool CanUndo => _Undo.Count > 0;
	public bool CanRedo => _Redo.Count > 0;
	public int Errors => Problems.Count(static problem => problem.Severity == ProblemSeverity.Error);

	/// <summary>The profile as it was applied last.</summary>
	public ProfileDocument Applied => _Applied;

	/// <summary>How many changes Apply would send. Zero if the profile is as it was applied.</summary>
	public int Pending => ReferenceEquals(Document, _Applied) ? 0 : Math.Max(1, Math.Abs(_Undo.Count - _AppliedDepth));

	public ImmutableArray<LayerDto> Layers => Document.Layers is { IsDefaultOrEmpty: false } layers
		? layers
		: [new() { Id = LayerDto.MainId }];

	public LayerDto Layer => Layers.FirstOrDefault(layer => ProfileIds.Comparer.Equals(layer.Id, LayerId)) ?? Layers[0];

	public RouteDto? Route => RouteId is null
		? null
		: (Document.Routes ?? []).FirstOrDefault(route => route.Id == RouteId);

	/// <param name="change">Returns the changed document, or the same one to change nothing.</param>
	/// <param name="key">Changes in a row with the same key are one step for undo, such as one drag.</param>
	/// <param name="describe">Gets the profile before and after, and returns the <see cref="Notice"/>.</param>
	/// <param name="asks">See <see cref="NoticeAsks"/>.</param>
	public void Edit(Func<ProfileDocument, ProfileDocument> change, string? key = null, Func<ProfileDocument, ProfileDocument, string?>? describe = null,
		bool asks = false)
	{
		var next = change(Document);
		if (ReferenceEquals(next, Document))
		{
			return;
		}

		Notice = describe?.Invoke(Document, next);
		NoticeAsks = asks;
		if (key is null || key != _LastKey)
		{
			_Undo.Add(Document);
		}

		_LastKey = key;
		_Redo.Clear();
		Document = next;
		Check();
		Changed?.Invoke();
	}

	/// <summary>The next edit starts a new undo step, even with the same key.</summary>
	public void EndStep() => _LastKey = null;

	public void Undo() => Move(_Undo, _Redo);
	public void Redo() => Move(_Redo, _Undo);

	private void Move(List<ProfileDocument> from, List<ProfileDocument> to)
	{
		if (from.Count == 0)
		{
			return;
		}

		to.Add(Document);
		var selected = OverrideEdits.Find(this, RouteId ?? string.Empty);
		Document = from[^1];
		from.RemoveAt(from.Count - 1);
		_LastKey = null;
		Notice = null;
		Check();
		if (selected is not null)
		{
			// Going back over an override: from the mode's own copy to the inherited route, or the other way.
			// The row that takes the other one's place stays selected.
			var id = RouteId ?? selected.Hides.FirstOrDefault()?.Line.Route.Id;
			var rows = ModeRoutes.For(this);
			RouteId = rows.Any(row => row.Line.Route.Id == id)
				? id
				: rows.FirstOrDefault(row => row.Hides.Any(hidden => hidden.Line.Route.Id == id))?.Line.Route.Id ?? RouteId;
		}

		Changed?.Invoke();
	}

	/// <param name="applied">What was sent. The profile may have been changed since.</param>
	public void MarkApplied(int revision, ProfileDocument applied)
	{
		Revision = revision;
		_Applied = applied;
		var depth = ReferenceEquals(Document, applied) ? -1 : _Undo.FindLastIndex(document => ReferenceEquals(document, applied));
		_AppliedDepth = depth < 0 ? _Undo.Count : depth;
		_LastKey = null;
		Notice = null;
		Changed?.Invoke();
	}

	public void SelectLayer(string layerId)
	{
		LayerId = layerId;
		Changed?.Invoke();
	}

	public void SelectRoute(string? routeId)
	{
		RouteId = routeId;
		_LastKey = null;
		Changed?.Invoke();
	}

	private void Check()
	{
		// Undo can take away the mode or the route that is selected.
		if (!Layers.Any(layer => ProfileIds.Comparer.Equals(layer.Id, LayerId)))
		{
			LayerId = LayerDto.MainId;
		}

		if (RouteId is not null && Route is null)
		{
			RouteId = null;
		}

		try
		{
			//TODO: profiles with a shared device file. The page has to get that file from the host first.
			Problems = ProfileValidator.Validate(LoadedProfile.FromDocument(Document));
		}
		catch (ProfileException exception)
		{
			Problems = exception.Problems;
		}
	}
}

/// <summary>An inherited route that doesn't work in this mode, because of a nearer route or a block.</summary>
/// <param name="SameOutput">It is replaced because of its output; otherwise by name or because of its input.</param>
/// <param name="WasBlocked">A mode in between had already blocked it.</param>
public sealed record HiddenRoute(RouteLine Line, LayerDto From, bool SameOutput = false, bool WasBlocked = false);

/// <summary>One line of the route list of a mode.</summary>
/// <param name="From">The mode an inherited route or block comes from. Null for the mode's own.</param>
public sealed record ModeRoute(RouteLine Line, LayerDto? From)
{
	/// <summary>The block that switches off the route of this line. <see cref="From"/> is then the mode with the block.</summary>
	public BlockDto? Block { get; init; }

	/// <summary>The inherited routes this one replaces.</summary>
	public List<HiddenRoute> Hides { get; } = [];
}

public static class ModeRoutes
{
	/// <summary>
	/// The routes that work in the mode, and those that it or a parent blocks. Which ones work comes
	/// from the same report as the profile's checks; one that is replaced is listed under the route
	/// that replaces it. A row keeps its place when the mode changes: inherited routes stay in the
	/// order of their own mode, from the root mode down; a route that replaces inherited ones sits
	/// where the first of them was; the mode's routes that replace nothing come last.
	/// </summary>
	public static List<ModeRoute> For(Workspace workspace)
	{
		var text = new RouteText(workspace.Document);
		var result = new List<ModeRoute>();
		var rows = new Dictionary<RouteDto, ModeRoute>(ReferenceEqualityComparer.Instance);
		var places = new Dictionary<string, (int Depth, int Index)>();

		// The nearest mode comes first, so the row of a route that hides others is there before them. A
		// route with several parts, such as zones, is gone only if all of them are.
		foreach (var parts in LayerReport.For(workspace.Document, workspace.Layer).Routes
			         .GroupBy(static status => status.Route, ReferenceEqualityComparer.Instance))
		{
			var status = parts.FirstOrDefault(static part => part.IsActive) ?? parts.First();
			var route = status.Route;
			// The nearest mode has distance 0, so the root mode comes first.
			places[route.Id] = (-status.Distance, places.Count);
			var line = text.Line(route);
			if (status.IsActive)
			{
				Add(new(line, status.Distance == 0 ? null : status.From));
				continue;
			}

			var reason = status.HiddenBy[0];
			if (reason.Block is { } block)
			{
				var row = new ModeRoute(line, reason.Distance == 0 ? null : reason.Layer) { Block = block };
				row.Hides.Add(new(line, status.From));
				Add(row);
			}
			else if (reason.By is { } by && rows.TryGetValue(by, out var owner))
			{
				// The route that hides this one can itself be replaced. Then this is the row that replaced it.
				rows[route] = owner;
				owner.Hides.Add(new(line, status.From,
					reason.Kind is HideKind.SameTarget or HideKind.OutputAxisTaken,
					status.HiddenBy.Any(static other => other.Block is not null)));
			}

			void Add(ModeRoute row)
			{
				rows[route] = row;
				result.Add(row);
			}
		}

		// List.Sort is not stable, and the places are unique, so OrderBy with them is enough.
		return
		[
			..result.OrderBy(row => row.Hides.Count == 0
				? places[row.Line.Route.Id]
				: row.Hides.Min(hidden => places[hidden.Line.Route.Id])),
		];
	}
}

/// <summary>The value of an axis at each step from the device to the output.</summary>
/// <param name="Raw">What the device reports, -1 to 1 over its travel.</param>
/// <param name="Normalized">After range, invert and deadzone.</param>
/// <param name="Scaled">After scale and offset. This goes into the curve.</param>
/// <param name="Curved">What comes out of the curve. NaN if the modifier can't be worked out in the page.</param>
/// <param name="Output">What the game receives.</param>
public readonly record struct AxisStages(double Raw, double Normalized, double Scaled, double Curved, double Output);

public static class AxisMath
{
	//TODO: use the library's AxisSimulator once it exists (library design, section 7, "Plotting without a runtime").
	// Until then these are the formulas of the devices' Normalize and of the axis route.
	/// <param name="raw">-1 to 1.</param>
	/// <param name="source">As the profile reads it, see <see cref="RouteReading"/>.</param>
	public static double Normalize(double raw, AxisSourceDto source)
	{
		if (source is MouseAxisSourceDto mouse)
		{
			return mouse.Invert == true ? -raw : raw;
		}

		if (source is not DeviceAxisSourceDto axis)
		{
			return raw;
		}

		var unsigned = axis.Mode == AxisMode.Unsigned;
		var value = unsigned ? (raw + 1.0) / 2.0 : raw;
		if (axis.Invert == true)
		{
			value = unsigned ? 1.0 - value : -value;
		}

		var deadzone = Math.Clamp(axis.Deadzone ?? 0.0, 0.0, 0.99);
		if (deadzone <= 0.0)
		{
			return value;
		}

		var size = Math.Abs(value);
		return size <= deadzone ? 0.0 : Math.CopySign((size - deadzone) / (1.0 - deadzone), value);
	}

	public static AxisStages Stages(ProfileDocument document, RouteDto route, double raw)
	{
		if (!RouteModifier.Has(route) || RouteReading.Source(document, route) is not { } source)
		{
			return new(raw, raw, raw, double.NaN, double.NaN);
		}

		var normalized = Normalize(raw, source);
		var scaled = route is AxisRouteDto axis ? normalized * (axis.Scale ?? 1.0) + (axis.Offset ?? 0.0) : normalized;
		var curved = RouteModifier.Curve(document, RouteModifier.Get(route)) is { } curve
			? Curves.Runtime(Curves.ToCurve(curve.Dto)).Apply(scaled, null!, ApplyMode.Peek)
			: double.NaN;
		return new(raw, normalized, scaled, curved, Math.Clamp(curved, -1.0, 1.0));
	}
}

/// <summary>The modifier of a route and how to put a changed one back.</summary>
public static class RouteModifier
{
	public static bool Has(RouteDto route) => route is AxisRouteDto or AxisToMouseRouteDto or AxisToScrollRouteDto;

	public static ModifierDto? Get(RouteDto route) => route switch
	{
		AxisRouteDto axis => axis.Modifier,
		AxisToMouseRouteDto mouse => mouse.Modifier,
		AxisToScrollRouteDto scroll => scroll.Modifier,
		_ => null,
	};

	public static RouteDto Set(RouteDto route, ModifierDto? modifier) => route switch
	{
		AxisRouteDto axis => axis with { Modifier = modifier },
		AxisToMouseRouteDto mouse => mouse with { Modifier = modifier },
		AxisToScrollRouteDto scroll => scroll with { Modifier = modifier },
		_ => route,
	};

	/// <summary>
	/// The plain curve behind a modifier, if it is one: the route's own, or a shared one by its id.
	/// "No modifier" is a straight line of the route's own. Null for every other kind of modifier.
	/// </summary>
	public static (CurveDto? Dto, string? SharedId)? Curve(ProfileDocument document, ModifierDto? modifier) => modifier switch
	{
		null => (null, null),
		CurveDto curve => (curve, null),
		CurveReferenceDto reference when document.Curves?.GetValueOrDefault(reference.Curve) is CurveDto shared => (shared, reference.Curve),
		_ => null,
	};

	/// <summary>The axis the route reads, if its range, direction and deadzone can be set here.</summary>
	public static AxisSourceDto? Source(RouteDto route) => route switch
	{
		AxisRouteDto axis => axis.Source,
		AxisToMouseRouteDto mouse => mouse.Source,
		AxisToScrollRouteDto scroll => scroll.Source,
		_ => null,
	};

	public static RouteDto WithSource(RouteDto route, AxisSourceDto source) => route switch
	{
		AxisRouteDto axis => axis with { Source = source },
		AxisToMouseRouteDto mouse => mouse with { Source = source },
		AxisToScrollRouteDto scroll => scroll with { Source = source },
		_ => route,
	};

	public static ProfileDocument Replace(ProfileDocument document, string routeId, Func<RouteDto, RouteDto> change)
	{
		var routes = document.Routes ?? [];
		for (var index = 0; index < routes.Length; index++)
		{
			if (routes[index].Id == routeId)
			{
				var changed = change(routes[index]);
				return Equals(changed, routes[index]) ? document : document with { Routes = routes.SetItem(index, changed) };
			}
		}

		return document;
	}

	/// <summary>A few words for the list: what the modifier does to the axis.</summary>
	public static string Shape(ProfileDocument document, ModifierDto? modifier) => modifier switch
	{
		null => "Linear",
		CurveDto curve => curve.Name ?? Shape(curve),
		CurveReferenceDto reference => document.Curves?.GetValueOrDefault(reference.Curve)?.Name ?? reference.Curve,
		BlendedCurveDto => "Blended",
		WhenPressedDto => "While pressed",
		AxisValueDto => "Other axis",
		CustomModifierDto custom => custom.Type,
		IUnsupportedDto => "Not supported",
		_ => string.Empty,
	};

	private static string Shape(CurveDto curve) =>
		(curve.Exponent ?? 1.0) == 1.0 && (curve.Saturation ?? 1.0) == 1.0 && (curve.Max ?? 1.0) == 1.0
			? "Linear"
			: $"Curve {curve.Exponent ?? 1.0:0.##}";
}
