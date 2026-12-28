using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Adds routes and changes what they read and write. The kind of a route follows from its two ends.</summary>
public static class PickerRoutes
{
	/// <summary>The output "several steps". It is no control, so it stands beside them.</summary>
	private sealed record Macro;

	/// <summary>Asks for an input and an output and adds the route to the mode being edited.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="added">Called when the new route is there and selected.</param>
	public static PickerPage Add(Workspace work, Action? added = null) =>
		PickerControls.Input(work, "New route: choose an input", static _ => true, source => AddFrom(work, source, added));

	/// <summary>The input or the output is known already, as in the lists of controls.</summary>
	public static PickerPage AddWith(Workspace work, object control, Action? added = null) => control is AxisSourceDto or ButtonSourceDto
		? AddFrom(work, new Picked<object>(control), added)
		: PickerControls.Input(work, "New route: choose the input", PickerControls.IsAxis(control) ? PickerControls.IsAxis : static _ => true,
			source => Make(work, source, new(control), added));

	private static PickerPage AddFrom(Workspace work, Picked<object> source, Action? added) =>
		Output(work, "Choose its output", source.Value is AxisSourceDto, target => Make(work, source, target, added));

	private static PickerPage Output(Workspace work, string title, bool isAxis, Func<Picked<object>, PickerPage?> done) => isAxis
		? PickerControls.Output(work, title, static _ => true, done)
		: PickerControls.Output(work, title, PickerControls.IsButton, done, new PickerItem
		{
			Text = "New macro",
			Sub = "several steps, one after the other",
			Group = "Macros",
			Choose = () => done(new(new Macro())),
		});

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
		ButtonTargetDto button => new ZonesRouteDto { Id = id, Layer = layer, Source = source, Zones = [NewZone(document, button, [])] },
		_ => throw new ArgumentException("Not an output.", nameof(target)),
	};

	/// <summary>A zone at the upper end of the axis, or at the lower one if the upper is taken.</summary>
	/// <param name="fromZero">The route reads the axis from 0 to 1.</param>
	public static ZoneDto NewZone(ProfileDocument document, ButtonTargetDto target, ImmutableArray<ZoneDto> others, bool fromZero = false)
	{
		var isTaken = others.Any(static zone => zone.Max > 0.5);
		var (low, lowEnd) = fromZero ? (0.0, 0.25) : (-1.0, -0.5);
		return new() { Id = ModeEdits.NewId(document, "z"), Min = isTaken ? low : 0.5, Max = isTaken ? lowEnd : 1.0, Target = target };
	}

	//TODO: the ends of merged axes, fine axes and absolute from relative. They have two inputs or outputs each.
	public static bool CanChangeInput(RouteDto route) =>
		route is ButtonRouteDto or MacroRouteDto or ZonesRouteDto or AxisRouteDto or AxisToMouseRouteDto or AxisToScrollRouteDto;

	/// <summary>Not for a macro or several zones: each of their lines has its own output.</summary>
	public static bool CanChangeOutput(RouteDto route) =>
		route is ButtonRouteDto or AxisRouteDto or AxisToMouseRouteDto or AxisToScrollRouteDto or ZonesRouteDto { Zones.Length: 1 };

	public static PickerPage ChangeInput(Workspace work, RouteDto route) =>
		PickerControls.Input(work, "Choose an input",
			route is ButtonRouteDto or MacroRouteDto ? PickerControls.IsButton : PickerControls.IsAxis, picked =>
			{
				work.Edit(document => RouteModifier.Replace(picked.Apply(document), route.Id, current =>
					RouteReading.MovePositions(document, current, RouteReading.WithChoice(document, current, WithSource(document, current, picked.Value)))));
				return null;
			});

	public static PickerPage ChangeOutput(Workspace work, RouteDto route) =>
		Output(work, "Choose an output", route is not ButtonRouteDto, picked =>
		{
			// The new kind can have a setting that the old one didn't: zones are positions in the range.
			work.Edit(document => RouteModifier.Replace(picked.Apply(document), route.Id, current =>
				RouteReading.WithChoice(document, current, WithTarget(document, current, picked.Value))));
			return null;
		});

	private static RouteDto WithSource(ProfileDocument document, RouteDto route, object source) => (route, source) switch
	{
		(ButtonRouteDto button, ButtonSourceDto chosen) => button with { Source = chosen },
		(MacroRouteDto macro, ButtonSourceDto chosen) => macro with { Source = chosen },
		(ZonesRouteDto zones, AxisSourceDto chosen) => zones with { Source = Moved(document, zones.Source, chosen) },
		(_, AxisSourceDto chosen) when RouteModifier.Source(route) is { } before =>
			RouteModifier.WithSource(route, Moved(document, before, chosen)),
		_ => route,
	};

	/// <summary>The other axis with the settings the route has now. The range comes from the axis itself if the profile knows it.</summary>
	private static AxisSourceDto Moved(ProfileDocument document, AxisSourceDto before, AxisSourceDto chosen) => (before, chosen) switch
	{
		_ when DetailsInput.Key(before) is { Length: > 0 } key && key == DetailsInput.Key(chosen) => before,
		(DeviceAxisSourceDto old, DeviceAxisSourceDto axis) =>
			RouteReading.Moved(document, old, axis, KnownRange(document, axis) is { } known ? known.Mode : old.Mode),
		(MouseAxisSourceDto old, MouseAxisSourceDto mouse) => old with { Axis = mouse.Axis },
		_ => WithRange(document, chosen),
	};

	private static AxisSourceDto WithRange(ProfileDocument document, AxisSourceDto source) =>
		source is DeviceAxisSourceDto axis && KnownRange(document, axis) is { } known ? known : source;

	/// <summary>
	/// The axis with the range and direction it has elsewhere in the profile. One that rests at an end gives
	/// its range itself, so the route says nothing about it. Null if nothing is known.
	/// </summary>
	public static DeviceAxisSourceDto? KnownRange(ProfileDocument document, DeviceAxisSourceDto axis)
	{
		if (AxisReading.RestingEnd(document.Devices, axis) is not null)
		{
			return axis;
		}

		var key = DetailsInput.Key(axis);
		var used = document.Routes.OrEmpty()
			.Select(static route => route is ZonesRouteDto zones ? zones.Source : RouteModifier.Source(route))
			.OfType<DeviceAxisSourceDto>()
			.FirstOrDefault(source => DetailsInput.Key(source) == key);
		if (used is not null)
		{
			return axis with { Mode = used.Mode, Invert = used.Invert };
		}

		var device = document.Devices?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, axis.Device)).Value;
		var neutral = device?.Axes?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, axis.Axis.ToString())).Value?.Neutral;
		return neutral?.Kind is NeutralKind.Center ? axis : null;
	}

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
					OnRelease = button.Target is ScrollTargetDto ? null : ModeSteps.Actions(button.Target, ModeStepKind.Release),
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

		RouteDto Kept(RouteDto changed) => changed with { Name = route.Name, Replaces = route.Replaces };
	}
}
