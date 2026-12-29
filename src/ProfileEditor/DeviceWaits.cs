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

/// <summary>A device that a route waits for.</summary>
/// <param name="Alias">The device in the profile.</param>
/// <param name="Name">The user's name for it.</param>
/// <param name="State"><see cref="DeviceState.Missing"/> or <see cref="DeviceState.Unclear"/>.</param>
/// <param name="IsLever">It is not the route's input but the lever of its blended curve.</param>
public sealed record DeviceWait(string Alias, string Name, DeviceState State, bool IsLever)
{
	public const string ShowTip = "Go to the device to see its details or assign another one.";

	public string Text =>
		$"{Name} {(State == DeviceState.Unclear ? "matches two devices." : "is not connected.")}{(IsLever ? " Until it is back, this route uses its normal curve." : null)}";
}

/// <summary>Which routes wait for a device, and what to say when one is lost or back.</summary>
public static class DeviceWaits
{
	public static string NameOf(Workspace work, string alias) =>
		DevicesView.Of(work).Devices.TryGetValue(alias, out var device) && device.Name is { Length: > 0 } name ? name : alias;

	/// <summary>The device that the route can't read now: that of its input first, then the lever of its blended curve.</summary>
	public static DeviceWait? Of(Workspace work, RouteLine line)
	{
		var view = DevicesView.Of(work);
		if (view.Report.List is null)
		{
			return null;
		}

		foreach (var (alias, isLever) in Sources(line).Select(static alias => (alias, false)).Concat(Levers(line.Route).Select(static alias => (alias, true))))
		{
			if (view.StateOf(alias) is var state and (DeviceState.Missing or DeviceState.Unclear))
			{
				return new(alias, NameOf(work, alias), state, isLever);
			}
		}

		return null;
	}

	/// <summary>How many routes of the shown mode read the device and are not overridden away.</summary>
	public static int Routes(Workspace work, string alias) =>
		ModeRoutes.For(work).Count(row => row.Block is null && Sources(row.Line).Contains(alias, ProfileIds.Comparer));

	private static IEnumerable<string> Sources(RouteLine line) => line.Input.Links.Select(static end => AliasOf(end.Control)).OfType<string>();

	private static string? AliasOf(object? control) => control switch
	{
		DeviceAxisSourceDto axis => axis.Device,
		DeviceButtonSourceDto button => button.Device,
		HatSourceDto hat => hat.Device,
		_ => null,
	};

	private static IEnumerable<string> Levers(RouteDto route) =>
		(route is FineAxisRouteDto fine ? fine.Modifier : RouteModifier.Get(route)) is BlendedCurveDto blend
			? blend.Factors.OrEmpty().OfType<AxisValueDto>().Select(static factor => AliasOf(factor.Source)).OfType<string>()
			: [];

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
			DeviceState.Connected => "Connected",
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
				notices.Show(NoticeKind.Bad, Lost(work, alias), About(alias), Show(alias));
				break;
			case "device.reconnected" when Alias(message) is { } alias:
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
					notices.Show(NoticeKind.Ask, $"Two identical devices could be {DeviceWaits.NameOf(work, alias)}. Its routes wait until you choose.", About(alias),
						new NoticeAction("Choose", ChooseTip, () => choose(alias)) { Name = $"Choose the device for {DeviceWaits.NameOf(work, alias)}…", Closes = true });
				}

				break;
		}
	}

	/// <summary>The user has said which device it is, and it was missing or unclear before.</summary>
	public void Assigned(Workspace work, string alias, string hardware) =>
		notices.Show(NoticeKind.Done, $"{DeviceWaits.NameOf(work, alias)} is {hardware} now. Its routes work again.", About(alias));

	public static string Lost(Workspace work, string alias)
	{
		var routes = DeviceWaits.Routes(work, alias);
		return $"{DeviceWaits.NameOf(work, alias)} disconnected. "
			+ (routes == 0 ? "No active route uses it. "
				: $"{routes} {(routes == 1 ? "route uses" : "routes use")} it. Its buttons are released and its axes are in neutral. ")
			+ "The other devices keep working.";
	}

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
