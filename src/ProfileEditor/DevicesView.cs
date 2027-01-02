using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the app said about the devices of this PC.</summary>
public sealed record DevicesReport
{
	/// <summary>A key of the identities of a device: the system the app runs on.</summary>
	public required string System { get; init; }

	/// <summary>Null as long as nobody has looked, or if that failed.</summary>
	public DeviceList? List { get; init; }

	public bool IsReading { get; init; }

	/// <summary>The app doesn't look for devices, such as without its icon.</summary>
	public bool IsUnavailable { get; init; }

	public string? Failure { get; init; }

	/// <summary>The devices of the shared file, if the profile uses one and it can be read.</summary>
	public DeviceFileDocument? File { get; init; }

	public string? FileFailure { get; init; }
	public ImmutableArray<string> SharedWith { get; init; } = [];

	/// <summary>The devices of the profile that are connected, but that can't be read. The live values tell that, not the list.</summary>
	public ImmutableHashSet<string> Unreadable { get; init; } = NoneUnreadable;

	internal static ImmutableHashSet<string> NoneUnreadable { get; } = ImmutableHashSet.Create<string>(ProfileIds.Comparer);

	/// <param name="message">The reply to devices.get, or the event devices.changed.</param>
	public static DevicesReport Read(JsonElement message, string fallbackSystem)
	{
		var system = message.TryGetProperty("system", out var element) ? element.GetString()! : fallbackSystem;
		var state = message.GetProperty("state").GetString();
		var text = message.TryGetProperty("message", out var problem) ? problem.GetString() : null;
		var report = new DevicesReport
		{
			System = system,
			IsReading = state == "reading",
			IsUnavailable = state == "unavailable",
			Failure = state == "failed" ? text : null,
		};
		if (state == "ready")
		{
			// The pairs of the host belong to the profile as it was applied. The page pairs again after each
			// change, so it keeps only what is connected.
			var devices = message.GetProperty("devices").Deserialize(DeviceListJsonContext.Default.ImmutableArrayDeviceMatch);
			var slots = message.GetProperty("outputs").Deserialize(DeviceListJsonContext.Default.ImmutableArrayOutputSlot);
			report = report with
			{
				List = new()
				{
					System = system,
					Devices = [..devices.Select(static device => device.Current).OfType<ConnectedDevice>().OrderBy(static device => device.Number)],
					Outputs = [..slots.Where(static slot => slot.Status != OutputSlotStatus.Missing).OrderBy(static slot => slot.DeviceId)],
				},
			};
		}

		if (!message.TryGetProperty("deviceFile", out var file))
		{
			return report;
		}

		report = report with
		{
			SharedWith = [..file.GetProperty("sharedWith").EnumerateArray().Select(static name => name.GetString()!)],
			FileFailure = file.TryGetProperty("message", out var failure) ? failure.GetString() : null,
		};
		return file.TryGetProperty("document", out var document)
			? report with { File = ProfileJson.ParseDevices(document.GetRawText()) }
			: report;
	}
}

/// <summary>Something the tab has to ask: a name, or which device.</summary>
/// <param name="Name">The proposed name. Null if one of the choices is wanted.</param>
/// <param name="Choices">
/// What there is to choose now. Asked again whenever something has changed while the question is open, such as a device
/// that was plugged in. Returns null while nobody knows, and then the lines stay as they are.
/// </param>
/// <param name="Done">Gets the name, or the key of the choice.</param>
public sealed record DevicesQuestion(string Title, string? Name, Func<ImmutableArray<DevicesChoice>?>? Choices, Action<string> Done)
{
	/// <summary>What a line says whose device is not there anymore.</summary>
	public string Gone { get; init; } = "unplugged";

	/// <summary>Said if there is nothing to choose.</summary>
	public string Empty { get; init; } = "No connected device was found.";

	/// <summary>Why none of the lines can be chosen right now, said once under the field. Returns null if they can.</summary>
	public Func<string?>? Obstacle { get; init; }

	/// <summary>
	/// The choice that a connected device is, for a question that is also answered by pressing or moving something
	/// on the device that is meant. Null if the device is no answer. Not set: nothing is listened to.
	/// </summary>
	public Func<ConnectedDevice, string?>? Moved { get; init; }
}

