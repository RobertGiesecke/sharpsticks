using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace SharpSticks.Profiles;

/// <summary>
/// The states, the axes made from a value and the ones that stay where they are: entries of <see cref="ProfileDocument.Computed"/> whose types the library has itself. A profile
/// with only these needs none of the user's code. They are found before all other types without a package, so
/// nobody else can use their names.
/// </summary>
public static partial class BuiltInSources
{
	/// <summary>On while an axis is between two positions. An <see cref="AxisZoneState"/>.</summary>
	public const string AxisZone = "axisZone";

	/// <summary>On while a value is between two numbers of its own unit. A <see cref="RangeState"/> with <see cref="RangeState.IsZone"/>.</summary>
	public const string ValueZone = "valueZone";

	/// <summary>On while a program runs or has the focus. A <see cref="ProcessCondition"/>.</summary>
	public const string Program = "program";

	/// <summary>
	/// A button: as long as it is held, or switched by each press. The button itself, or a <see cref="ToggleState"/>. For the other ways to press
	/// it, the button is a <see cref="PressSourceDto"/>, and the state is on while that is.
	/// </summary>
	public const string ButtonState = "buttonState";

	/// <summary>Made from other things, such as "gear up and the brake pulled". An <see cref="ExpressionSourceDto"/>, or a single button.</summary>
	public const string Expression = "expression";

	/// <summary>An axis from 0 to 1 that follows a value. A <see cref="SharpSticks.InputAbstractions.ValueAxis"/>.</summary>
	public const string ValueAxis = "valueAxis";

	/// <summary>The same from -1 to 1, with a center. A <see cref="SharpSticks.InputAbstractions.CenteredValueAxis"/>.</summary>
	public const string CenteredValueAxis = "centeredValueAxis";

	/// <summary>The names of their settings.</summary>
	public static partial class Settings
	{
		/// <summary>An <see cref="AxisSourceDto"/>.</summary>
		public const string Axis = "axis";

		/// <summary>The same for a <see cref="ValueZone"/> or a <see cref="ValueAxis"/>: a <see cref="ComputedAxisSourceDto"/> of something that gives a value.</summary>
		public const string Value = "value";

		/// <summary>The edges are positions in the range that the axis reads, or numbers in the unit of the value. Both belong to the zone.</summary>
		public const string Min = "min";

		/// <inheritdoc cref="Min"/>
		public const string Max = "max";

		/// <summary>How far outside the zone the axis has to be before the state goes off.</summary>
		public const string Margin = "margin";

		/// <summary>The id of named <see cref="ZoneSettings"/> that count for the zone.</summary>
		public const string Shared = "settings";

		/// <summary>The file name of a program.</summary>
		public const string Program = "program";

		/// <summary><see cref="Running"/> or <see cref="Focused"/>.</summary>
		public const string When = "when";

		/// <summary>A <see cref="ButtonSourceDto"/>.</summary>
		public const string Button = "button";

		/// <summary><see cref="Held"/> or <see cref="Toggle"/>.</summary>
		public const string How = "how";

		/// <summary>The tree of an expression, a <see cref="ButtonSourceDto"/>.</summary>
		public const string Condition = "condition";

		/// <summary>From the low end of an axis to the high one: each with a <see cref="Number"/> of the value, and where the axis is then (<see cref="At"/>).</summary>
		public const string Points = "points";

		/// <inheritdoc cref="Points"/>
		public const string Number = "number";

		/// <inheritdoc cref="Points"/>
		public const string At = "at";

		/// <summary>A <see cref="SmoothingDto"/>, only for an axis that is made from a value.</summary>
		public const string Smoothing = "smoothing";

		public const string Running = "running";
		public const string Focused = "focused";
		public const string Held = "held";
		public const string Toggle = "toggle";
	}

