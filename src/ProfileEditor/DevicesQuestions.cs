using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the list and the details of the Devices tab both start: adding and assigning devices.</summary>
public static class DevicesQuestions
{
	/// <summary>Asks for a name and adds the connected device or the output device of the line to the profile.</summary>
	public static void Add(Workspace work, DevicesRow row)
	{
		var view = DevicesView.Of(work);
		var model = view.Model;
		if (row.Section == DevicesSection.OtherOutputs)
		{
			view.Ask(new($"Your name for {row.Name}", $"vJoy {row.Slot}", null, name =>
			{
				var id = DevicesEdits.NewId(model.Outputs.Keys, name, "output");
				work.EndStep();
				work.Edit(document => DevicesEdits.AddOutput(document, id, name, row.Slot, model.Slot(row.Slot)));
				view.Select(PlaceText.OutputKey(id));
			}));
		}
		else if (!model.IsReadOnly && row.Current is { } hardware)
		{
			view.Ask(new($"Your name for {row.Name}", row.Name, null, name =>
			{
				var alias = DevicesEdits.NewId(model.Devices.Keys, name, "device");
				work.EndStep();
				work.Edit(document => DevicesEdits.AddInput(document, model.System, alias, name, hardware));
				view.Select(PlaceText.DeviceKey(alias));
			}));
		}
	}

	/// <summary>Which connected device is this one of the profile?</summary>
	public static void AssignInput(Workspace work, DevicesRow row)
	{
		// The devices of the moment, not those of when the question was asked: one may be plugged in while it is open.
		var view = DevicesView.Of(work);
		view.Ask(new($"Which device is “{row.Name}”?", null, Choices, key =>
		{
			if (Connected(view, key) is { } hardware)
			{
				Assign(work, row.Id!, hardware);
			}
		})
		{
			Moved = device => view.Model.Rows.Any(other => other.Current is { } current && ListenClient.IsSame(current, device)) ? DevicesChoices.HardwareKey(device) : null,
		});

		ImmutableArray<DevicesChoice>? Choices()
		{
			if (view.Report.List is null)
			{
				return null;
			}

			var model = view.Model;
			var hasOld = model.Devices.ContainsKey(row.Id!) && model.Identity(row.Id!, model.System) is not null;
			return
			[
				..model.Rows.Where(static other => other.Current is not null).Select(other => new DevicesChoice(DevicesChoices.HardwareKey(other.Current!), other.Current!.ProductName,
					other.Id is null ? "not in this profile" + Twin(model, other.Current)
					: other.Id == row.Id ? "assigned now"
					: $"is {other.Name}{(hasOld ? ", the two swap" : ", which loses it")}")),
			];
		}
	}

	/// <summary>Which device of the profile is this connected one?</summary>
	public static void UseAs(Workspace work, DevicesRow hardware)
	{
		var view = DevicesView.Of(work);
		var key = DevicesChoices.HardwareKey(hardware.Current!);
		view.Ask(new($"Use {hardware.Name} as", null, Choices, alias =>
		{
			if (Connected(view, key) is { } connected)
			{
				Assign(work, alias, connected);
			}
		})
		{
			// The device that the question is about can be pulled out too. Then there is nothing to choose until it is back.
			Obstacle = () => view.Report.List is not null && Connected(view, key) is null ? $"{hardware.Name} was unplugged" : null,
		});

		ImmutableArray<DevicesChoice>? Choices()
		{
			if (view.Report.List is null)
			{
				return null;
			}

			return
			[
				..view.Model.Rows.Where(static row => row.Section == DevicesSection.Inputs)
					.Select(static row => new DevicesChoice(row.Id!, row.Name, $"{row.Note}{(row.Current is null ? $", {row.Status.ToLowerInvariant()}" : null)}")),
			];
		}
	}

	public static void AssignOutput(Workspace work, DevicesRow row)
	{
		var view = DevicesView.Of(work);
		view.Ask(new($"Which output device is “{row.Name}”?", null, Choices, key =>
		{
			var number = uint.Parse(key);
			var slot = view.Model.Slot(number);
			work.EndStep();
			work.Edit(document => DevicesEdits.AssignOutput(document, row.Id!, number, slot));
			view.Select(row.Key);
		})
		{
			Gone = "not set up anymore",
		});

		ImmutableArray<DevicesChoice>? Choices()
		{
			var model = view.Model;
			return [..model.SlotNumbers(16).Select(number => new DevicesChoice(number.ToString(), model.SlotName(number), Note(model, number)))];
		}

		string Note(DevicesModel model, uint number)
		{
			var slot = model.Slot(number);
			var owner = model.Outputs.FirstOrDefault(output => output.Value.DeviceId == number);
			var use = owner.Key is null ? slot?.Status == OutputSlotStatus.Busy ? "used by another program" : "not in this profile"
				: owner.Key == row.Id ? "assigned now"
				: $"is {owner.Value.Name ?? "not named"}, the two swap";
			return slot?.ButtonCount is { } buttons ? $"{use}, {buttons} buttons" : use;
		}
	}

	/// <summary>Selects the device in the Inputs or Outputs tab, for when that opens.</summary>
	public static void Prepare(Workspace work, DevicesRow row, bool outputs, string? origin = null)
	{
		var view = ControlsView.Of(work);
		var place = outputs ? view.Outputs : view.Inputs;
		place.Group = row.Id is { } id ? ControlsModel.DeviceGroup(id) : row.Key;
		place.Origin = origin;

		// Otherwise that tab opens at the control of the selected route.
		work.SelectRoute(null);
	}

	private static DevicesRow? Connected(DevicesView view, string hardwareKey) =>
		view.Model.Rows.FirstOrDefault(row => row.Current is { } current && DevicesChoices.HardwareKey(current) == hardwareKey);

	private static void Assign(Workspace work, string alias, DevicesRow hardware)
	{
		var view = DevicesView.Of(work);
		var system = view.Model.System;
		var waited = view.StateOf(alias) is DeviceState.Missing or DeviceState.Unclear;
		work.EndStep();
		if (hardware.Id != alias || hardware.Match != DeviceMatchKind.Exact)
		{
			work.Edit(document => DevicesEdits.Assign(document, system, alias, hardware.Current!, hardware.Id));
		}

		view.TellAssigned(alias, hardware.Current!, waited);

		view.Select(PlaceText.DeviceKey(alias));
	}

	// Two of the same model look the same, except for this.
	private static string Twin(DevicesModel model, ConnectedDevice device) =>
		device.InstanceGuid is { } instance && model.Matches.Count(match => match.Current?.ProductGuid == device.ProductGuid) > 1
			? $", ID {instance.ToString()[..8]}"
			: string.Empty;
}