/// <summary>
/// What the Devices tab shows. Kept with the workspace, because the tab is created again each time it
/// is opened, and because the list and the details are two components.
/// </summary>
public sealed class DevicesView
{
	private static readonly ConditionalWeakTable<Workspace, DevicesView> Views = [];

	private readonly Workspace _Work;
	private readonly PaneSelection _Selection;
	private DevicesModel? _Model;
	private int _Events;

	private DevicesView(Workspace work)
	{
		_Work = work;
		// Back, forward and search select a device there too.
		_Selection = PaneSelection.Of(work);
		_Selection.Changed += () => Changed?.Invoke();
		Report = new() { System = work.Document.Origin?.Os ?? DeviceMatching.Windows };
	}

	public static DevicesView Of(Workspace work) => Views.GetValue(work, static work => new(work));

	/// <summary>Null for a workspace that nothing was ever asked about, such as one that is only made to work something out.</summary>
	public static DevicesView? Find(Workspace work) => Views.TryGetValue(work, out var view) ? view : null;

	public DevicesReport Report { get; private set; }
	public DevicesQuestion? Question { get; private set; }

	/// <summary>The revision of the profile that the app was last asked about. An Apply may restart it on other outputs.</summary>
	public int? AskedRevision { get; private set; }

	public event Action? Changed;

	/// <summary>
	/// The user has said which connected device a device of the profile is. The last value says whether its routes
	/// waited for that.
	/// </summary>
	public event Action<string, ConnectedDevice, bool>? Assigned;

	internal void TellAssigned(string alias, ConnectedDevice hardware, bool waited) => Assigned?.Invoke(alias, hardware, waited);

	private (ImmutableSortedDictionary<string, DeviceDto> Devices, DevicesReport Report, ImmutableArray<DeviceMatch> Matches)? _Paired;

	/// <summary>The devices of the profile, from its own file or the shared one.</summary>
	public ImmutableSortedDictionary<string, DeviceDto> Devices =>
		_Work.Document.Devices ?? Report.File?.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;

	// Not the model: that has every control of every device, and the rows of the routes ask this for each of them after each edit.
	private ImmutableArray<DeviceMatch> Paired
	{
		get
		{
			var devices = Devices;
			if (_Paired is not var (known, report, matches) || !ReferenceEquals(known, devices) || !ReferenceEquals(report, Report))
			{
				matches = DeviceMatch.Find(devices, Report.List);
				_Paired = (devices, Report, matches);
			}

			return matches;
		}
	}

	/// <summary>
	/// Before the profile is sent to become the profile's file: takes in what the found devices report about themselves
	/// now, if it differs from what is stored. See <see cref="DevicesEdits.Refresh"/>.
	/// </summary>
	public void StoreDetails()
	{
		if (Report.List is null || _Work.Document.Devices is null)
		{
			return;
		}

		// Each identity stays where it is, whatever the user has chosen for changes: in the library, or in the profile.
		var (system, now, followed) = (Report.System, DateTimeOffset.UtcNow, _Work.Document.Followed);
		foreach (var matches in Paired.Where(static match => match.Alias is not null).ToLookup(match => followed?.Library is { } library && DeviceLibrary.Follows(library, followed.Own, match.Alias!, $"identities.{system}")))
		{
			_Work.Restate(document => DevicesEdits.Refresh(document, system, [..matches], now), goesToLibrary: matches.Key);
		}
	}

	/// <summary>Whether a device of the profile is connected, as far as the app has said.</summary>
	public DeviceState StateOf(string alias) =>
		Report.List is null || Paired.FirstOrDefault(match => ProfileIds.Comparer.Equals(match.Alias, alias)) is not { } match ? DeviceState.Unknown
		: match.Ambiguous ? DeviceState.Unclear
		: match.Current is null ? DeviceState.Missing
		: DeviceState.Connected;

	/// <summary>The connected device that a device of the profile is.</summary>
	public ConnectedDevice? Current(string alias) =>
		Report.List is null ? null : Paired.FirstOrDefault(match => ProfileIds.Comparer.Equals(match.Alias, alias))?.Current;