	private static readonly CustomKind _AxisZone = Kind(AxisZone, "Axis zone",
		[
			new() { Name = Settings.Axis, Value = CustomValueKinds.AxisSource, Required = true },
			new() { Name = Settings.Min, Value = CustomValueKinds.AxisPosition, Required = true },
			new() { Name = Settings.Max, Value = CustomValueKinds.AxisPosition, Required = true },
			new() { Name = Settings.Margin, Value = CustomValueKinds.Number, Nullable = true, DefaultJson = "null", SettingsFrom = Settings.Shared, InPlaceOf = "margin" },
			new() { Name = Settings.Shared, Value = CustomValueKinds.SharedSettings, SharedSettings = SharedSettingTypes.Zones, Nullable = true, DefaultJson = "null" },
			new() { Name = Settings.From, Value = CustomValueKinds.Enum, Nullable = true, DefaultJson = "null", Options = [Settings.Below, Settings.Above] },
		],
		static values => new AxisZoneState
		{
			Axis = values.Get(Settings.Axis).AxisSource<IAxisSource>(),
			Min = values.Get(Settings.Min).Number(),
			Max = values.Get(Settings.Max).Number(),
			Margin = values.TryGet(Settings.Margin, out var margin) && !margin.IsNull ? margin.Number() : null,
			Settings = values.TryGet(Settings.Shared, out var shared) && !shared.IsNull ? shared.SharedSettings<ZoneSettings>() : null,
			Entry = !values.TryGet(Settings.From, out var from) || from.IsNull ? ZoneEntry.Any : from.Text() switch
			{
				Settings.Below => ZoneEntry.FromBelow,
				Settings.Above => ZoneEntry.FromAbove,
				_ => throw from.UnknownOption(),
			},
		},
		static (source, values) =>
		{
			var zone = (AxisZoneState)source;
			values.Set(Settings.Axis, values.AxisSource(zone.Axis));
			values.Set(Settings.Min, values.Number(zone.Min));
			values.Set(Settings.Max, values.Number(zone.Max));
			if (zone.Margin is { } margin)
			{
				values.Set(Settings.Margin, values.Number(margin));
			}

			if (zone.Settings is { } shared)
			{
				values.Set(Settings.Shared, values.SharedSettings(shared));
			}

			if (zone.Entry != ZoneEntry.Any)
			{
				values.Set(Settings.From, values.Text(zone.Entry == ZoneEntry.FromBelow ? Settings.Below : Settings.Above));
			}
		});

	private static readonly CustomKind _ValueZone = Kind(ValueZone, "Value zone",
		[
			new() { Name = Settings.Value, Value = CustomValueKinds.ValueSource, Required = true },
			new() { Name = Settings.Min, Value = CustomValueKinds.Number, Required = true },
			new() { Name = Settings.Max, Value = CustomValueKinds.Number, Required = true },
		],
		static values => ((IComputedValueSource)values.Get(Settings.Value).NumberSource()).InZone(values.Get(Settings.Min).Number(), values.Get(Settings.Max).Number()),
		static (source, values) =>
		{
			var zone = (RangeState)(source is InvertedButton inverted ? inverted.Button : source);
			values.Set(Settings.Value, values.NumberSource(zone.Value));
			values.Set(Settings.Min, values.Number(zone.Lower.Number));
			values.Set(Settings.Max, values.Number(zone.Upper.Number));
		});

	private static readonly CustomKind _Program = Kind(Program, "Program",
		[
			new() { Name = Settings.Program, Value = CustomValueKinds.Process, Required = true },
			new() { Name = Settings.When, Value = CustomValueKinds.Enum, Required = true, Options = [Settings.Running, Settings.Focused] },
		],
		static values =>
		{
			var program = ProcessEvents.For(values.Get(Settings.Program).Text());
			var when = values.Get(Settings.When);
			return when.Text() switch
			{
				Settings.Running => program.Running,
				Settings.Focused => program.Focused,
				_ => throw when.UnknownOption(),
			};
		},
		static (source, values) =>
		{
			var condition = (ProcessCondition)(source is InvertedButton inverted ? inverted.Button : source);
			values.Set(Settings.Program, values.Text(condition.ProcessName));
			values.Set(Settings.When, values.Text(condition.Kind == ProcessConditionKind.Running ? Settings.Running : Settings.Focused));
		});

	private static readonly CustomKind _ButtonState = Kind(ButtonState, "Button",
		[
			new() { Name = Settings.Button, Value = CustomValueKinds.ButtonSource, Required = true },
			new() { Name = Settings.How, Value = CustomValueKinds.Enum, Required = true, Options = [Settings.Held, Settings.Toggle] },
		],
		static values =>
		{
			var button = values.Get(Settings.Button).ButtonSource<IButtonSource>();
			var how = values.Get(Settings.How);
			return how.Text() switch
			{
				Settings.Held => button,
				Settings.Toggle => button.Toggled(),
				_ => throw how.UnknownOption(),
			};
		},
		static (source, values) =>
		{
			var (button, how) = source switch
			{
				ToggleState toggle => (toggle.Button, Settings.Toggle),
				InvertedButton inverted => (inverted.Button, Settings.Held),
				// A copy has no name. With the name it would be this state again.
				_ => ((PressState)source with { }, Settings.Held),
			};
			values.Set(Settings.Button, values.ButtonSource(button));
			values.Set(Settings.How, values.Text(how));
		});

