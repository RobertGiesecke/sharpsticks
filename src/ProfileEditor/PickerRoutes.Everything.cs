using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One thing that "Route everything…" does.</summary>
/// <param name="Kind">What it is at both ends.</param>
/// <param name="Number">Of the input: the value of its <see cref="Axis"/>, or its button or hat.</param>
/// <param name="To">The same for the output. Null if none is left.</param>
/// <param name="Source">What is read. Of a hat, one of its directions.</param>
/// <param name="From">What the user calls it.</param>
public sealed record EverythingLine(FreeKind Kind, int Number, int? To, object Source, string From)
{
	public string Key => $"{Kind}-{Number}".ToLowerInvariant();

	public string? Target => To is { } to ? NameOf(Kind, to) : null;

	/// <summary>Why it goes nowhere. Null if it does.</summary>
	public string? WhyNot { get; init; }

	/// <summary><see cref="WhyNot"/> is about the input and not about the output, so no output is asked for.</summary>
	public bool IsInUse { get; init; }

	internal static string NameOf(FreeKind kind, int number) => kind switch
	{
		FreeKind.Axis => RouteText.AxisName((Axis)number),
		FreeKind.Hat => $"Hat {number}",
		_ => $"Button {number}",
	};
}

// A whole device to a virtual stick, as RouteAllTo of the library does it. Here each route is made at once, so that it can be changed afterwards.
public static partial class PickerRoutes
{
	public const string EverythingText = "Route everything…";

	/// <summary>
	/// What of a device has no route in the mode being edited, and where it would go: to the output with the same number, or to the lowest
	/// one that nothing uses and that has no name.
	/// </summary>
	public static ImmutableArray<EverythingLine> Everything(Workspace work, string device, string output)
	{
		if (work.Document.Outputs?.GetValueOrDefault(output) is not { } stick
		    || ControlsModel.Inputs(work).FirstOrDefault(group => group.Id == ControlsModel.DeviceGroup(device)) is not { } inputs
		    || ControlsModel.Outputs(work).FirstOrDefault(group => group.Id == ControlsModel.DeviceGroup(output)) is not { } outputs)
		{
			return [];
		}

		var text = new RouteText(work.Document);
		var found = new List<EverythingLine>();
		var places = new Dictionary<(FreeKind, int), string?>();
		object[] taken = [..outputs.Lines.Where(PickerFree.IsMeantForSomething).Select(static line => line.Control).OfType<object>()];
		Add(FreeKind.Axis, static control => control is DeviceAxisSourceDto axis ? (int)axis.Axis : null,
			(stick.Axes is { IsDefaultOrEmpty: false } axes ? [..axes] : Enum.GetValues<Axis>()).Except(taken.OfType<AxisTargetDto>().Select(static axis => axis.Axis)).Select(static axis => (int)axis));
		Add(FreeKind.Button, static control => control is DeviceButtonSourceDto button ? button.Button : null,
			Enumerable.Range(1, RoutingEverything.MaxButtons).Except(taken.OfType<OutputButtonTargetDto>().Select(static button => button.Button)));

		// Only as a whole: where one of its directions does something already, nobody knows what the others are for.
		var hats = inputs.Lines.Where(static line => line.Control is HatSourceDto).GroupBy(static line => ((HatSourceDto)line.Control!).Hat)
			.Where(static lines => MainDirections.All(direction => lines.Any(line => ((HatSourceDto)line.Control!).Direction == direction))).ToList();
		AddPaired(FreeKind.Hat, [..hats.Where(static lines => lines.All(static line => !line.InMode)).Select(static lines => (lines.Key, lines.First().Control!))],
			Enumerable.Range(1, OutputHatTargetDto.MaxHats).Except(taken.OfType<OutputHatTargetDto>().Select(static hat => hat.Hat)));
		foreach (var hat in hats)
		{
			// One that is in use as a whole is left out like a button that is.
			HatDirection[] used = [..hat.Where(static line => line.InMode).Select(static line => ((HatSourceDto)line.Control!).Direction)];
			if (used.Length > 0 && !MainDirections.All(used.Contains))
			{
				found.Add(new(FreeKind.Hat, hat.Key, null, hat.First().Control!, Said(FreeKind.Hat, hat.Key, hat.First().Control!))
				{
					WhyNot = $"{All([..used.Select(RouteText.DirectionName)])} already {(used.Length == 1 ? "has" : "have")} a use in {ModeTree.Name(work.Layer)}", IsInUse = true,
				});
			}
		}

		return [..found.OrderBy(static line => line.Kind).ThenBy(static line => line.Number)];

		void Add(FreeKind kind, Func<object?, int?> number, IEnumerable<int> free) => AddPaired(kind,
			[..inputs.Lines.Where(line => !line.InMode && number(line.Control) is not null).Select(line => (number(line.Control)!.Value, line.Control!)).OrderBy(static input => input.Value)], free);

		void AddPaired(FreeKind kind, ImmutableArray<(int Number, object Source)> controls, IEnumerable<int> free)
		{
			var pairs = RoutingEverything.Pair([..controls.Select(static control => control.Number)], free);
			for (var index = 0; index < controls.Length; index++)
			{
				var (number, source) = controls[index];
				found.Add(new(kind, number, pairs[index], source, Said(kind, number, source))
				{
					WhyNot = pairs[index] is null ? $"No free {kind switch { FreeKind.Axis => "axis", FreeKind.Hat => "hat", _ => "button" }} left{(WhereUsed(kind, number) is { } place ? $" · {place}" : null)}" : null,
				});
			}
		}

		string Said(FreeKind kind, int number, object source)
		{
			var end = source switch
			{
				AxisSourceDto axis => text.Source(axis),
				HatSourceDto hat => text.Hat(hat.Device, hat.Hat),
				_ => text.Source((ButtonSourceDto)source),
			};
			var word = EverythingLine.NameOf(kind, number);
			return end.IsNamed && end.Name != word ? $"{end.Name}, {word}" : word;
		}

		// "Free" means in all modes, and here only one of them is seen. So this says where the output with the same number is used, or else the first one.
		string? WhereUsed(FreeKind kind, int number)
		{
			if (!places.TryGetValue((kind, number), out var place))
			{
				ControlLine[] used = [..outputs.Lines.Where(line => line.InProfile && PickerFree.KindOf(line.Control) == kind)];
				place = (used.FirstOrDefault(line => Which(line.Control) == number) ?? used.FirstOrDefault()) is { } line
				        && ControlsModel.OutputUses(work, outputs.Id, line.Origin) is [{ Place.Mode: { } mode }, ..]
					? $"{EverythingLine.NameOf(kind, Which(line.Control))} is used in {ModeTree.Name(work.Layers, mode)}" : null;
				places[(kind, number)] = place;
			}

			return place;
		}

		static string All(string[] names) => names is [var only] ? only : $"{string.Join(", ", names[..^1])} and {names[^1]}";

		static int Which(object? control) => control switch
		{
			AxisTargetDto axis => (int)axis.Axis,
			OutputHatTargetDto hat => hat.Hat,
			OutputButtonTargetDto button => button.Button,
			_ => 0,
		};
	}