	/// <summary>The name of an input that the connected device lacks, see <see cref="RouteText.Lacking"/>. Null if it isn't connected.</summary>
	public string? Lacking(string alias, object? control) =>
		Current(alias) is not { } device ? null
		: Devices.GetValueOrDefault(alias)?.Identities?.GetValueOrDefault(Report.System) is var stored && RouteText.Lacking(control, device.Axes ?? stored?.Axes,
			device.ButtonCount ?? stored?.ButtonCount, device.HatCount ?? stored?.HatCount) is { } name ? name
		: null;

	public DevicesModel Model => _Model is { } model && model.IsFor(_Work.Document, Report) && model.ShowsVirtual == ShowsVirtual
		? model
		: _Model = new(_Work, Report, ShowsVirtual);

	/// <summary>The list also has the virtual sticks that other programs write. They are left out at first, because nobody wants to take one by accident.</summary>
	public bool ShowsVirtual
	{
		get;
		set
		{
			field = value;
			Changed?.Invoke();
		}
	}

	/// <summary>The selected line. The first one if it is gone or none was selected.</summary>
	public DevicesRow? Selected =>
		Model.Rows.FirstOrDefault(row => ProfileIds.Comparer.Equals(row.Key, _Selection.Device)) ?? Model.Rows.FirstOrDefault();

	/// <param name="key"><see cref="PlaceText.DeviceKey"/> or <see cref="PlaceText.OutputKey"/>, for example.</param>
	public void Select(string key)
	{
		_Work.EndStep();
		_Selection.SelectDevice(key);
	}

	public void Ask(DevicesQuestion? question)
	{
		Question = question;
		Changed?.Invoke();
	}

	/// <summary>Asks the app what is connected. The answer may come in two parts, see <see cref="OnDevicesChanged"/>.</summary>
	public async Task LoadAsync(HostConnection host)
	{
		AskedRevision = _Work.Revision;
		var events = _Events;
		Update(Report with { IsReading = true, Failure = null });
		DevicesReport report;
		try
		{
			var reply = await host.AskAsync("devices.get", json => json.WriteString("profile", _Work.ProfileId));
			report = DevicesReport.Read(reply, Report.System);
		}
		catch (Exception exception) when (exception is HostException or ProfileException or JsonException)
		{
			report = Report with { IsReading = false, Failure = (exception as ProfileException)?.Reason ?? exception.Message };
		}

		// The list itself can overtake the reply that only announces it.
		if (report.IsReading && events != _Events)
		{
			return;
		}

		// Until the new list is here, the old one is better than nothing.
		Update(report.IsReading ? report with { List = Report.List } : report);
	}

	/// <summary>The event devices.changed. It names the profile that was asked about.</summary>
	public void OnDevicesChanged(JsonElement message)
	{
		if (message.TryGetProperty("profile", out var profile) && profile.GetString() != _Work.ProfileId)
		{
			return;
		}

		_Events++;
		try
		{
			Update(DevicesReport.Read(message, Report.System));
		}
		catch (Exception exception) when (exception is ProfileException or JsonException)
		{
			Update(Report with { IsReading = false, Failure = (exception as ProfileException)?.Reason ?? exception.Message });
		}
	}

	private void Update(DevicesReport report)
	{
		Report = report with { Unreadable = Report.Unreadable };
		Changed?.Invoke();
	}

	/// <summary>Says which of the connected devices can't be read.</summary>
	public void SetUnreadable(IEnumerable<string> devices)
	{
		var unreadable = DevicesReport.NoneUnreadable.Union(devices);
		if (!unreadable.SetEquals(Report.Unreadable))
		{
			Report = Report with { Unreadable = unreadable };
			Changed?.Invoke();
		}
	}
}

public enum DevicesSection
{
	Inputs,
	OtherInputs,
	Outputs,
	OtherOutputs,
	System,
}

/// <summary>One line of the list. Which of the other properties are set depends on the section.</summary>
public sealed record DevicesRow(DevicesSection Section, string Key, string Name, string Note)
{
	public required string Status { get; init; }

	/// <summary>The CSS class of the status.</summary>
	public required string Tone { get; init; }

	public string? StatusTip { get; init; }

	/// <summary>The end of <see cref="Note"/> that says how much only the profile has, see <see cref="LibraryText.Count"/>. Empty if there is nothing.</summary>
	public string Own { get; init; } = string.Empty;

	public string Use { get; init; } = string.Empty;

	/// <summary>The id of a device in the profile, input or output.</summary>
	public string? Id { get; init; }