	private static readonly CustomKind _Expression = Kind(Expression, "Custom expression",
		[
			new() { Name = Settings.Condition, Value = CustomValueKinds.ButtonSource, Required = true },
		],
		static values => values.Get(Settings.Condition).ButtonSource<IButtonSource>(),
		static (source, values) => values.Set(Settings.Condition, values.Expression((IButtonSource)source)));

	// The order of these fields counts, so it can't be beside what it is made of in BuiltInSources.MovedAxis.cs.
	private static readonly CustomKind _MovedAxis = Kind(MovedAxis, "Axis that stays where it is", MovedAxisSettings(), ReadMovedAxis, WriteMovedAxis, CustomOutputs.Axis, isCentered: true);

	private static readonly CustomKind _ValueAxis = AxisKind(ValueAxis, "Axis from a value", isCentered: false);
	private static readonly CustomKind _CenteredValueAxis = AxisKind(CenteredValueAxis, "Axis from a value", isCentered: true);

	private static CustomKind AxisKind(string type, string label, bool isCentered) => Kind(type, label,
		[
			new() { Name = Settings.Value, Value = CustomValueKinds.ValueSource, Required = true },
			new()
			{
				Name = Settings.Points, Value = CustomValueKinds.Parts, List = true, Required = true, Parts =
				[
					new() { Name = Settings.Number, Value = CustomValueKinds.Number, Required = true },
					new() { Name = Settings.At, Value = CustomValueKinds.AxisPosition, Required = true },
				],
			},
			new()
			{
				Name = Settings.Smoothing, Value = CustomValueKinds.Parts, Nullable = true, DefaultJson = "null", Parts =
				[
					new() { Name = "ignoreSpikesMs", Value = CustomValueKinds.Duration, DefaultJson = "0", Min = 0, Max = Smoothing.LongestSpike.TotalMilliseconds },
					new() { Name = "overMs", Value = CustomValueKinds.Duration, DefaultJson = "50", Min = 0 },
					new() { Name = "followFastMoves", Value = CustomValueKinds.Ratio, DefaultJson = "0", Min = 0, Max = 1 },
					new() { Name = "fallingMs", Value = CustomValueKinds.Duration, Nullable = true, DefaultJson = "null", Min = 0, Advanced = true },
					new() { Name = "fullTravelMs", Value = CustomValueKinds.Duration, Nullable = true, DefaultJson = "null", Min = 0, Advanced = true },
				],
			},
		],
		values =>
		{
			var value = (IComputedValueSource)values.Get(Settings.Value).NumberSource();
			var points = values.Get(Settings.Points).List(static point => point.Parts() is var parts ? new ValueAxisPoint(parts.Get(Settings.Number).Number(), parts.Get(Settings.At).Number()) : default);
			var smoothing = values.TryGet(Settings.Smoothing, out var stored) && !stored.IsNull ? stored.Smoothing() : null;
			return isCentered ? new CenteredValueAxis { Value = value, Points = points, Smoothing = smoothing } : new ValueAxis { Value = value, Points = points, Smoothing = smoothing };
		},
		static (source, values) =>
		{
			var axis = (ValueAxisSource)source;
			values.Set(Settings.Value, values.NumberSource(axis.Value));
			values.Set(Settings.Points, values.List(axis.Points, point => values.Parts(Settings.Points, point, static (one, parts) =>
			{
				parts.Set(Settings.Number, parts.Number(one.Number));
				parts.Set(Settings.At, parts.Number(one.At));
			})));
			if (axis.Smoothing is { } smoothing)
			{
				values.Set(Settings.Smoothing, ToJson(SmoothingDto.Of(smoothing)));
			}
		}, CustomOutputs.Axis, isCentered);

	public static ImmutableArray<CustomKind> All { get; } = [_AxisZone, _ValueZone, _Program, _ButtonState, _Expression, _ValueAxis, _CenteredValueAxis, _MovedAxis];

