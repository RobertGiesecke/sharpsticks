using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The questions about grouped inputs: which input a part is, and which part an input is.</summary>
public static class PickerGroups
{
	/// <summary>What the lists of kinds and the search call a kind.</summary>
	public static string KindName(DeviceGroupKind kind) => GroupParts.KindName(kind).ToLowerInvariant();

	/// <summary>What stands behind the name of a group.</summary>
	/// <returns>Null if the name ends with the word for it, before its number: "Thumbstick", "Hat 2" or "Zoom wheel".</returns>
	public static string? KindBeside(string name, DeviceGroupKind kind)
	{
		var said = name.TrimEnd([.." 0123456789"]);
		var text = KindName(kind);

		// A "Kill switch" can be a hat all the same.
		var isSaid = kind == DeviceGroupKind.Hat
			? said.EndsWith("hat", StringComparison.OrdinalIgnoreCase) || said.EndsWith(text, StringComparison.OrdinalIgnoreCase)
			: said.EndsWith(text[(text.LastIndexOf(' ') + 1)..], StringComparison.OrdinalIgnoreCase);
		return isSaid ? null : text;
	}

	/// <summary>A kind in the lists that add one. There a stick says that it is for both.</summary>
	public static string AddName(DeviceGroupKind kind) => kind == DeviceGroupKind.Thumbstick ? "Stick or thumbstick" : GroupParts.KindName(kind);

	/// <summary>Asks which input a part of a group is. All of the device's are offered, by the device's words: those are what a part is made of.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="alias">The device.</param>
	/// <param name="id">The group.</param>
	/// <param name="part">The part.</param>
	/// <param name="done">Gets the answer.</param>
	/// <param name="beside">The input that the part has already, if one more is asked for. See <see cref="CanJoin"/>.</param>
	public static PickerPage InputOfPart(Workspace work, string alias, string id, GroupPart part, Action<DeviceInput> done, DeviceInput? beside = null)
	{
		var device = work.Document.Devices![alias];
		var group = ControlsModel.Inputs(work, allDirections: true).First(group => group.Id == ControlsModel.DeviceGroup(alias));
		var lines = new Dictionary<DeviceInput, ControlLine>();
		foreach (var line in group.Lines)
		{
			foreach (var source in (object?[])[line.Control, line.Twin])
			{
				if (DeviceInput.Of(source) is { } input && input.Axis is not null == part.IsAxis && (beside is not { } first || CanJoin(first, input)))
				{
					lines[input] = line;
				}
			}
		}

		return new()
		{
			Title = beside is { } with ? $"What does the device report with {InputNames.Word(with)}?" : $"Which input is {InputNames.OfGroup(device, id)} {part.Word}?",
			// The lists have the parts of a group together. Here all of them are in the order of their numbers.
			Items = [..lines.Keys.OrderBy(static input => input.Hat ?? 0).ThenBy(static input => input.Direction).ThenBy(static input => input.Button).ThenBy(static input => input.Axis).Select(input => Item(input, lines[input]))],
			Listen = (_, control) => control.Group == group.Id && InputNames.OfWord(control.Origin) is { } input ? Heard(input) : null,
			Hear = (_, heard) => heard.Device is { } hardware && DevicesView.Of(work).Current(alias) is { } current && ListenClient.IsSame(current, hardware) && GroupAsking.InputOf(heard.Control) is { } input
				? Heard(input)
				: null,
			Hears = Hears(part.IsAxis),
		};

		PickerItem? Heard(DeviceInput input) => lines.GetValueOrDefault(input) is { } line ? Item(input, line) with { Live = (group.Id, line) } : null;

		PickerItem Item(DeviceInput input, ControlLine line) => new()
		{
			Text = InputNames.Word(input),
			Sub = string.Join(", ", ((string?[])[InputNames.Own(device, input), From(input)]).OfType<string>()),
			Category = part.IsAxis ? "Axis" : "Button",
			Mark = new(group.Id, line, false),
			Of = line.End,
			Choose = () =>
			{
				done(input);
				return null;
			},
		};

		string? From(DeviceInput input) => InputNames.GroupOf(device, input) is not { } place || place.Id == id && place.Kind.Key == part.Key ? null
			: $"moves here from {(place.Id == id ? InputNames.PartName(device, place) : InputNames.OfGroup(device, place.Id))}";
	}