	public ConnectedDevice? Current { get; init; }
	public DeviceMatchKind? Match { get; init; }

	/// <summary>What it was found by, or what was looked for. See <see cref="ProfileEditor.FoundBy"/>.</summary>
	public string? FoundBy { get; init; }

	/// <summary>A device that isn't in the profile: its id in the library, from where it can be added.</summary>
	public string? Library { get; init; }

	/// <summary>A device that isn't in the profile, because that ignores it: the id of the entry that says so.</summary>
	public string? Ignored { get; init; }

	/// <summary>The profile has the device from the library, and that doesn't have it. There is nothing but the id and what the profile has itself.</summary>
	public bool IsLost { get; init; }

	public uint Slot { get; init; }

	/// <summary>The controls that the profile uses or names and the device doesn't have.</summary>
	public ImmutableArray<ControlLine> Lacks { get; init; } = [];

	/// <summary>The device's controls, for their names.</summary>
	public ImmutableArray<ControlLine> Controls { get; init; } = [];
}

/// <summary>The lines of the Devices tab, for one state of the profile and one list of the app.</summary>
public sealed class DevicesModel
{
	public const string MouseKey = "mouse";
	public const string KeyboardKey = "keyboard";

	private readonly ProfileDocument _Document;
	private readonly DevicesReport _Report;

	public DevicesModel(Workspace work, DevicesReport report, bool showsVirtual = false)
	{
		ShowsVirtual = showsVirtual;
		_Document = work.Document;
		_Report = report;
		Devices = _Document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;
		Outputs = _Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty;

		var inputs = ControlsModel.Inputs(work).ToDictionary(static group => group.Id, static group => group.Lines);
		var outputs = ControlsModel.Outputs(work).ToDictionary(static group => group.Id, static group => group.Lines);
		var followed = _Document.Followed;
		Matches = Match(_Document, report.List);
		Rows =
		[
			..Matches.Where(static match => match.Alias is not null).Select(match => Input(match, Lines(inputs, match.Alias!))),
			..followed is { Library: { } library } ? DeviceLibrary.Missing(library, followed.Own).Select(static device => LostInput(device.Key, device.Value)) : [],
			..Matches.Where(match => match is { Alias: null, Current: { } device } && (!device.VirtualOutput || ShowsVirtual && !IsOwn(device))).Select(OtherInput),
			..Outputs.Select(output => Output(output.Key, output.Value, Lines(outputs, output.Key))),
			..FreeSlots().Select(OtherOutput),
			Synthesized(MouseKey, "Mouse"),
			Synthesized(KeyboardKey, "Keyboard"),
		];

		DevicesRow Synthesized(string key, string name) => SystemRow(key, name, Used(inputs[key]), Used(outputs[key]));
	}

	private static readonly ImmutableSortedDictionary<string, DeviceDto> NoDevices = ImmutableSortedDictionary<string, DeviceDto>.Empty;

	public ImmutableSortedDictionary<string, DeviceDto> Devices { get; }
	public ImmutableSortedDictionary<string, OutputDto> Outputs { get; }
	public ImmutableArray<DeviceMatch> Matches { get; }

	/// <summary>See <see cref="DevicesView.ShowsVirtual"/>.</summary>
	public bool ShowsVirtual { get; }

	/// <summary>The connected virtual sticks that the profile doesn't have as inputs, each with whether it can be one that the profile sends to itself.</summary>
	public IEnumerable<bool> Virtual => Matches.Where(static match => match is { Alias: null, Current.VirtualOutput: true }).Select(match => IsOwn(match.Current!));

	/// <summary>Whether the profile sends to it, or may do so as far as the system tells. Such a stick is never offered as an input.</summary>
	private bool IsOwn(ConnectedDevice device) => VirtualOutputProducts.CanMirror(device.ProductGuid ?? VirtualOutputProducts.VJoyProductGuid, Outputs.Values.Select(static output => output.DeviceId));
	public ImmutableArray<DevicesRow> Rows { get; }

	/// <summary>The devices are in a file for several profiles. What is changed here changes that file.</summary>
	public bool IsShared => _Document.DeviceFile is not null;