	/// <summary>Whether it is a state, and not an axis.</summary>
	public static bool IsState(ComputedSourceDto source) => Find(source.Type, source.Package)?.Schema.Output == CustomOutputs.Button;

	/// <summary>Whether it is an axis that is made from a value.</summary>
	public static bool IsAxis(ComputedSourceDto? source) => source is { Type: ValueAxis or CenteredValueAxis, Package: null };

	/// <returns>Null if it is not one of them.</returns>
	public static CustomKind? Find(string type, string? package = null) => package is not null
		? null
		: type switch
		{
			AxisZone => _AxisZone,
			ValueZone => _ValueZone,
			Program => _Program,
			ButtonState => _ButtonState,
			Expression => _Expression,
			ValueAxis => _ValueAxis,
			CenteredValueAxis => _CenteredValueAxis,
			MovedAxis => _MovedAxis,
			_ => null,
		};

	/// <summary>
	/// The kind that a state or an axis from code is stored as. A program or a held button that isn't inverted is no state
	/// for the library, so there is none for them.
	/// </summary>
	internal static CustomKind? FindFor(object source) => source switch
	{
		AxisZoneState => _AxisZone,
		RangeState { IsZone: true } or InvertedButton { Button: RangeState { IsZone: true } } => _ValueZone,
		ToggleState or PressState => _ButtonState,
		InputAbstractions.ValueAxis => _ValueAxis,
		InputAbstractions.CenteredValueAxis => _CenteredValueAxis,
		InputAbstractions.MovedAxis => _MovedAxis,
		InvertedButton { Button: ProcessCondition } => _Program,
		_ when IsExpression(source) => _Expression,
		InvertedButton => _ButtonState,
		_ => null,
	};

	/// <summary>Whether a source from code is stored as an expression.</summary>
	internal static bool IsExpression(object? source) => source is CombinedState or ComparedState or RangeState { IsZone: false } or LayerState or InvertedButton { Button: LayerState or RangeState { IsZone: false } };

	/// <summary>What <see cref="ComputedSourceDto.Inverted"/> is for a state from code. An expression says it itself.</summary>
	internal static bool IsInverted(object source) =>
		!IsExpression(source) && source is AxisZoneState { Inverted: true } or ToggleState { Inverted: true } or InvertedButton;

	/// <summary>A state that is just a button or a program is that button or program. Any other source is itself.</summary>
	internal static ButtonSourceDto Resolve(ButtonSourceDto source, ImmutableSortedDictionary<string, ComputedSourceDto>? computed)
	{
		// One that leads back to itself is an error, but this has to end for it too.
		for (var steps = computed?.Count ?? 0; steps > 0; steps--)
		{
			if (source is not ComputedButtonSourceDto { Source: var id } || !computed!.TryGetValue(id, out var state)
			    || Underlying(state) is not { } underlying)
			{
				break;
			}

			source = underlying;
		}

		return source;
	}

	/// <summary>
	/// What a state stands for that has nothing of its own: a button while it is held, or a program. Everything
	/// treats such a state like that source. Null for all others.
	/// </summary>
	internal static ButtonSourceDto? Underlying(ComputedSourceDto source)
	{
		if (source.Package is not null || source.Inverted == true)
		{
			return null;
		}

		return source.Type switch
		{
			ButtonState when TextIn(source, Settings.How) == Settings.Held => ButtonIn(source),
			Program when TextIn(source, Settings.Program) is { } program && TextIn(source, Settings.When) is Settings.Running or Settings.Focused =>
				new ProcessSourceDto
				{
					Program = program,
					Condition = TextIn(source, Settings.When) == Settings.Running ? ProcessConditionKind.Running : ProcessConditionKind.Focused,
				},
			_ => null,
		};
	}

	/// <summary>Whether it is a zone, on an axis or on a value.</summary>
	public static bool IsZone(ComputedSourceDto? state) => state is { Type: AxisZone or ValueZone, Package: null };

	/// <summary>The axis or the value of a zone, or the value of an axis. Null if it isn't set or can't be read, which the validator reports.</summary>
	public static AxisSourceDto? AxisIn(ComputedSourceDto source) => Read(source, source.Type == AxisZone ? Settings.Axis : Settings.Value, ProfileJsonContext.Default.AxisSourceDto);

