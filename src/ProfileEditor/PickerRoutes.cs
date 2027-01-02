using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Adds routes and changes what they read and write. The kind of a route follows from its two ends.</summary>
public static partial class PickerRoutes
{
	/// <summary>The output "several steps". It is no control, so it stands beside them.</summary>
	private sealed record Macro;

	/// <summary>Zones of an axis that get their outputs later, or none.</summary>
	private sealed record Zones;

	/// <summary>Asks for an input and an output and adds the route to the mode being edited.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="added">Called when the new route is there and selected.</param>
	public static PickerPage Add(Workspace work, Action? added = null) =>
		WithWholeHats(work, PickerControls.InputOfRoute(work, "New route: choose an input", static _ => true, source => AddFrom(work, source, added)), added);

	/// <summary>The input or the output is known already, as in the lists of controls.</summary>
	public static PickerPage AddWith(Workspace work, object control, Action? added = null) => control is AxisSourceDto or ButtonSourceDto
		? AddFrom(work, new Picked<object>(control), added)
		: PickerControls.InputOfRoute(work, "New route: choose the input", PickerControls.IsAxis(control) ? PickerControls.IsAxis : static _ => true,
			source => Make(work, source, new(control), added));

	private static PickerPage AddFrom(Workspace work, Picked<object> source, Action? added)
	{
		var page = Output(work, "Choose its output", source.Value is AxisSourceDto, target => Make(work, source, target, added),
			(document, target) => source.Value is AxisSourceDto axis
				? document with { Routes = document.Routes.OrEmpty().Add(FromAxis(document, "\0new", work.Layer.Id, axis, target)) }
				: document);
		if (source.Value is HatSourceDto hat)
		{
			return OfDirection(work, page, source, hat, added);
		}

		return source.Value is not AxisSourceDto ? page : page with
		{
			// Below the free outputs, which Enter takes, and above all others, which can be many.
			Items = page.Items.InsertRange(page.Items.TakeWhile(static item => item.Group == PickerFree.Heading).Count(), Several(work, source, added)),
		};
	}

