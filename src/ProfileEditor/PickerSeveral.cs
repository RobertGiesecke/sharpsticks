using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the two inputs of a merged axis make together, as somebody says it who knows nothing of scales and modes.</summary>
public enum MergeResult
{
	/// <summary>One moves the output to one side and the other one to the other.</summary>
	Opposite,

	/// <summary>Either of them works, and the one that is pushed further counts.</summary>
	Further,

	/// <summary>Either of them works, and the one that is farther from its center counts.</summary>
	Farther,

	/// <summary>The second one corrects the first.</summary>
	Sum,
}

// The routes with more than one input or output. They are kinds of routes, but whoever looks for them has an axis and wants
// to do something with it. So they stand where an output is chosen, and each asks only for what is missing.
public static partial class PickerRoutes
{
	/// <summary>The heading of these lines, which says what they are for.</summary>
	internal const string SeveralHeading = "More than one input or output";

	public const string MergeText = "Merge with another axis…";
	public const string SplitText = "Split into two halves…";

	/// <summary>Asks for the other axis, for what should come out, and for the output.</summary>
	public static PickerPage Merge(Workspace work, AxisSourceDto axis, Action? added = null) => Merge(work, new Picked<object>(axis), added);

	/// <summary>Asks for the outputs of both halves.</summary>
	public static PickerPage Split(Workspace work, AxisSourceDto axis, Action? added = null) => Split(work, new Picked<object>(axis), added);

	private static ImmutableArray<PickerItem> Several(Workspace work, Picked<object> source, Action? added)
	{
		var axis = (AxisSourceDto)source.Value;
		return
		[
			Item(RouteKind.Merged, MergeText, "two inputs, one output, such as two pedals and one rudder", () => Merge(work, source, added)),
			Item(RouteKind.Split, SplitText, "one input, two outputs, such as one seesaw and two brakes", () => Split(work, source, added)),
			Item(null, "Zones", "parts of the axis press buttons", () => Make(work, source, new(new Zones()), added)),
			Steps(work, source, added),
			Item(RouteKind.Fine, "Fine axis…", "small values go to an output of their own", () => Two(work, source, RouteKind.Fine, added)),
			Item(RouteKind.Relative, "Absolute from relative…", "two outputs push a value of the game to where the axis is", () => Two(work, source, RouteKind.Relative, added)),
		];

		PickerItem Item(RouteKind? kind, string text, string about, Func<PickerPage?> choose) => new()
		{
			// What it is for finds nothing: who types "output" looks for one.
			Text = text, Reason = about, Group = SeveralHeading, KeepsHeading = true, IsAside = true, Choose = choose,
			Refusal = kind is { } known && RouteKinds.WhyNot(axis, known) is { } why ? new(why) : null,
		};
	}

	private static PickerPage Merge(Workspace work, Picked<object> source, Action? added) =>
		OtherAxis(work, other => WhatComesOut(result => OneOutput(work, source, "Choose the output of both", null, target => Add(work, target, document =>
		{
			var merged = (MergedAxisRouteDto)RouteKinds.Convert(OneToOne(work, document, source, (AxisTargetDto)target.Value), RouteKind.Merged, WithRange(document, (AxisSourceDto)other.Value));
			return RouteKinds.Combined(document, merged, result, work.Kinds);
		}, added, source, other))));

	private static PickerPage OtherAxis(Workspace work, Func<Picked<object>, PickerPage?> done) =>
		PickerControls.InputOfRoute(work, "Merge with which axis?", static control => control is AxisSourceDto, done);

	private static PickerPage WhatComesOut(Func<MergeResult, PickerPage?> done) => new()
	{
		Title = "What should come out?",
		IsFixed = true,
		Items =
		[
			new() { Text = "One goes left, the other right", Sub = "two pedals make one rudder", Choose = () => done(MergeResult.Opposite) },
			new() { Text = "The one that is pushed further counts", Sub = "two brakes, either one works", Choose = () => done(MergeResult.Further) },
			new() { Text = "The one farther from its center counts", Sub = "two sticks that can both fly", Choose = () => done(MergeResult.Farther) },
			new() { Text = "Both add up", Sub = "a second stick corrects the first one", Choose = () => done(MergeResult.Sum) },
			PickerItem.Cancel,
		],
	};

