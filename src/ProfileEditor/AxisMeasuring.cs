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
	public const string InstructionForAll = "Move each axis all the way to both ends, then let go.";
	public const string WhyNotDone = "the axis hasn\u2019t moved far enough yet";
	public const string LibraryWhy = "the device library can\u2019t be read";
	public const string AskTip = "An axis that doesn\u2019t get all the way usually still covers most of it. If you haven\u2019t moved it to both ends, measure it again.";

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

	/// <summary>How much of the whole travel an axis has covered, in whole percent.</summary>
	public static int Covered(AxisEndsDto ends) => (int)Math.Floor((ends.Max - ends.Min) * 50.0 + 1e-6);

	/// <summary>Somebody may have let go too early, so the page asks before it takes them.</summary>
	public static bool IsShort(AxisEndsDto ends) => Covered(ends) < 50;

	/// <summary>"It moved over only 17 % of its travel. Use that?"</summary>
	/// <param name="what">What moved.</param>
	public static string Ask(AxisEndsDto ends, string what = "It") => $"{what} moved over only {Covered(ends).ToString(CultureInfo.InvariantCulture)} % of its travel. Use that?";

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