	/// <summary>How many buttons and hats the virtual stick needs for these lines. 0 if it needs none.</summary>
	public static (int Buttons, int Hats) Counts(IEnumerable<EverythingLine> lines)
	{
		var (buttons, hats) = (0, 0);
		foreach (var line in lines)
		{
			(buttons, hats) = line.Kind switch
			{
				FreeKind.Button => (Math.Max(buttons, line.To ?? 0), hats),
				FreeKind.Hat => (buttons, Math.Max(hats, line.To ?? 0)),
				_ => (buttons, hats),
			};
		}

		return (buttons, hats);
	}

	/// <summary>Makes the routes in the mode being edited, as one step for undo.</summary>
	public static void AddEverything(Workspace work, string output, ImmutableArray<EverythingLine> lines)
	{
		var layer = work.Layer.Id;
		var (buttons, hats) = Counts(lines);
		work.EndStep();
		work.Edit(document =>
		{
			document = WithCounts(document, output, buttons, hats);
			var first = string.Empty;
			foreach (var line in lines)
			{
				if (line.To is not { } to)
				{
					continue;
				}

				if (line.Source is HatSourceDto hat)
				{
					document = WithHat(document, layer, hat, output, to, ref first);
					continue;
				}

				var id = ModeEdits.NewId(document, "r");
				RouteDto route = line.Source is AxisSourceDto axis
					? new AxisRouteDto { Id = id, Layer = layer, Source = WithRange(document, axis), Target = new() { Output = output, Axis = (Axis)to } }
					: new ButtonRouteDto { Id = id, Layer = layer, Source = (ButtonSourceDto)line.Source, Target = new OutputButtonTargetDto { Output = output, Button = to } };
				document = document with { Routes = document.Routes.OrEmpty().Add(RouteReading.WithChoice(document, null, route)) };
			}

			return document;
		}, describe: (before, after) => (after.Routes.OrEmpty().Length - before.Routes.OrEmpty().Length) is var count && count == 1
			? $"1 route added to {ModeTree.Name(work.Layer)}." : $"{count} routes added to {ModeTree.Name(work.Layer)}.");
		work.EndStep();
	}
}
