using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the app knows about a device of the profile right now.</summary>
public enum DeviceState
{
	/// <summary>Nobody has looked, or the app doesn't look.</summary>
	Unknown,
	Connected,

	/// <summary>Not connected, or never assigned on this system.</summary>
	Missing,

	/// <summary>More than one connected device could be it.</summary>
	Unclear,
}

/// <summary>A device that a route waits for, or that lacks what the route reads.</summary>
/// <param name="Alias">The device in the profile.</param>
/// <param name="Name">The user's name for it.</param>
/// <param name="State"><see cref="DeviceState.Missing"/> or <see cref="DeviceState.Unclear"/>. <see cref="DeviceState.Connected"/> with <see cref="Lacks"/>.</param>
/// <param name="IsLever">It is not the route's input but the lever of its blended curve.</param>
public sealed record DeviceWait(string Alias, string Name, DeviceState State, bool IsLever)
{
	public const string ShowTip = "Go to the device to see its details or assign another one.";

	/// <summary>The input that the device doesn't have, such as "Button 18", after another device was assigned.</summary>
	public string? Lacks { get; init; }

	/// <summary>What a row says about it.</summary>
	public string Note => Lacks is null ? "no device" : "no input";

	// Not "its normal curve": where the lever rests decides which curve that is, see BlendLever.AtRest.
	public string Text => (Lacks, State, IsLever) switch
	{
		({ } lacks, _, false) => $"{Name} has no {lacks}.",
		({ } lacks, _, true) => $"{Name} has no {lacks}. It is the lever, so this route works as if the lever were let go.",
		(_, DeviceState.Unclear, false) => $"{Name} matches two devices.",
		(_, DeviceState.Unclear, true) => $"{Name} matches two devices. It has the lever, so until you choose one this route works as if the lever were let go.",
		(_, _, false) => $"{Name} is not connected.",
		(_, _, true) => $"{Name} is not connected. It has the lever, so until it is back this route works as if the lever were let go.",
	};
}

/// <summary>Which routes wait for a device, and what to say when one is lost or back.</summary>
public static class DeviceWaits
{
	public static string NameOf(Workspace work, string alias) =>
		DevicesView.Of(work).Devices.TryGetValue(alias, out var device) && device.Name is { Length: > 0 } name ? name : alias;

	/// <summary>
	/// The device that the route can't read now: that of its input first, then the lever of its blended curve. If all of
	/// them are connected, the one that lacks what the route reads.
	/// </summary>
	public static DeviceWait? Of(Workspace work, RouteLine line) => First(work, [..Inputs(line), ..Levers(line.Route)]);

	/// <summary>As <see cref="Of(Workspace, RouteLine)"/>, without the lever: the route works without that one.</summary>
	public static DeviceWait? OfInput(Workspace work, RouteLine line) => First(work, [..Inputs(line)]);

	/// <summary>The same for the lever alone.</summary>
	public static DeviceWait? OfLever(Workspace work, RouteLine line) => First(work, [..Levers(line.Route)]);

	/// <summary>Whether an input can't be read now, because its device is gone or lacks it.</summary>
	public static bool IsGone(Workspace work, object control) => First(work, [(control, false)]) is not null;

	/// <summary>
	/// The device that a state waits for, also through other states. Until it is back, the state is off, but a button that
	/// is switched on and off keeps its value, see <see cref="States.DeviceOf"/>.
	/// </summary>
	public static DeviceWait? OfState(Workspace work, string id) => First(work, [(new ComputedButtonSourceDto { Source = id }, false)]);

	private static DeviceWait? First(Workspace work, ReadOnlySpan<(object? Control, bool IsLever)> reads)
	{
		var view = DevicesView.Of(work);
		if (view.Report.List is null)
		{
			return null;
		}

		foreach (var (control, isLever) in reads)
		{
			if (States.AliasOf(Read(work.Document, control)) is { } alias && view.StateOf(alias) is var state and (DeviceState.Missing or DeviceState.Unclear))
			{
				return new(alias, NameOf(work, alias), state, isLever);
			}
		}

		foreach (var (control, isLever) in reads)
		{
			var read = Read(work.Document, control);
			if (States.AliasOf(read) is { } alias && view.Lacking(alias, read) is { } lacks)
			{
				return new(alias, NameOf(work, alias), DeviceState.Connected, isLever) { Lacks = lacks };
			}
		}

		return null;
	}

