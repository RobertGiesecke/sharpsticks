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

		/// <summary>How far it goes in a second at most, where 2 is the whole travel.</summary>
		public const string PerSecond = "perSecond";
	}

	private static ImmutableArray<CustomSettingSchema> MovedAxisSettings() =>
	[
		new() { Name = Settings.Axis, Value = CustomValueKinds.AxisSource, Nullable = true, DefaultJson = "null" },
		new() { Name = Settings.More, Value = CustomValueKinds.ButtonSource, Nullable = true, DefaultJson = "null" },
		new() { Name = Settings.Less, Value = CustomValueKinds.ButtonSource, Nullable = true, DefaultJson = "null" },
		new() { Name = Settings.Reset, Value = CustomValueKinds.ButtonSource, Nullable = true, DefaultJson = "null" },
		new() { Name = Settings.Start, Value = CustomValueKinds.AxisPosition, Nullable = true, DefaultJson = "null", Min = -1, Max = 1 },
		new() { Name = Settings.Min, Value = CustomValueKinds.AxisPosition, DefaultJson = "-1", Min = -1, Max = 1 },
		new() { Name = Settings.Max, Value = CustomValueKinds.AxisPosition, DefaultJson = "1", Min = -1, Max = 1 },
		new() { Name = Settings.PerSecond, Value = CustomValueKinds.PerSecond, DefaultJson = "1", MinExclusive = 0 },
	];

	//TODO: make the library's axis here, and add its type to FindFor.
	private static object ReadMovedAxis(CustomReader values) => throw NotBuiltYet.Of("An axis that stays where it is");

	private static void WriteMovedAxis(object source, CustomWriter values) => throw NotBuiltYet.Of("An axis that stays where it is");
}
