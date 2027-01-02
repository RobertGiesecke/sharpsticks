using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Which of the shared modifiers the tab Modifiers lists.</summary>
public enum ModifierScope
{
	All,

	/// <summary>A route of the selected mode has it, also an inherited one, and also through another shared one.</summary>
	Mode,
	Unused,
}

/// <summary>A line of the tab Modifiers.</summary>
/// <param name="Shared">The entry of the profile.</param>
/// <param name="Kind">Such as "Curve" or "2 steps".</param>
/// <param name="About">What makes it different from others of its kind, such as "exponent 1.8, max 0.9".</param>
/// <param name="Spark">The small curve of the route list. Null if the page can't draw it.</param>
public sealed record ModifierRow(SharedModifier Shared, string Kind, string About, string? Spark)
{
	public string Id => Shared.Id;
	public string Uses => Shared.Used.Text;

	/// <summary>The width of what each column shows, see <see cref="TextWidth"/>.</summary>
	public double[] Widths => [TextWidth.Of(Shared.Name), TextWidth.Of(Kind, TextWidth.Small), TextWidth.Of(About, TextWidth.Small), TextWidth.Of(Uses, TextWidth.Small)];
}

/// <summary>What the tab Modifiers shows. Kept with the workspace, because the pane is created again each time its tab is opened.</summary>
public sealed class ModifiersView
{
	private static readonly ConditionalWeakTable<Workspace, ModifiersView> _Views = [];

	public static ModifiersView Of(Workspace work) => _Views.GetValue(work, static _ => new());

	// What a shared modifier says about itself also depends on the others that it has inside, so a change of any makes all new.
	private (object? Curves, object? Devices, object? Computed, CustomKinds Kinds)? _For;
	private readonly Dictionary<ModifierDto, (string Kind, string About, string? Spark)> _Known = new(ReferenceEqualityComparer.Instance);

	public ModifierScope Scope { get; set; }

	/// <summary>All of them by name.</summary>
	public ImmutableArray<ModifierRow> Rows(Workspace work)
	{
		var document = work.Document;
		var now = (document.Curves, document.Devices, document.Computed, work.Kinds);
		if (_For is not { } made || !ReferenceEquals(made.Curves, now.Curves) || !ReferenceEquals(made.Devices, now.Devices) || !ReferenceEquals(made.Computed, now.Computed) || made.Kinds != now.Kinds)
		{
			_For = now;
			_Known.Clear();
		}

		return
		[
			..SharedModifiers.Of(document).Select(shared =>
			{
				if (!_Known.TryGetValue(shared.Modifier, out var said))
				{
					_Known[shared.Modifier] = said = (ModifierWords.Kind(work, shared.Modifier), ModifierWords.About(work, shared.Modifier), RouteRowsBuilder.Spark(document, shared.Modifier, work.Kinds));
				}

				return new ModifierRow(shared, said.Kind, said.About, said.Spark);
			}),
		];
	}

	/// <summary>The ids of those that the routes of the selected mode have.</summary>
	public static HashSet<string> OfMode(Workspace work)
	{
		var document = work.Document;
		RouteDto[] routes = [..ModeRoutes.For(work).Where(static row => row.Block is null).Select(static row => row.Line.Route)];
		return new((document.Curves?.Keys ?? []).Where(id => routes.Any(route => DetailsCurves.IsUsedBy(document, route, id))), ProfileIds.Comparer);
	}
}

/// <summary>What a shared modifier is, in the words of the lists, without its name.</summary>
public static class ModifierWords
{
	public static string Kind(Workspace work, ModifierDto modifier) => modifier switch
	{
		CurveDto => "Curve",
		BlendedCurveDto => "Blend",
		SmoothingDto => SmoothingFields.Name,
		WhenPressedDto => "While held",
		AxisValueDto => "Another axis",
		ModifierChainDto chain => SharedUses.Count(chain.Steps.OrEmpty().Length, "step"),
		CustomModifierDto custom => work.Kinds.Find(custom.Type, custom.Package)?.Schema is { } schema ? CustomText.Name(schema) : CustomText.Name(custom.Type),
		CurveReferenceDto => "The same as another",
		_ => AxisModifierFields.NameOf(modifier) ?? "Not supported",
	};

	public static string About(Workspace work, ModifierDto modifier)
	{
		var document = work.Document;
		switch (modifier)
		{
			case BlendedCurveDto blend:
				var levers = blend.Factors.OrEmpty();
				return levers.IsEmpty ? RouteModifier.Sides(document, blend) : $"{RouteModifier.Sides(document, blend)}, {ModifierStages.LeverNames(levers, new(document))}";
			case SmoothingDto smoothing:
				return SmoothingFields.Say(smoothing);
			case PointCurveDto points:
				return AxisModifierFields.Say(points);
			case RoundDeadzoneDto deadzone:
				return AxisModifierFields.Say(deadzone, new(document));
			case TrimDto trim:
				return AxisModifierFields.Say(trim, new(document));
			case WhenPressedDto pressed:
				return $"{ModifierStages.Buttons(pressed, new(document))}: {RouteModifier.Shape(document, ModifierStages.WhenHeld(pressed))}";
			case AxisValueDto other:
				return new RouteText(document).Source(other.Source).Name;
			case CustomModifierDto custom:
				return work.Kinds.Find(custom.Type, custom.Package)?.Schema is { } schema ? CustomText.Summary(work, schema, custom.Values) : CustomText.Needs(work, custom.Type, custom.Package);
			case CurveReferenceDto or CurveDto or ModifierChainDto:
				return RouteModifier.Shape(document, modifier with { Name = null });
			default:
				return string.Empty;
		}
	}

	/// <summary>Such as "A change here changes 3 routes." Those that have it through another modifier are among them. Null if nothing uses it.</summary>
	public static string? Changes(ProfileDocument document, string id)
	{
		var routes = SharedReferences.RoutesReached(document, id);
		var used = SharedReferences.Of(document, id);
		string[] all = [..new[] { Count(routes, "route"), Count(routes == 0 ? used.Modifiers.Length : 0, "other modifier"), Count(used.Settings.Length, "setting") }.Where(static text => text.Length > 0)];
		return all.Length == 0 ? null : $"A change here changes {(all.Length == 1 ? all[0] : $"{string.Join(", ", all[..^1])} and {all[^1]}")}.";

		static string Count(int count, string word) => count == 0 ? string.Empty : SharedUses.Count(count, word);
	}
}
