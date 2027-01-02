using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where an axis of a device really ends and rests, which the page has measured.</summary>
public static class AxisMeasuring
{
	public const string Label = "Measured ends";
	public const string Instruction = "Move it all the way to both ends, then let go.";

	public static readonly NumberField Lowest = new("Lowest position", null);
	public static readonly NumberField Highest = new("Highest position", null);
	public static readonly NumberField Rest = new(RestText.Label, null) { Empty = "not set" };

	/// <summary>"−0.93 to 0.97, rests at 0.02".</summary>
	public static string Of(AxisEndsDto? ends) =>
		ends is null ? "not measured" : $"{DetailsText.Short(ends.Min)} to {DetailsText.Short(ends.Max)}{(ends.Rest is { } rest ? $", rests at {DetailsText.Short(rest)}" : null)}";

	/// <summary>Of an axis that has moved this far and is here now. Null if that is no whole travel.</summary>
	public static AxisEndsDto? From((double Min, double Max)? travel, double? now)
	{
		if (travel is not var (min, max) || now is not { } rest)
		{
			return null;
		}

		var ends = new AxisEndsDto { Min = Math.Round(min, 3), Max = Math.Round(max, 3), Rest = Math.Round(Math.Clamp(rest, min, max), 3) };
		return ends.ToEnds().FindFault() is null ? ends : null;
	}

	/// <summary>As the profile has it. Null if the axis wasn't measured.</summary>
	public static AxisEndsDto? Of(DeviceDto? device, Axis axis) => device?.Axes?
		.FirstOrDefault(entry => entry.Value.Ends is not null && ControlNames.TryParseAxis(entry.Key, out var known) && known == axis).Value?.Ends;

	/// <summary>Null takes them back, so that the axis counts as one that gets all the way.</summary>
	public static ProfileDocument Set(ProfileDocument document, string alias, Axis axis, AxisEndsDto? ends) => DevicesEdits.ChangeAxis(document, alias, axis, entry => entry with { Ends = ends });

	/// <summary>The axes of these devices with ends that can be used, by the key of their values.</summary>
	internal static Dictionary<string, AxisEnds> All(ImmutableSortedDictionary<string, DeviceDto>? devices)
	{
		var all = new Dictionary<string, AxisEnds>();
		foreach (var (alias, device) in devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
		{
			foreach (var (name, entry) in device.Axes ?? ImmutableSortedDictionary<string, DeviceAxisDto>.Empty)
			{
				if (entry.Ends?.ToEnds() is { } ends && ends.FindFault() is null && ControlNames.TryParseAxis(name, out var axis))
				{
					all[LiveControls.KeyOf(new DeviceAxisSourceDto { Device = alias, Axis = axis })] = ends;
				}
			}
		}

		return all;
	}

	/// <summary>Of the axis that a route reads. Null if that wasn't measured.</summary>
	internal static AxisEnds? OfRoute(ProfileDocument document, string id) =>
		document.Routes.OrEmpty().FirstOrDefault(route => route.Id == id) is { } read && RouteReading.InputAxis(read) is DeviceAxisSourceDto axis
		&& Of(document.Devices?.GetValueOrDefault(axis.Device), axis.Axis)?.ToEnds() is { } ends && ends.FindFault() is null ? ends : null;

	/// <summary>The line of an axis that measures it, by its id on the page.</summary>
	public static string IdOf(string device, string axis) => $"measure-{device}-{axis}".ToLowerInvariant();

	/// <summary>Two digits, because the last ones of a stick never stand still.</summary>
	internal static string Live(double value)
	{
		var text = Math.Abs(value).ToString("0.00", CultureInfo.InvariantCulture);
		return value < 0.0 && text != "0.00" ? "−" + text : text;
	}
}