	/// <summary>A part can have a button and a direction of a hat.</summary>
	public static bool CanJoin(DeviceInput first, DeviceInput second) => first.Axis is null && second.Axis is null && first.Button is null != second.Button is null;

	/// <summary>The groups of a device with more than one part, for a zone of a picture that stands for all of them.</summary>
	/// <param name="done">Gets the key of the group.</param>
	public static IEnumerable<PickerItem> Whole(Workspace work, string alias, Action<string> done) => work.Document.Devices?.GetValueOrDefault(alias) is not { Groups: { } groups } device ? []
		: groups.Where(static group => group.Value.Parts is { Count: > 1 }).Select(group => new PickerItem
		{
			Text = InputNames.OfGroup(device, group.Key),
			Sub = $"one zone for {string.Join(", ", GroupParts.InOrder(group.Value).Select(static part => part.Kind.Word))}",
			Category = GroupParts.KindName(group.Value.Kind),
			Choose = () =>
			{
				done(group.Key);
				return null;
			},
		});

	/// <summary>The words of the buttons that open <see cref="PartOf"/>. Of all kinds of groups, only a stick has axes.</summary>
	public static string PartOfText(DeviceInput input) => input.Axis is null ? "Part of a hat, trigger or wheel" : "Part of a stick";

	/// <summary>The tooltip of such a button for an axis.</summary>
	public const string AxisTip = "Say that this axis is one direction of a stick, or its twist.";

	/// <summary>Asks which part of a control with several an input is. The answer makes the group if it is a new one.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="alias">The device.</param>
	/// <param name="input">The input. It is in no group.</param>
	public static PickerPage PartOf(Workspace work, string alias, DeviceInput input)
	{
		var device = work.Document.Devices![alias];
		return new() { Title = $"Which part is {InputNames.Word(input)}?", Items = [..GroupEdits.PartsFor(device, input).Select(place => place.Group is { } id ? OfGroup(id, place.Part) : OfNew(place.Kind, place.Part))] };

		PickerItem OfGroup(string id, GroupPart part)
		{
			var has = device.Groups![id].Parts?.GetValueOrDefault(part.Key);
			return new()
			{
				Text = $"{InputNames.OfGroup(device, id)} {part.Word}",
				Sub = has is null ? string.Empty : $"together with {string.Join(" and ", has.Inputs.Select(InputNames.Word))}",
				Choose = () => Choose(id, document => GroupEdits.Fill(document, alias, id, part.Key, [..has?.Inputs ?? [], input])),
			};
		}

		PickerItem OfNew(DeviceGroupKind kind, GroupPart part) => new()
		{
			Text = $"New {KindName(kind)}, {part.Word}",
			Category = "New",
			Choose = () =>
			{
				var id = GroupEdits.NewId(device, kind);
				return Choose(id, document => GroupEdits.Fill(GroupEdits.Add(document, alias, id, kind), alias, id, part.Key, input));
			},
		};

		PickerPage? Choose(string id, Func<ProfileDocument, ProfileDocument> change)
		{
			work.EndStep();
			work.Edit(change);
			GroupsView.Of(work).Show((alias, id));
			return null;
		}
	}

	/// <summary>The kinds of controls that can be a part, as <c>listen.start</c> names them.</summary>
	public static ImmutableArray<string> Hears(bool isAxis) => isAxis
		? [ListenMessages.NameOf(RuntimeControlKind.Axis)]
		: [ListenMessages.NameOf(RuntimeControlKind.Button), ListenMessages.NameOf(RuntimeControlKind.Hat)];
}