	/// <summary>Whether whatever the profile doesn't set itself for the device comes from the library.</summary>
	public bool Follows(string alias) => _Document.Followed is { } followed && DeviceLibrary.Follows(followed.Library, followed.Own, alias);

	/// <summary>That file is missing or can't be read, so there is nothing to change.</summary>
	public bool IsReadOnly => _Document is { DeviceFile: not null, Devices: null };

	public string System => _Report.System;

	public bool IsFor(ProfileDocument document, DevicesReport report) =>
		ReferenceEquals(document, _Document) && ReferenceEquals(report, _Report);

	public static string SlotKey(uint slot) => $"slot/{slot}";

	public static string SystemName(string system) => system == DeviceMatching.Linux ? "Linux" : "Windows";
	public static string OtherSystem(string system) => system == DeviceMatching.Linux ? DeviceMatching.Windows : DeviceMatching.Linux;

	// A line doesn't end within "Slider 2".
	/// <param name="names">See <see cref="ConnectedDevice.AxisNames"/>.</param>
	public static string AxisNames(ImmutableArray<Axis> axes, ImmutableSortedDictionary<string, string>? names = null) => axes.IsDefaultOrEmpty ? "None"
		: string.Join(", ", axes.Select(axis => (names?.GetValueOrDefault(DevicesEdits.AxisKey(axis)) ?? RouteText.AxisName(axis)).Replace(' ', '\u00a0')));

	public string SlotName(uint slot) => SlotName(System, slot);

	public static string SlotName(string system, uint slot) =>
		system == DeviceMatching.Linux ? $"SharpSticks Virtual Joystick {slot}" : $"vJoy device {slot}";

	/// <summary>"3344 : 40CC", or null for an id that isn't made of these two.</summary>
	public static string? VendorProduct(Guid? product) =>
		product is { } guid && ProductGuidEncoder.TryDecode(guid, out var vendor, out var number) ? $"{vendor:X4} : {number:X4}" : null;

	public OutputSlot? Slot(uint number) => (_Report.List?.Outputs).OrEmpty().FirstOrDefault(slot => slot.DeviceId == number);

	/// <summary>
	/// The devices a route can be sent to. What isn't known can still be chosen by its number: on
	/// Linux a device appears when a profile uses it, and without the app nobody can tell.
	/// </summary>
	public IEnumerable<uint> SlotNumbers(int count)
	{
		var known = (_Report.List?.Outputs).OrEmpty().Select(static slot => slot.DeviceId);
		var open = _Report.List is null || System == DeviceMatching.Linux;
		return known.Union(Outputs.Values.Select(static output => output.DeviceId))
			.Union(open ? Enumerable.Range(1, count).Select(static number => (uint)number) : [])
			.Order();
	}

	/// <summary>Whether anything but the device itself refers to the id: routes, modes, curves.</summary>
	public bool IsReferred(string id) =>
		// The ids are in many places, also in the values of custom modifiers. The text has them all.
		ProfileJson.Write(_Document with { Devices = null, Outputs = null, Ui = null })
			.Contains($"\"{id}\"", StringComparison.OrdinalIgnoreCase);

	public DeviceIdentityDto? Identity(string alias, string system) => Devices.GetValueOrDefault(alias)?.Identities?.GetValueOrDefault(system);

	private IEnumerable<uint> FreeSlots()
	{
		var used = Outputs.Values.Select(static output => output.DeviceId).ToHashSet();
		var known = (_Report.List?.Outputs).OrEmpty().Select(static slot => slot.DeviceId).Where(slot => !used.Contains(slot)).ToArray();
		return known.Length == 0 && (_Report.List is null || System == DeviceMatching.Linux)
			? SlotNumbers(16).Where(slot => !used.Contains(slot)).Take(1)
			: known;
	}

	private static ImmutableArray<ControlLine> Lines(Dictionary<string, ImmutableArray<ControlLine>> groups, string id) =>
		groups.GetValueOrDefault(ControlsModel.DeviceGroup(id), []);

	private static int Used(ImmutableArray<ControlLine> lines) => lines.Count(static line => line.InProfile);

	private (string Status, string Tone, string? Tip) NotKnown() => _Report.IsReading
		? ("Looking…", "d", null)
		: ("Not checked", "d", "Whether it is connected is not known here.");

