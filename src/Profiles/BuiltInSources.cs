using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace SharpSticks.Profiles;

/// <summary>
/// The states: entries of <see cref="ProfileDocument.Computed"/> whose types the library has itself. A profile
/// with only these needs none of the user's code. They are found before all other types without a package, so
/// nobody else can use their names.
/// </summary>
public static class BuiltInSources
{
	/// <summary>On while an axis is between two positions. An <see cref="AxisZoneState"/>.</summary>
	public const string AxisZone = "axisZone";

	/// <summary>On while a value is between two numbers of its own unit. A <see cref="RangeState"/> with <see cref="RangeState.IsZone"/>.</summary>
	public const string ValueZone = "valueZone";

	/// <summary>On while a program runs or has the focus. A <see cref="ProcessCondition"/>.</summary>
	public const string Program = "program";

	/// <summary>A button: as long as it is held, or switched by each press. The button itself, or a <see cref="ToggleState"/>.</summary>
	public const string ButtonState = "buttonState";

	/// <summary>Made from other things, such as "gear up and the brake pulled". An <see cref="ExpressionSourceDto"/>, or a single button.</summary>
	public const string Expression = "expression";

	/// <summary>The names of their settings.</summary>
	public static class Settings
	{
		/// <summary>An <see cref="AxisSourceDto"/>.</summary>
		public const string Axis = "axis";

		/// <summary>The same for a <see cref="ValueZone"/>: a <see cref="ComputedAxisSourceDto"/> of something that gives a value.</summary>
		public const string Value = "value";

		/// <summary>The edges are positions in the range that the axis reads, or numbers in the unit of the value. Both belong to the zone.</summary>
		public const string Min = "min";

		/// <inheritdoc cref="Min"/>
		public const string Max = "max";

		/// <summary>How far outside the zone the axis has to be before the state goes off.</summary>
		public const string Margin = "margin";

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
			new() { Name = Settings.Margin, Value = CustomValueKinds.Number, DefaultJson = "0.02" },
		],
		static values => new AxisZoneState
		{
			Axis = values.Get(Settings.Axis).AxisSource<IAxisSource>(),
			Min = values.Get(Settings.Min).Number(),
			Max = values.Get(Settings.Max).Number(),
			Margin = values.TryGet(Settings.Margin, out var margin) ? margin.Number() : AxisZoneState.DefaultMargin,
		},
		static (source, values) =>
		{
			var zone = (AxisZoneState)source;
			values.Set(Settings.Axis, values.AxisSource(zone.Axis));
			values.Set(Settings.Min, values.Number(zone.Min));
			values.Set(Settings.Max, values.Number(zone.Max));
			values.Set(Settings.Margin, values.Number(zone.Margin));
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
			var (button, how) = source is ToggleState toggle ? (toggle.Button, Settings.Toggle) : (((InvertedButton)source).Button, Settings.Held);
			values.Set(Settings.Button, values.ButtonSource(button));
			values.Set(Settings.How, values.Text(how));
		});

	private static readonly CustomKind _Expression = Kind(Expression, "Custom expression",
		[
			new() { Name = Settings.Condition, Value = CustomValueKinds.ButtonSource, Required = true },
		],
		static values => values.Get(Settings.Condition).ButtonSource<IButtonSource>(),
		static (source, values) => values.Set(Settings.Condition, values.Expression((IButtonSource)source)));

	public static ImmutableArray<CustomKind> All { get; } = [_AxisZone, _ValueZone, _Program, _ButtonState, _Expression];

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
			_ => null,
		};

	/// <summary>
	/// The kind that a state from code is stored as. A program or a held button that isn't inverted is no state
	/// for the library, so there is none for them.
	/// </summary>
	internal static CustomKind? FindFor(object source) => source switch
	{
		AxisZoneState => _AxisZone,
		RangeState { IsZone: true } or InvertedButton { Button: RangeState { IsZone: true } } => _ValueZone,
		ToggleState => _ButtonState,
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

	/// <summary>The axis or the value of a zone. Null if it isn't set or can't be read, which the validator reports.</summary>
	public static AxisSourceDto? AxisIn(ComputedSourceDto zone) => Read(zone, zone.Type == ValueZone ? Settings.Value : Settings.Axis, ProfileJsonContext.Default.AxisSourceDto);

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
		Func<CustomReader, object> create, Action<object, CustomWriter> write) => new()
	{
		Schema = new()
		{
			Type = type, Category = CustomCategories.Source, Output = CustomOutputs.Button, Label = label, Properties = settings,
		},
		Create = create,
		Write = write,
	};
}
