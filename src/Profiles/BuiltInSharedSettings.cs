using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>
/// The shared settings that the library has itself, as descriptions of the same kind that an extension has. As with <see cref="BuiltInSources"/>,
/// every program knows them, and nobody else can use their names.
/// </summary>
public static class BuiltInSharedSettings
{
	/// <summary>The margin of an axis, in <see cref="SharedSettingTypes.Zones"/>. A record without one doesn't have the usual value of a profile, but none.</summary>
	public const string Margin = "margin";

	private static readonly TapTimes _Taps = new();
	private static readonly ZoneSettings _Zones = new();
	private static readonly MacroTimes _Macros = new();

	private static readonly CustomKind _TapKind = Kind<TapTimes>(SharedSettingTypes.Taps, "Taps", "How long a tap, a longer press and the pause between two presses are.",
		[
			Time("longestMs", "Longest tap", _Taps.LongestMs, "A press that is let go within this time is a tap."),
			Time("heldMs", "Held longer after", _Taps.HeldMs, "A press that lasts this long counts as held longer."),
			Time("secondPressMs", "Time for the second press", _Taps.SecondPressMs, "A second press within this time after the first one makes it pressed twice."),
			Time("pulseMs", "Pulse", _Taps.PulseMs, "How long a tap is sent. It is over when it is known, so it can't be sent for as long as it was."),
		],
		static values => new()
		{
			LongestMs = Number(values, "longestMs", _Taps.LongestMs), HeldMs = Number(values, "heldMs", _Taps.HeldMs),
			SecondPressMs = Number(values, "secondPressMs", _Taps.SecondPressMs), PulseMs = Number(values, "pulseMs", _Taps.PulseMs),
		},
		static (times, values) =>
		{
			values.Set("longestMs", values.Number(times.LongestMs));
			values.Set("heldMs", values.Number(times.HeldMs));
			values.Set("secondPressMs", values.Number(times.SecondPressMs));
			values.Set("pulseMs", values.Number(times.PulseMs));
		});

	private static readonly CustomKind _ZoneKind = Kind<ZoneSettings>(SharedSettingTypes.Zones, "Zones", "What all zones of axes and values have in common.",
		[
			Share(Margin, "Margin of an axis", ZoneSettings.UsualShare, "How far outside of its zone an axis has to be before the zone lets go, so that it doesn't flicker at an edge. A part of the whole travel."),
			Share("valueMargin", "Margin of a value", _Zones.ValueMargin, "The same for a value, as a share of the number at the edge. Whole numbers need none."),
			Time("pulseMs", "Pulse", _Zones.PulseMs, "How long a zone presses if it only presses once when the axis comes in."),
		],
		static values => new()
		{
			Margin = values.TryGet(Margin, out var margin) ? margin.Number() : null, ValueMargin = Number(values, "valueMargin", _Zones.ValueMargin), PulseMs = Number(values, "pulseMs", _Zones.PulseMs),
		},
		static (zones, values) =>
		{
			if (zones.Margin is { } margin)
			{
				values.Set(Margin, values.Number(margin));
			}

			values.Set("valueMargin", values.Number(zones.ValueMargin));
			values.Set("pulseMs", values.Number(zones.PulseMs));
		});

	private static readonly CustomKind _MacroKind = Kind<MacroTimes>(SharedSettingTypes.Macros, "Macros", "The times that all macros have in common.",
		[
			Time("pauseMs", "Pause between repeats", _Macros.PauseMs, "How long a macro that repeats waits before it starts again."),
			Time("heldMs", "Hold a key for", _Macros.HeldMs, "How long a step that presses and lets go holds a key or a button."),
		],
		static values => new() { PauseMs = Number(values, "pauseMs", _Macros.PauseMs), HeldMs = Number(values, "heldMs", _Macros.HeldMs) },
		static (times, values) =>
		{
			values.Set("pauseMs", values.Number(times.PauseMs));
			values.Set("heldMs", values.Number(times.HeldMs));
		});

	public static ImmutableArray<CustomKind> All { get; } = [_TapKind, _ZoneKind, _MacroKind];

	/// <returns>Null if it is not one of them.</returns>
	public static CustomKind? Find(string type, string? package = null) => package is not null ? null : All.FirstOrDefault(kind => kind.Schema.Type == type);

	/// <summary>Whether a record in C# has the usual value of a setting when nobody sets it. Otherwise it tells the two apart by itself.</summary>
	internal static bool IsUsualInCode(CustomSchema schema, CustomSettingSchema setting) => setting.Name != Margin || !ReferenceEquals(schema, _ZoneKind.Schema);

	internal static CustomKind? Find(Type type) => All.FirstOrDefault(kind => kind.RuntimeType == type);

	private static double Number(CustomReader values, string name, double usual) => values.TryGet(name, out var value) ? value.Number() : usual;

	private static CustomSettingSchema Time(string name, string label, double usual, string description) =>
		new() { Name = name, Value = CustomValueKinds.Duration, Label = label, Description = description, DefaultJson = Json(usual), Min = 0, Holds = CustomHeldValues.Number };

	private static CustomSettingSchema Share(string name, string label, double usual, string description) =>
		new() { Name = name, Value = CustomValueKinds.Ratio, Label = label, Description = description, DefaultJson = Json(usual), Min = 0, Max = 1 };

	private static string Json(double number) => number.ToString(CultureInfo.InvariantCulture);

	private static CustomKind<T> Kind<T>(string type, string label, string description, ImmutableArray<CustomSettingSchema> settings, Func<CustomReader, T> create, Action<T, CustomWriter> write)
		where T : SharedSettings<T>, new() => new()
	{
		Schema = new() { Type = type, Category = CustomCategories.SharedSettings, Label = label, Description = description, Code = typeof(T).FullName, Properties = settings },
		Create = create, Write = write,
	};
}