	private DevicesRow Input(DeviceMatch match, ImmutableArray<ControlLine> lines)
	{
		var alias = match.Alias!;
		var identity = Identity(alias, System);
		var foundBy = FoundBy.Text(match, identity, SystemName(OtherSystem(System)), isStoredAnew: !IsShared);
		var (status, tone, tip) = match switch
		{
			{ Match: null } => NotKnown(),
			{ Ambiguous: true } => ("Two match", "bad", $"{foundBy} Choose the right one."),
			{ Current: not null } when _Report.Unreadable.Contains(alias) => (DeviceWaits.CantBeRead, "bad", $"Another program may be holding it. Found by: {foundBy}"),
			{ Current: not null } => ("Connected", "live", $"Found by: {foundBy}"),
			_ when identity is null => ("No device", "bad", $"No device was chosen on {SystemName(System)} yet. {foundBy}".TrimEnd()),
			_ => ("Not found", "bad", foundBy),
		};
		var lacks = Lacking(lines, match.Current?.Axes ?? identity?.Axes, match.Current?.ButtonCount ?? identity?.ButtonCount,
			match.Current?.HatCount ?? identity?.HatCount);
		var product = match.Current?.ProductName ?? identity?.ProductName ?? $"Nothing assigned on {SystemName(System)}";
		var own = LibraryEdits.Differences(_Document, alias).Length is > 0 and var count ? LibraryText.Count(count) : string.Empty;
		return new(DevicesSection.Inputs, PlaceText.DeviceKey(alias), Devices[alias].Name ?? "Not named", own.Length == 0 ? product : $"{product}, {own}")
		{
			Id = alias,
			Own = own,
			Status = status,
			Tone = tone,
			StatusTip = tip,
			Current = match.Current,
			Match = match.Match,
			FoundBy = foundBy,
			Controls = lines,
			Lacks = lacks,
			Use = lacks.Length > 0 ? $"{Count(lacks.Length, "input")} missing" : $"{Count(Used(lines), "input")} used",
		};
	}

	/// <summary>The devices of a profile, and the connected ones that it doesn't have, with what the library and the profile say of those.</summary>
	/// <param name="list">What is connected. Null if nobody knows.</param>
	public static ImmutableArray<DeviceMatch> Match(ProfileDocument document, DeviceList? list)
	{
		var (devices, followed) = (document.Devices ?? NoDevices, document.Followed);
		return DeviceMatch.Tell(DeviceMatch.Find(devices, list), new()
		{
			Document = document,
			Devices = devices,
			Ignored = followed is null ? NoDevices : DeviceLibrary.Ignored(followed.Library, followed.Own),
			Offered = followed is { Library: { } library } ? DeviceLibrary.Offered(library, followed.Own) : NoDevices,
		}, list);
	}

	/// <summary>One that the library has goes by its name there.</summary>
	private DevicesRow OtherInput(DeviceMatch match)
	{
		var device = match.Current!;
		var known = match.Library ?? (match.Ignored is { } ignored && _Document.Followed?.Library?.ContainsKey(ignored) == true ? ignored : null);
		return new(DevicesSection.OtherInputs, DevicesChoices.HardwareKey(device), (known is null ? null : match.Name) ?? device.ProductName,
			known is null ? device.VirtualOutput ? $"Virtual stick, {VendorProduct(device.ProductGuid)}" : VendorProduct(device.ProductGuid) ?? string.Empty : $"{device.ProductName}, in the library")
		{
			Status = match.Ignored is null ? "Connected" : "Ignored",
			Tone = match.Ignored is null ? "live" : "d",
			StatusTip = match.Ignored is null ? null : "This profile never listens to it and never offers it.",
			Current = device,
			Library = known,
			Ignored = match.Ignored,
		};
	}

	/// <summary>In the profile, but not in the library that it comes from.</summary>
	private static DevicesRow LostInput(string alias, DeviceDto entry) =>
		new(DevicesSection.Inputs, PlaceText.DeviceKey(alias), entry.Name ?? alias, "Not in the library")
		{
			Id = alias,
			IsLost = true,
			Status = "No device",
			Tone = "bad",
			StatusTip = LibraryText.AssignLost,
		};

