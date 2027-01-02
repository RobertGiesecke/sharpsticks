using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

// An axis that stays where it is, such as a throttle from a small stick.
public static partial class BuiltInSources
{
	/// <summary>
	/// An axis from -1 to 1 that another axis or two buttons move, and that stays where it is then. A profile with one has
	/// <see cref="ProfileDocument.GapsFormatVersion"/>.
	/// </summary>
	public const string MovedAxis = "movedAxis";

	public static partial class Settings
	{
		// Of a MovedAxis, beside Axis, Min and Max.

		/// <summary>A <see cref="ButtonSourceDto"/> that moves it up. Either this and <see cref="Less"/>, or <see cref="Axis"/>, whose deflection is the speed.</summary>
		public const string More = "more";

		/// <inheritdoc cref="More"/>
		public const string Less = "less";

		/// <summary>A <see cref="ButtonSourceDto"/> that puts it back to <see cref="Start"/>.</summary>
		public const string Reset = "reset";

		/// <summary>Where it is when the profile starts. Without it in the center, or at the end that is nearest to that.</summary>
		public const string Start = "start";

		/// <summary>How far it goes in a second at most, where 2 is the whole travel. Not set: 1.</summary>
		public const string PerSecond = "perSecond";

		/// <summary>Of an <see cref="AxisZone"/>: <see cref="Below"/> or <see cref="Above"/> if it only counts when the axis comes in from there.</summary>
		public const string From = "from";

		/// <inheritdoc cref="From"/>
		public const string Below = "below";

		/// <inheritdoc cref="From"/>
		public const string Above = "above";
	}

	private static ImmutableArray<CustomSettingSchema> MovedAxisSettings() =>
	[
		new() { Name = Settings.Axis, Value = CustomValueKinds.AxisSource, Nullable = true, DefaultJson = "null" },
		new() { Name = Settings.More, Label = "Up", Value = CustomValueKinds.ButtonSource, Nullable = true, DefaultJson = "null" },
		new() { Name = Settings.Less, Label = "Down", Value = CustomValueKinds.ButtonSource, Nullable = true, DefaultJson = "null" },
		new() { Name = Settings.Reset, Label = "Back to the start", Value = CustomValueKinds.ButtonSource, Nullable = true, DefaultJson = "null" },
		new() { Name = Settings.Start, Value = CustomValueKinds.AxisPosition, Nullable = true, DefaultJson = "null", Min = -1, Max = 1 },
		new() { Name = Settings.Min, Value = CustomValueKinds.AxisPosition, DefaultJson = "-1", Min = -1, Max = 1 },
		new() { Name = Settings.Max, Value = CustomValueKinds.AxisPosition, DefaultJson = "1", Min = -1, Max = 1 },
		new() { Name = Settings.PerSecond, Value = CustomValueKinds.PerSecond, DefaultJson = "1", MinExclusive = 0 },
	];

	private static object ReadMovedAxis(CustomReader values)
	{
		var (min, max) = (Number(Settings.Min, -1.0), Number(Settings.Max, 1.0));
		return new InputAbstractions.MovedAxis
		{
			MovedBy = values.TryGet(Settings.Axis, out var axis) && !axis.IsNull ? axis.AxisSource<IAxisSource>() : null,
			More = Button(Settings.More), Less = Button(Settings.Less), BackToStart = Button(Settings.Reset),
			PerSecond = Number(Settings.PerSecond, 1.0), Start = Number(Settings.Start, UsualStart(min, max)), Lowest = min, Highest = max,
		};

		IButtonSource? Button(string name) => values.TryGet(name, out var button) && !button.IsNull ? button.ButtonSource<IButtonSource>() : null;
		double Number(string name, double usual) => values.TryGet(name, out var number) && !number.IsNull ? number.Number() : usual;
	}

	private static void WriteMovedAxis(object source, CustomWriter values)
	{
		var axis = (InputAbstractions.MovedAxis)source;
		if (axis.MovedBy is { } by)
		{
			values.Set(Settings.Axis, values.AxisSource(by));
		}

		foreach (var (name, button) in ((string, IButtonSource?)[])[(Settings.More, axis.More), (Settings.Less, axis.Less), (Settings.Reset, axis.BackToStart)])
		{
			if (button is not null)
			{
				values.Set(name, values.ButtonSource(button));
			}
		}

		foreach (var (name, number, usual) in ((string, double, double)[])
		         [(Settings.Start, axis.Start, UsualStart(axis.Lowest, axis.Highest)), (Settings.Min, axis.Lowest, -1.0), (Settings.Max, axis.Highest, 1.0), (Settings.PerSecond, axis.PerSecond, 1.0)])
		{
			if (number != usual)
			{
				values.Set(name, values.Number(number));
			}
		}
	}

	private static double UsualStart(double min, double max) => Math.Min(Math.Max(0.0, min), max);

	/// <summary>Where a <see cref="MovedAxis"/> starts, also if its <see cref="Settings.Start"/> isn't set.</summary>
	public static double StartOf(ComputedSourceDto axis) => NumberIn(axis.Settings[Settings.Start]) ?? UsualStart(NumberIn(axis.Settings[Settings.Min]) ?? -1.0, NumberIn(axis.Settings[Settings.Max]) ?? 1.0);

	/// <summary>The axis that moves a <see cref="MovedAxis"/>. Null if buttons do, or if it can't be read.</summary>
	public static AxisSourceDto? MovedBy(ComputedSourceDto axis) => Read(axis, Settings.Axis, ProfileJsonContext.Default.AxisSourceDto);

	/// <summary>The button of a <see cref="MovedAxis"/> that the setting names, see <see cref="Settings.More"/>. Null without one.</summary>
	public static ButtonSourceDto? ButtonOf(ComputedSourceDto axis, string setting) => Read(axis, setting, ProfileJsonContext.Default.ButtonSourceDto);

	/// <summary>Whether it is an axis that stays where it is.</summary>
	public static bool IsMoved(ComputedSourceDto? source) => source is { Type: MovedAxis, Package: null };

	/// <summary>From where the axis has to come into an <see cref="AxisZone"/>. Null for everywhere.</summary>
	public static ComesFrom? EntryOf(ComputedSourceDto zone) => TextIn(zone.Settings[Settings.From]) switch
	{
		Settings.Below => ComesFrom.Below,
		Settings.Above => ComesFrom.Above,
		_ => null,
	};

	private static string? TextIn(JsonNode? value) => value is JsonValue json && json.TryGetValue(out string? text) ? text : null;
}