	/// <summary>How many routes of the shown mode read the device and are not overridden away.</summary>
	public static int Routes(Workspace work, string alias) => Routes(work, [alias]);

	/// <summary>How many routes of the shown mode read any of the devices and are not overridden away.</summary>
	public static int Routes(Workspace work, IReadOnlyCollection<string> aliases) =>
		ModeRoutes.For(work).Count(row => row.Block is null && Inputs(row.Line).Any(read => States.AliasOf(Read(work.Document, read.Control)) is { } alias && aliases.Contains(alias, ProfileIds.Comparer)));

	private static IEnumerable<(object? Control, bool IsLever)> Inputs(RouteLine line) => line.Input.Links.Select(static end => ((object?)end.Control, false));

	private static object? Read(ProfileDocument document, object? control) =>
		PressWays.Control(control) is var read && read is ComputedButtonSourceDto computed ? States.ControlOf(document, computed.Source, withToggles: true) : read;

	private static IEnumerable<(object? Control, bool IsLever)> Levers(RouteDto route) => ModifierSlots.Of(route).SelectMany(static place => Levers(place.Modifier));

	private static IEnumerable<(object? Control, bool IsLever)> Levers(ModifierDto? modifier) => modifier switch
	{
		BlendedCurveDto blend => blend.Factors.OrEmpty().OfType<AxisValueDto>().Select(static factor => ((object?)factor.Source, true)),
		ModifierChainDto chain => chain.Steps.OrEmpty().SelectMany(Levers),
		_ => [],
	};

	/// <summary>The status of a device that is connected, but whose values nobody gets.</summary>
	public const string CantBeRead = "Can’t be read";

	/// <summary>The status of a device for the hint of its button: "Not found, last seen 2026-12-28 14:02: VKB Gladiator".</summary>
	public static string? Hint(Workspace work, string alias, DeviceDto device)
	{
		if (DevicesView.Find(work) is not { } view)
		{
			return null;
		}

		var state = view.StateOf(alias);
		var system = view.Report.System;
		var stored = device.Identities?.GetValueOrDefault(system);
		if (state == DeviceState.Unknown)
		{
			return null;
		}

		if (stored is null && state == DeviceState.Missing)
		{
			return $"No device assigned on {DevicesModel.SystemName(system)}";
		}

		var hardware = view.Current(alias)?.ProductName ?? stored?.ProductName;
		var status = state switch
		{
			DeviceState.Connected => view.Report.Unreadable.Contains(alias) ? CantBeRead : "Connected",
			DeviceState.Unclear => "Two match",
			_ => stored?.LastSeen is { } seen ? $"Not found, last seen {seen.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}" : "Not found",
		};
		return hardware is null ? status : $"{status}: {hardware}";
	}
}

/// <summary>Turns what the app says about lost and returning devices into notices (library design, section 6b).</summary>
/// <param name="notices">Where they are shown.</param>
/// <param name="show">Goes to a device of the profile.</param>
/// <param name="choose">Goes to a device and asks which connected one it is.</param>
public sealed class DeviceNotices(Notices notices, Action<string> show, Action<string> choose)
{
	public const string ChooseTip = "Move the right one, or pick it from the list.";

	/// <summary>The key of the notices about a device: a newer one takes the place of the one before.</summary>
	public static string About(string alias) => $"device/{alias}";

	/// <summary>The key of the one notice about all devices that are disconnected.</summary>
	public const string LostAbout = "devices/lost";

	// The devices that the notice names, in the order they were lost. One notice says all of them: a notice for each
	// covered the details. A device joins it for as long as the notice is up, however long ago the first one was lost,
	// because what the user reads then is how things are now. Once it is closed, the next loss starts a new one.
	private readonly List<string> _Lost = [];
	private Notice? _LostNotice;
	private Workspace? _LostWork;