	/// <summary>The points of an axis that is made from a value. Null if one of them has no number or no place, which the validator reports.</summary>
	public static ImmutableArray<ValueAxisPoint>? PointsIn(ComputedSourceDto axis)
	{
		if (axis.Settings[Settings.Points] is not JsonArray list)
		{
			return null;
		}

		var points = ImmutableArray.CreateBuilder<ValueAxisPoint>(list.Count);
		foreach (var item in list)
		{
			if (item is not JsonObject point || NumberIn(point[Settings.Number]) is not { } number || NumberIn(point[Settings.At]) is not { } at)
			{
				return null;
			}

			points.Add(new(number, at));
		}

		return points.ToImmutable();
	}

	/// <summary>A setting as a number. Null if it is something else.</summary>
	internal static double? NumberIn(JsonNode? value) => value is JsonValue && CustomValueJson.ToElement(value) is { ValueKind: System.Text.Json.JsonValueKind.Number } number ? number.GetDouble() : null;

	/// <summary>What is wrong with the points of an axis that is made from a value. Null if nothing is.</summary>
	internal static (int Index, string Problem)? FaultOf(ImmutableArray<ValueAxisPoint> points, bool isCentered) => ValueAxisPoints.FaultOf(points.AsSpan(), isCentered ? -1.0 : 0.0);

	/// <summary>Where such an axis is for a number. Only for points without a fault.</summary>
	internal static double PlaceOf(ImmutableArray<ValueAxisPoint> points, double number) => ValueAxisPoints.PlaceOf(points.AsSpan(), number);

	/// <summary>As a profile has them.</summary>
	public static JsonArray ToJson(ImmutableArray<ValueAxisPoint> points) =>
		new([..points.Select(static point => (JsonNode)new JsonObject { [Settings.Number] = point.Number, [Settings.At] = point.At })]);

	/// <summary>How an axis that is made from a value is smoothed. Null if it isn't, or as in <see cref="AxisIn"/>.</summary>
	public static SmoothingDto? SmoothingIn(ComputedSourceDto axis) => IsAxis(axis) ? Read(axis, Settings.Smoothing, ProfileJsonContext.Default.SmoothingDto) : null;

	/// <summary>The same from the setting alone. Null if it is something else.</summary>
	public static SmoothingDto? ToSmoothing(JsonNode setting)
	{
		try
		{
			return System.Text.Json.JsonSerializer.Deserialize(setting, ProfileJsonContext.Default.SmoothingDto);
		}
		catch (System.Text.Json.JsonException)
		{
			return null;
		}
	}

	/// <summary>As a profile has it.</summary>
	public static JsonNode ToJson(SmoothingDto smoothing) => System.Text.Json.JsonSerializer.SerializeToNode(smoothing, ProfileJsonContext.Default.SmoothingDto)!;

	/// <summary>The button of a button state. Null as in <see cref="AxisIn"/>.</summary>
	public static ButtonSourceDto? ButtonIn(ComputedSourceDto state) => Read(state, Settings.Button, ProfileJsonContext.Default.ButtonSourceDto);

	/// <summary>The tree of an expression. Null as in <see cref="AxisIn"/>.</summary>
	public static ButtonSourceDto? ConditionIn(ComputedSourceDto state) => Read(state, Settings.Condition, ProfileJsonContext.Default.ButtonSourceDto);

	/// <summary>A setting that is a text. Null if it is none.</summary>
	public static string? TextIn(ComputedSourceDto state, string setting) =>
		state.Settings[setting] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

	private static T? Read<T>(ComputedSourceDto state, string setting, JsonTypeInfo<T> type) where T : class
	{
		try
		{
			return state.Settings[setting] is { } value ? CustomValueJson.Read(CustomValueJson.ToElement(value), type) : null;
		}
		catch (Exception exception) when (exception is System.Text.Json.JsonException or ProfileException)
		{
			return null;
		}
	}

	private static CustomKind Kind(string type, string label, ImmutableArray<CustomSettingSchema> settings,
		Func<CustomReader, object> create, Action<object, CustomWriter> write, string output = CustomOutputs.Button, bool isCentered = false) => new()
	{
		Schema = new()
		{
			Type = type, Category = CustomCategories.Source, Output = output, Centered = isCentered, Label = label, Properties = settings,
		},
		Create = create,
		Write = write,
	};
}