	private DevicesRow Output(string id, OutputDto output, ImmutableArray<ControlLine> lines)
	{
		var slot = Slot(output.DeviceId);
		var (status, tone, tip) = (_Report.List, slot?.Status) switch
		{
			(null, _) => NotKnown(),
			(_, OutputSlotStatus.Busy) => ("Busy", "bad", "Another program uses it, or a profile in another copy of SharpSticks."),
			(_, OutputSlotStatus.Own) => ("Ready", "live", "The running profile uses it."),
			(_, OutputSlotStatus.Free) => ("Ready", "live", null),
			(_, null) when System == DeviceMatching.Linux => ("Ready", "live", "It is created when the profile starts."),
			(_, null) => ("Not set up", "bad", "vJoy has no device with this number. Add it in “Configure vJoy”, or choose another one."),
			_ => ("Not checked", "d", "It is set up. Whether another program uses it is not known."),
		};
		var lacks = Lacking(lines, slot?.Axes, slot?.ButtonCount, slot?.HatCount);
		return new(DevicesSection.Outputs, PlaceText.OutputKey(id), output.ShownName, SlotName(output.DeviceId))
		{
			Id = id,
			Slot = output.DeviceId,
			Status = status,
			Tone = tone,
			StatusTip = tip,
			Controls = lines,
			Lacks = lacks,
			Use = lacks.Length > 0 ? $"{Count(lacks.Length, "output")} missing" : $"{Count(Used(lines), "output")} used",
		};
	}

	private DevicesRow OtherOutput(uint number)
	{
		var slot = Slot(number);
		var (status, tone, tip) = (_Report.List, slot?.Status) switch
		{
			(null, _) => NotKnown(),
			(_, OutputSlotStatus.Busy) => ("Busy", "bad", "Another program uses it."),
			(_, OutputSlotStatus.Own) => ("In use", "live", "The profile that is running uses it."),
			(_, OutputSlotStatus.Free) => ("Free", "d", null),
			(_, null) => ("Available", "d", null),
			_ => ("Not checked", "d", "It is set up. Whether another program uses it is not known."),
		};
		var note = slot is not null
			? $"{Count(slot.ButtonCount ?? 0, "button")}, {Count(slot.Axes.OrEmpty().Length, "axis", "axes")}{(slot.HatCount is > 0 and var hats ? $", {Count(hats, "hat")}" : null)}"
			: System == DeviceMatching.Linux ? "Created when a profile uses it" : "Its axes and buttons are not known here";
		return new(DevicesSection.OtherOutputs, SlotKey(number), SlotName(number), note)
		{
			Slot = number,
			Status = status,
			Tone = tone,
			StatusTip = tip,
		};
	}

	private static DevicesRow SystemRow(string key, string name, int inputs, int outputs) =>
		new(DevicesSection.System, key, name, "Input and output")
		{
			Status = "Ready",
			Tone = "live",
			Use = (inputs, outputs) switch
			{
				(0, 0) => "not used",
				(_, 0) => $"{Count(inputs, "input")} used",
				(0, _) => $"{Count(outputs, "output")} used",
				_ => $"{inputs} in, {outputs} out used",
			},
		};

	/// <param name="lines">The controls of the device.</param>
	/// <param name="axes">The axes it has. Null if nobody knows.</param>
	/// <param name="buttons">How many buttons it has. Null if nobody knows.</param>
	/// <param name="hats">How many hats it has. Null if nobody knows, as for a device that was assigned before hats were read.</param>
	private static ImmutableArray<ControlLine> Lacking(ImmutableArray<ControlLine> lines, ImmutableArray<Axis>? axes, int? buttons, int? hats)
	{
		var has = axes?.Select(RouteText.AxisName).ToHashSet();
		return
		[
			..lines.Where(line => (line.InProfile || line.End.IsNamed)
			                      && (line.Control is HatSourceDto hat ? hat.Hat > hats
				                      : line.Control is OutputHatTargetDto pushed ? pushed.Hat > hats
				                      : Button(line) is { } button ? button > buttons
				                      : has?.Contains(line.Origin) == false)),
		];

		static int? Button(ControlLine line) =>
			line.Origin.StartsWith("Button ", StringComparison.Ordinal) && int.TryParse(line.Origin.AsSpan(7), out var number) ? number : null;
	}

	private static string Count(int count, string one, string? many = null) => count == 1 ? $"1 {one}" : $"{count} {many ?? one + "s"}";
}