	/// <summary>
	/// Says in the row of an output if taking it would leave a mode with only one of the two outputs of a fine
	/// axis or an absolute from relative. The profile couldn't run then, and would only say so afterwards.
	/// </summary>
	/// <param name="work">The profile.</param>
	/// <param name="with">The profile with an output axis chosen.</param>
	private static Func<object, string?> HalfWarning(Workspace work, Func<ProfileDocument, AxisTargetDto, ProfileDocument> with)
	{
		var document = work.Document;
		var text = new RouteText(document);
		return control => control is AxisTargetDto target && HalfOverrides.Added(document, with(document, target)) is { } half
		                  && document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, half.RouteId)) is var broken
			? $"breaks {(broken is null ? "this route" : $"“{text.Name(broken)}”")} in {ModeTree.Name(work.Layers, half.LayerId)}: only one of its two outputs is left there"
			: null;
	}

	private static Func<object, string?> HalfWarning(Workspace work, RouteDto route, Func<RouteDto, AxisTargetDto, RouteDto> with) =>
		HalfWarning(work, (document, target) => RouteModifier.Replace(document, route.Id, current => with(current, target)));

	private static PickerPage Output(Workspace work, string title, bool isAxis, Func<Picked<object>, PickerPage?> done, Func<ProfileDocument, AxisTargetDto, ProfileDocument> with, ButtonTargetDto? current = null) => isAxis
		? AxesFirst(PickerControls.OutputWarned(work, title, static _ => true, done, HalfWarning(work, with), current is null ? [] : [MouseMoves.Item(current, done)]))
		: PickerControls.Output(work, title, PickerControls.IsButton, done, new PickerItem
		{
			Text = "New macro",
			Sub = "several steps, one after the other",
			Group = "Macros",
			Choose = () => done(new(new Macro())),
		}, MouseMoves.Item(current, done));

	/// <summary>Buttons can be chosen for an axis too, but a quick Enter means an axis.</summary>
	private static PickerPage AxesFirst(PickerPage page) => page with
	{
		Items = [..page.Items.OrderBy(static item => item.Mark is { Line.Control: { } control } && !PickerControls.IsAxis(control))],
	};

	private static PickerPage? Make(Workspace work, Picked<object> source, Picked<object> target, Action? added)
	{
		var (id, layer) = (ModeEdits.NewId(work.Document, "r"), work.Layer.Id);
		work.Edit(document =>
		{
			RouteDto route = source.Value switch
			{
				ButtonSourceDto button => target.Value is ButtonTargetDto sent
					? new ButtonRouteDto { Id = id, Layer = layer, Source = button, Target = sent }
					: new MacroRouteDto { Id = id, Layer = layer, Source = button },
				AxisSourceDto axis => FromAxis(document, id, layer, WithRange(document, axis), target.Value),
				_ => throw new ArgumentException("Not an input.", nameof(source)),
			};
			document = target.Apply(source.Apply(document));
			return document with { Routes = document.Routes.OrEmpty().Add(RouteReading.WithChoice(document, null, route)) };
		});
		work.SelectRoute(id);
		added?.Invoke();
		return null;
	}

	private static RouteDto FromAxis(ProfileDocument document, string id, string layer, AxisSourceDto source, object target) => target switch
	{
		AxisTargetDto axis => new AxisRouteDto { Id = id, Layer = layer, Source = source, Target = axis },
		MouseDirection direction => new AxisToMouseRouteDto { Id = id, Layer = layer, Source = source, Direction = direction },
		ScrollAxis scroll => new AxisToScrollRouteDto { Id = id, Layer = layer, Source = source, Axis = scroll },
		ButtonTargetDto or Zones => new ZonesRouteDto { Id = id, Layer = layer, Source = source, Zones = [NewZone(document, target as ButtonTargetDto)] },
		_ => throw new ArgumentException("Not an output.", nameof(target)),
	};

	/// <summary>The first zone of a route, at the upper end of the axis.</summary>
	private static ZoneDto NewZone(ProfileDocument document, ButtonTargetDto? target) => new() { Id = ModeEdits.NewId(document, "z"), Min = 0.5, Max = 1.0, Target = target };

	/// <summary>Not for merged axes, fine axes and absolute from relative: they have two inputs or outputs, each with a question of its own.</summary>
	public static bool CanChangeInput(RouteDto route) =>
		route is ButtonRouteDto or MacroRouteDto or ZonesRouteDto or StepsRouteDto or AxisRouteDto or AxisToMouseRouteDto or AxisToScrollRouteDto;

	/// <summary>Not for a macro or several zones: each of their lines has its own output.</summary>
	public static bool CanChangeOutput(RouteDto route) =>
		route is ButtonRouteDto or AxisRouteDto or AxisToMouseRouteDto or AxisToScrollRouteDto or ZonesRouteDto { Zones.Length: 1 };

	public static PickerPage ChangeInput(Workspace work, RouteDto route) =>
		PickerControls.InputOfRoute(work, "Choose an input",
			route is ButtonRouteDto or MacroRouteDto ? PickerControls.IsButton : route is StepsRouteDto ? PickerControls.IsPosition : PickerControls.IsAxis, picked =>
			{
				work.Edit(document => RouteModifier.Replace(picked.Apply(document), route.Id, current =>
					RouteReading.MovePositions(document, current, RouteReading.WithChoice(document, current, WithSource(document, current, picked.Value)), work.Kinds)));
				return null;
			}) with { InUse = PickerExpressions.InUse(work.Document, SourceOf(route)) };

	public static PickerPage ChangeOutput(Workspace work, RouteDto route) => route is ZonesRouteDto { Zones: [{ Target: not null } zone] }
		? PickerZones.WithoutOutput(AnyOutput(work, route), work, route.Id, zone.Id)
		: AnyOutput(work, route);

	private static PickerPage AnyOutput(Workspace work, RouteDto route) =>
		Output(work, "Choose an output", route is not ButtonRouteDto, picked =>
		{
			// The new kind can have a setting that the old one didn't: zones are positions in the range.
			work.Edit(document => RouteModifier.Replace(picked.Apply(document), route.Id, current =>
				RouteReading.WithChoice(document, current, WithTarget(document, current, picked.Value))));
			return null;
		}, (document, target) => RouteModifier.Replace(document, route.Id, current => WithTarget(document, current, target)), TargetOf(route) as ButtonTargetDto) with { Note = StillDrives.Note(work, route), InUse = PickerExpressions.InUse(work.Document, TargetOf(route)) };

	/// <summary>Another axis for one of the inputs of a merged axis, a fine axis or an absolute from relative.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="route">The route.</param>
	/// <param name="path">Which input, see <see cref="RouteSources"/>.</param>
	public static PickerPage ChangeInput(Workspace work, RouteDto route, string path) =>
		PickerControls.InputOfRoute(work, route is MergedAxisRouteDto ? path == RouteSources.Second ? "Choose the second input" : "Choose the first input" : "Choose an input",
			// The other two kinds need a position.
			route is MergedAxisRouteDto ? static control => control is AxisSourceDto : PickerControls.IsPosition, picked =>
			{
				work.Edit(document => RouteModifier.Replace(picked.Apply(document), route.Id, current => RouteSources.Get(current, path) is { } before
					? RouteReading.WithChoice(document, current, RouteSources.Set(current, path, Moved(document, before, (AxisSourceDto)picked.Value)))
					: current));
				return null;
			}) with { InUse = PickerExpressions.InUse(work.Document, RouteSources.Get(route, path)) };

	/// <summary>Another axis for one of the outputs of such a route.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="route">The route.</param>
	/// <param name="index">Which output, see <see cref="RouteSources.Outputs"/>.</param>
	public static PickerPage ChangeOutput(Workspace work, RouteDto route, int index)
	{
		// The two outputs of a fine axis can't be one, and neither can those of the halves of a split axis.
		var other = route is FineAxisRouteDto or SplitAxisRouteDto ? RouteSources.Outputs(route)[1 - index].Target : null;
		var page = PickerControls.OutputWarned(work, SecondOutputTitle(route, index), control => control is AxisTargetDto target && target != other, picked =>
		{
			work.Edit(document => RouteModifier.Replace(picked.Apply(document), route.Id, current => RouteSources.SetOutput(current, index, (AxisTargetDto)picked.Value)));
			return null;
		}, HalfWarning(work, route, (current, target) => RouteSources.SetOutput(current, index, target))) with { InUse = PickerExpressions.InUse(work.Document, RouteSources.Outputs(route).ElementAtOrDefault(index).Target) };
		return route is SplitAxisRouteDto split ? OfHalf(page, work, split, isUpper: index == 1) : page;
	}

	private static string SecondOutputTitle(RouteDto route, int index) => (route, index) switch
	{
		(FineAxisRouteDto, 0) => "Choose the output for the coarse part",
		(FineAxisRouteDto, _) => "Choose the output for the fine part",
		(AbsoluteRelativeRouteDto, 0) => "Choose the output that raises the value",
		(AbsoluteRelativeRouteDto, _) => "Choose the output that lowers the value. The same one works for both ways",
		(SplitAxisRouteDto, 0) => "Choose the output of the lower half",
		(SplitAxisRouteDto, _) => "Choose the output of the upper half",
		_ => "Choose an output",
	};

	/// <summary>Makes an axis route one of another kind. Asks for the second input or output if the kind has one more.</summary>
	/// <returns>Null if nothing had to be asked: the route is changed already.</returns>
	public static PickerPage? ChangeKind(Workspace work, RouteDto route, RouteKind kind)
	{
		switch (RouteKinds.Needs(route, kind))
		{
			case RouteKindNeed.SecondInput:
				return OtherAxis(work, other => WhatComesOut(result => Done(other, WithRange(work.Document, (AxisSourceDto)other.Value), (document, changed) =>
					changed is MergedAxisRouteDto merged ? RouteKinds.Combined(document, merged, result, work.Kinds) : changed)));
			case RouteKindNeed.UpperOutput:
				var lower = RouteSources.AxisOutputs(route).First();
				return HalfOutput(work, isUpper: true, lower, picked => Done(picked, picked.Value), () => Done(new(route), null));
			case RouteKindNeed.SecondOutput:
				var first = RouteSources.Outputs(route) is [var (_, target), ..] ? target : (route as AxisRouteDto)?.Target;
				return PickerControls.OutputWarned(work, kind == RouteKind.Fine ? "Which output gets the fine part?" : "Which output lowers the value? The same one works for both ways",
					control => control is AxisTargetDto chosen && (kind != RouteKind.Fine || chosen != first), picked => Done(picked, picked.Value),
					HalfWarning(work, route, (current, target) => RouteKinds.Convert(current, kind, target)));
			default:
				Done(new(route), null);
				return null;
		}

		PickerPage? Done(Picked<object> picked, object? extra, Func<ProfileDocument, RouteDto, RouteDto>? then = null)
		{
			work.Edit(document => RouteModifier.Replace(picked.Apply(document), route.Id, current =>
			{
				var changed = RouteKinds.Convert(current, kind, extra);
				return RouteReading.WithChoice(document, current, then?.Invoke(document, changed) ?? changed);
			}));
			return null;
		}
	}

	private static object? SourceOf(RouteDto route) => route switch
	{
		ButtonRouteDto button => button.Source,
		MacroRouteDto macro => macro.Source,
		ZonesRouteDto zones => zones.Source,
		StepsRouteDto steps => steps.Source,
		AxisRouteDto axis => axis.Source,
		AxisToMouseRouteDto mouse => mouse.Source,
		AxisToScrollRouteDto scroll => scroll.Source,
		_ => null,
	};

	private static object? TargetOf(RouteDto route) => route switch
	{
		ButtonRouteDto button => button.Target,
		AxisRouteDto axis => axis.Target,
		ZonesRouteDto { Zones: [var zone] } => zone.Target,
		_ => null,
	};

	private static RouteDto WithSource(ProfileDocument document, RouteDto route, object source) => (route, source) switch
	{
		(ButtonRouteDto button, ButtonSourceDto chosen) => button with { Source = PressWays.Replaced(button.Source, chosen) },
		(MacroRouteDto macro, ButtonSourceDto chosen) => macro with { Source = PressWays.Replaced(macro.Source, chosen) },
		(ZonesRouteDto zones, AxisSourceDto chosen) => zones with { Source = Moved(document, zones.Source, chosen) },
		(StepsRouteDto steps, AxisSourceDto chosen) => steps with { Source = Moved(document, steps.Source, chosen) },
		(_, AxisSourceDto chosen) when RouteModifier.Source(route) is { } before =>
			RouteModifier.WithSource(route, Moved(document, before, chosen)),
		_ => route,
	};

	/// <summary>The other axis with the settings the route has now. The range comes from the axis itself if the profile knows it.</summary>
	private static AxisSourceDto Moved(ProfileDocument document, AxisSourceDto before, AxisSourceDto chosen) => (before, chosen) switch
	{
		_ when DetailsInput.Key(before) is { Length: > 0 } key && key == DetailsInput.Key(chosen) => before,
		(DeviceAxisSourceDto old, DeviceAxisSourceDto axis) =>
			RouteReading.Moved(document, old, axis, RouteReading.KnownRange(document, axis) is { } known ? known.Mode : old.Mode),
		(MouseAxisSourceDto old, MouseAxisSourceDto mouse) => old with { Axis = mouse.Axis },
		(ComputedAxisSourceDto old, ComputedAxisSourceDto computed) => old with { Source = computed.Source },
		_ => WithRange(document, chosen),
	};

	private static AxisSourceDto WithRange(ProfileDocument document, AxisSourceDto source) =>
		source is DeviceAxisSourceDto axis && RouteReading.KnownRange(document, axis) is { } known ? known : source;

	private static RouteDto WithTarget(ProfileDocument document, RouteDto route, object target)
	{
		switch (route, target)
		{
			case (ButtonRouteDto button, ButtonTargetDto chosen):
				return button with { Target = chosen };
			case (ButtonRouteDto button, Macro):
				// It goes on doing the same until the user adds steps.
				return Kept(new MacroRouteDto
				{
					Id = route.Id,
					Layer = route.Layer,
					Source = button.Source,
					OnPress = ModeSteps.Actions(button.Target, ModeStepKind.Press),
					OnRelease = button.Target is ScrollTargetDto or MouseMoveTargetDto ? null : ModeSteps.Actions(button.Target, ModeStepKind.Release),
				});
			case (AxisRouteDto axis, AxisTargetDto chosen):
				return axis with { Target = chosen };
			case (AxisToMouseRouteDto mouse, MouseDirection chosen):
				return mouse with { Direction = chosen };
			case (AxisToScrollRouteDto scroll, ScrollAxis chosen):
				return scroll with { Axis = chosen };
			case (ZonesRouteDto { Zones: [var zone] } zones, ButtonTargetDto chosen):
				return zone.Target == chosen ? zones : zones with { Zones = [zone with { Target = chosen }] };
		}

		var source = route is ZonesRouteDto from ? from.Source : RouteModifier.Source(route);
		if (source is null)
		{
			return route;
		}

		// Another kind of route. It keeps the curve if the new kind can have one.
		return Kept(RouteModifier.Set(FromAxis(document, route.Id, route.Layer, source, target), RouteModifier.Get(route)));

		RouteDto Kept(RouteDto changed) => changed with { Replaces = route.Replaces };
	}
}
