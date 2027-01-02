using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// A whole hat to a hat of a virtual stick: four routes, up, right, down and left. Two of them together make a diagonal.
public static partial class PickerRoutes
{
	public const string WholeHatText = "The whole hat…";

	internal static readonly ImmutableArray<HatDirection> MainDirections = [HatDirection.Up, HatDirection.Right, HatDirection.Down, HatDirection.Left];

	/// <summary>Puts each hat that the list has into it once more, as a whole. One without a name is only there for who types, like its directions.</summary>
	private static PickerPage WithWholeHats(Workspace work, PickerPage page, Action? added)
	{
		var text = new RouteText(work.Document);
		PickerItem[] whole =
		[
			..page.Items.Select(static item => item.Mark?.Line.Control).OfType<HatSourceDto>().DistinctBy(static hat => (hat.Device, hat.Hat)).Select(hat =>
			{
				var end = text.Hat(hat.Device, hat.Hat);
				return new PickerItem
				{
					Text = $"{end.Name}, all directions", Sub = end.Group, Words = [$"Hat {hat.Hat}", "whole hat"], Called = [end.Name, $"Hat {hat.Hat}"], Category = "Hat", OnlyFiltered = !end.IsNamed, IsAside = true,
					Choose = () => WholeHat(work, new(hat), hat, added),
				};
			}),
		];
		return whole.Length == 0 ? page : page with { Items = page.Items.InsertRange(0, whole) };
	}

	/// <summary>A direction of a hat goes to one of a hat before it goes to a button, and all of its hat can go along.</summary>
	private static PickerPage OfDirection(Workspace work, PickerPage page, Picked<object> source, HatSourceDto hat, Action? added)
	{
		PickerItem[] free = [..page.Items.TakeWhile(static item => item.Group == PickerFree.Heading)];
		return page with
		{
			Items =
			[
				..free.OrderBy(static item => item.Mark is not { Line.Control: OutputHatTargetDto }),
				new()
				{
					Text = WholeHatText, Reason = $"all of {new RouteText(work.Document).Hat(hat.Device, hat.Hat).Name}, in four routes", Words = [$"Hat {hat.Hat}"],
					Group = SeveralHeading, KeepsHeading = true, IsAside = true, Choose = () => WholeHat(work, source, hat, added),
				},
				..page.Items.Skip(free.Length),
			],
		};
	}

	/// <summary>Asks which hat of a virtual stick it goes to.</summary>
	/// <param name="source">What was chosen, with what it needs in the profile.</param>
	/// <param name="hat">Any direction of the hat.</param>
	private static PickerPage WholeHat(Workspace work, Picked<object> source, HatSourceDto hat, Action? added)
	{
		var (free, used) = (new List<PickerItem>(), new List<PickerItem>());
		var groups = ControlsModel.Outputs(work).ToDictionary(static group => group.Id);
		var devices = DevicesView.Of(work).Model;
		foreach (var (id, output) in work.Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty)
		{
			var hats = groups[ControlsModel.DeviceGroup(id)].Lines.Where(static line => line.Control is OutputHatTargetDto).ToLookup(static line => ((OutputHatTargetDto)line.Control!).Hat);
			foreach (var lines in hats)
			{
				string[] taken = [..lines.Where(PickerFree.IsMeantForSomething).Select(static line => RouteText.DirectionName(((OutputHatTargetDto)line.Control!).Direction))];
				(taken.Length == 0 ? free : used).Add(Item(lines.Key, taken.Length == 0 ? null : $"{string.Join(", ", taken)} {(taken.Length == 1 ? "is" : "are")} used or named", taken.Length > 0));
			}

			if (hats.Select(static lines => lines.Key).DefaultIfEmpty().Max() is var last and < OutputHatTargetDto.MaxHats)
			{
				free.Add(Item(last + 1, "a new one", false));
			}

			PickerItem Item(int number, string? reason, bool isTaken) => new()
			{
				Text = $"Hat {number}", Sub = output.ShownName, Reason = reason, Category = isTaken ? "in use" : "Hat", IsTaken = isTaken, Words = ["whole hat"],
				Warning = OutputHats.HowToAdd(devices.Slot(output.DeviceId), number) is null ? null : "vJoy lacks it, see the details of the virtual stick",
				Choose = () => AddWhole(work, source, hat, id, number, added),
			};
		}

		if (free.Count + used.Count == 0)
		{
			free.Add(new() { Text = "No virtual stick", Refusal = new("the profile has none yet"), Choose = static () => null });
		}

		return new() { Title = $"Which hat gets all of {new RouteText(work.Document).Hat(hat.Device, hat.Hat).Name}?", Items = [..free, ..used] };
	}

	private static PickerPage? AddWhole(Workspace work, Picked<object> source, HatSourceDto hat, string output, int number, Action? added)
	{
		var layer = work.Layer.Id;
		var first = string.Empty;
		work.Chose(new OutputHatTargetDto { Output = output, Hat = number, Direction = HatDirection.Left });
		work.EndStep();
		work.Edit(document => WithHat(WithCounts(source.Apply(document), output, 0, number), layer, hat, output, number, ref first));
		work.EndStep();
		work.SelectRoute(first);
		added?.Invoke();
		return null;
	}

	private static ProfileDocument WithHat(ProfileDocument document, string layer, HatSourceDto hat, string output, int number, ref string first)
	{
		foreach (var direction in MainDirections)
		{
			var id = ModeEdits.NewId(document, "r");
			first = first.Length == 0 ? id : first;
			document = document with
			{
				Routes = document.Routes.OrEmpty().Add(new ButtonRouteDto
				{
					Id = id, Layer = layer, Source = hat with { Direction = direction }, Target = new OutputHatTargetDto { Output = output, Hat = number, Direction = direction },
				}),
			};
		}

		return document;
	}

	/// <summary>Gives a virtual stick of the profile at least so many buttons and hats.</summary>
	private static ProfileDocument WithCounts(ProfileDocument document, string id, int buttons, int hats) =>
		document.Outputs?.GetValueOrDefault(id) is not { } output || (output.ButtonCount is not { } count || count >= buttons) && (output.HatCount ?? 0) >= hats ? document
			: document with
			{
				Outputs = document.Outputs.SetItem(id, output with
				{
					ButtonCount = output.ButtonCount is { } known ? Math.Max(known, buttons) : null,
					HatCount = Math.Max(output.HatCount ?? 0, hats) is > 0 and var most ? most : output.HatCount,
				}),
			};
}