	/// <param name="work">The profile that is shown.</param>
	/// <param name="message"><c>device.disconnected</c>, <c>device.reconnected</c> or <c>device.needsChoice</c>.</param>
	public void On(Workspace work, JsonElement message)
	{
		if (message.TryGetProperty("profile", out var profile) && !ProfileIds.Comparer.Equals(profile.GetString(), work.ProfileId))
		{
			return;
		}

		switch (message.GetProperty("type").GetString())
		{
			case "device.disconnected" when Alias(message) is { } alias:
				notices.Dismiss(About(alias));
				SayLost(work, alias, isLost: true);
				break;
			case "device.reconnected" when Alias(message) is { } alias:
				SayLost(work, alias, isLost: false);
				// The profile that runs has bound what the user chose.
				if (message.TryGetProperty("match", out var match) && match.GetString() == "chosen" && DevicesView.Of(work).Current(alias) is { } chosen)
				{
					Assigned(work, alias, chosen.ProductName);
				}
				else
				{
					notices.Show(NoticeKind.Done, Back(work, alias), About(alias));
				}

				break;
			case "device.needsChoice" when message.TryGetProperty("aliases", out var aliases):
				foreach (var alias in aliases.EnumerateArray().Select(static alias => alias.GetString()!))
				{
					SayLost(work, alias, isLost: false);
					notices.Show(NoticeKind.Ask, $"Two identical devices could be {DeviceWaits.NameOf(work, alias)}. Its routes wait until you choose.", About(alias),
						new NoticeAction("Choose", ChooseTip, () => choose(alias)) { Name = $"Choose the device for {DeviceWaits.NameOf(work, alias)}…", Closes = true });
				}

				break;
		}
	}

	/// <summary>The user has said which device it is, and it was missing or unclear before.</summary>
	public void Assigned(Workspace work, string alias, string hardware) =>
		notices.Show(NoticeKind.Done, $"{DeviceWaits.NameOf(work, alias)} is {hardware} now. Its routes work again.", About(alias));

	/// <summary>Takes a device into the notice about the lost ones or out of it, and shows the notice as it is then.</summary>
	private void SayLost(Workspace work, string alias, bool isLost)
	{
		if (_LostNotice is null || !ReferenceEquals(_LostWork, work) || !notices.Items.Contains(_LostNotice))
		{
			// Closed, or about another profile: what it named is over.
			_Lost.Clear();
			_LostNotice = null;
		}

		_Lost.RemoveAll(other => ProfileIds.Comparer.Equals(other, alias));
		if (isLost)
		{
			_Lost.Add(alias);
		}
		else if (_LostNotice is null)
		{
			return;
		}

		_LostWork = work;
		if (_Lost.Count == 0)
		{
			notices.Dismiss(LostAbout);
			_LostNotice = null;
			return;
		}

		var first = _Lost[0];
		_LostNotice = notices.Show(NoticeKind.Bad, Lost(work, _Lost), LostAbout, LostText.Tip(_Lost.Count),
		[
			_Lost.Count == 1
				? Show(first)
				: new("Show devices", "Go to the devices to see their details or assign others.", () => show(first)) { Name = "Show the devices that were disconnected" },
		]);
	}

	public static string Lost(Workspace work, IReadOnlyList<string> aliases) =>
		LostText.Of([..aliases.Select(alias => DeviceWaits.NameOf(work, alias))], DeviceWaits.Routes(work, aliases));

	public static string Back(Workspace work, string alias) => $"{DeviceWaits.NameOf(work, alias)} reconnected. " + DeviceWaits.Routes(work, alias) switch
	{
		0 => "No active route uses it.",
		1 => "Its route works again.",
		var routes => $"Its {routes} routes work again.",
	};

	private NoticeAction Show(string alias) =>
		new("Show device", DeviceWait.ShowTip, () => show(alias)) { Name = "Show the device that was disconnected" };

	private static string? Alias(JsonElement message) => message.TryGetProperty("alias", out var alias) ? alias.GetString() : null;
}