	private static PickerPage Two(Workspace work, Picked<object> source, RouteKind kind, Action? added)
	{
		var isFine = kind == RouteKind.Fine;
		return OneOutput(work, source, isFine ? "Which output gets the coarse part?" : "Which output raises the value?", null, first =>
			OneOutput(work, source, isFine ? "Which output gets the fine part?" : "Which output lowers the value? The same one works for both ways", isFine ? first.Value : null, second =>
				Add(work, second, document => RouteKinds.Convert(OneToOne(work, document, source, (AxisTargetDto)first.Value), kind, second.Value), added, source, first)));
	}

	private static PickerPage Split(Workspace work, Picked<object> source, Action? added)
	{
		var isZones = HalfOfZones(work, source, added);
		return WithZones(HalfOutput(work, isUpper: false, null, lower => Upper(lower), () => Upper(null)), () => isZones(null, false));

		PickerPage Upper(Picked<object>? lower) =>
			WithZones(HalfOutput(work, isUpper: true, lower?.Value as AxisTargetDto, upper => Done(lower, upper), lower is null ? null : () => Done(lower, null)), () => isZones(lower, true));

		PickerPage? Done(Picked<object>? lower, Picked<object>? upper) => Add(work, upper ?? lower!, document => SplitOf(work, document, source, lower, upper), added, source, lower);
	}

	/// <summary>The zones route for somebody who wants a button from a half. If the other one has an output already, that stays split off.</summary>
	private static Func<Picked<object>?, bool, PickerPage?> HalfOfZones(Workspace work, Picked<object> source, Action? added) => (lower, isUpper) =>
	{
		var layer = work.Layer.Id;
		var (id, splitId) = NewIds(work.Document);
		work.Edit(document =>
		{
			document = lower?.Apply(source.Apply(document)) ?? source.Apply(document);
			var axis = WithRange(document, (AxisSourceDto)source.Value);
			RouteDto[] routes =
			[
				..lower is null ? [] : new[] { SplitOf(work, document, source, lower, null) with { Id = splitId } },
				HalfZones(work, document, id, layer, axis, isUpper),
			];
			return document with { Routes = document.Routes.OrEmpty().AddRange(routes.Select(route => RouteReading.WithChoice(document, null, route))) };
		});
		work.SelectRoute(id);
		added?.Invoke();
		return null;
	};

	private static (string, string) NewIds(ProfileDocument document)
	{
		var id = ModeEdits.NewId(document, "r");
		return (id, ModeEdits.NewId(document with { Routes = document.Routes.OrEmpty().Add(new ZonesRouteDto { Id = id, Layer = string.Empty, Source = new ComputedAxisSourceDto { Source = string.Empty }, Zones = [] }) }, "r"));
	}

	private static SplitAxisRouteDto SplitOf(Workspace work, ProfileDocument document, Picked<object> source, Picked<object>? lower, Picked<object>? upper) => new()
	{
		Id = "new", Layer = work.Layer.Id, Source = WithRange(document, (AxisSourceDto)source.Value),
		Lower = new() { Target = lower?.Value as AxisTargetDto }, Upper = new() { Target = upper?.Value as AxisTargetDto },
	};

	/// <summary>A zone at the outer end of a half, which still needs its output.</summary>
	private static ZonesRouteDto HalfZones(Workspace work, ProfileDocument document, string id, string layer, AxisSourceDto source, bool isUpper)
	{
		var route = new ZonesRouteDto { Id = id, Layer = layer, Source = source, Zones = [NewZone(document, null)] };
		var lowest = SplitShape.LowestOf(RouteReading.Source(document, route, work.Kinds));
		var half = (1.0 - lowest) / 4.0;
		return route with { Zones = [route.Zones[0] with { Min = isUpper ? 1.0 - half : lowest, Max = isUpper ? 1.0 : lowest + half }] };
	}

	/// <summary>The question for the output of one half.</summary>
	/// <param name="other">The output of the other half, which can't be this one too.</param>
	/// <param name="without">What happens without an output. Null if one is needed.</param>
	private static PickerPage HalfOutput(Workspace work, bool isUpper, AxisTargetDto? other, Func<Picked<object>, PickerPage?> done, Func<PickerPage?>? without)
	{
		var page = PickerControls.OutputWarned(work, $"Which output gets the {(isUpper ? "upper" : "lower")} half?", control => control is AxisTargetDto target && target != other, done,
			HalfWarning(work, (document, target) => document with { Routes = document.Routes.OrEmpty().Add(new AxisRouteDto { Id = "\0new", Layer = work.Layer.Id, Source = new ComputedAxisSourceDto { Source = string.Empty }, Target = target }) }));
		return without is null ? page : page with { Items = page.Items.Insert(0, WithoutOutput("for now, nothing moves in this half", without)) };
	}

	private static PickerItem WithoutOutput(string about, Func<PickerPage?> choose) => new() { Text = RouteText.NoOutput, Reason = about, IsAside = true, Choose = choose };

	/// <summary>A half moves an axis. Who looks for a button there gets what does that: zones.</summary>
	private static PickerPage WithZones(PickerPage page, Func<PickerPage?> choose) => page with
	{
		Items = page.Items.Add(new() { Text = "Zones instead", Reason = "this half presses buttons", Words = ["button", "key"], OnlyFiltered = true, IsAside = true, Choose = choose }),
	};

	/// <summary>The same for a half of a route that is there already.</summary>
	private static PickerPage OfHalf(PickerPage page, Workspace work, SplitAxisRouteDto split, bool isUpper)
	{
		var without = RouteSources.Outputs(split)[isUpper ? 1 : 0].Target is null ? page
			: page with { Items = page.Items.Insert(0, WithoutOutput("the half and its settings stay", () => { work.Edit(document => RouteModifier.Replace(document, split.Id, Cleared)); return null; })) };
		return WithZones(without, () =>
		{
			var id = ModeEdits.NewId(work.Document, "r");
			work.Edit(document =>
			{
				var cleared = RouteModifier.Replace(document, split.Id, Cleared);
				return cleared with { Routes = cleared.Routes.OrEmpty().Add(HalfZones(work, cleared, id, split.Layer, split.Source, isUpper)) };
			});
			work.SelectRoute(id);
			return null;
		});

		RouteDto Cleared(RouteDto current) => current is not SplitAxisRouteDto now ? current
			: isUpper ? now with { Upper = now.Upper with { Target = null } } : now with { Lower = now.Lower with { Target = null } };
	}

	private static PickerPage OneOutput(Workspace work, Picked<object> source, string title, object? but, Func<Picked<object>, PickerPage?> done) =>
		PickerControls.OutputWarned(work, title, control => control is AxisTargetDto && !control.Equals(but), done,
			HalfWarning(work, (document, target) => document with { Routes = document.Routes.OrEmpty().Add(OneToOne(work, document, source, target)) }));

	private static AxisRouteDto OneToOne(Workspace work, ProfileDocument document, Picked<object> source, AxisTargetDto target) =>
		new() { Id = "\0new", Layer = work.Layer.Id, Source = WithRange(document, (AxisSourceDto)source.Value), Target = target };

	/// <summary>Adds a route and selects it.</summary>
	/// <param name="last">What was chosen last.</param>
	/// <param name="make">The route. Its id is given here.</param>
	/// <param name="before">What was chosen before that, which can need something in the profile too.</param>
	private static PickerPage? Add(Workspace work, Picked<object> last, Func<ProfileDocument, RouteDto> make, Action? added, params ReadOnlySpan<Picked<object>?> before)
	{
		var id = ModeEdits.NewId(work.Document, "r");
		Picked<object>?[] all = [..before, last];
		work.Edit(document =>
		{
			foreach (var picked in all)
			{
				document = picked?.Apply(document) ?? document;
			}

			return document with { Routes = document.Routes.OrEmpty().Add(RouteReading.WithChoice(document, null, make(document) with { Id = id })) };
		});
		work.SelectRoute(id);
		added?.Invoke();
		return null;
	}
}
