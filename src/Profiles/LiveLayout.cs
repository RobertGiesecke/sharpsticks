using System.Buffers;
using System.Text;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>A route whose values are sent.</summary>
/// <param name="Id">Its id in the profile.</param>
/// <param name="IsMacro">It also says what it holds down.</param>
/// <param name="Parts">The names of its outputs if it has two, see <see cref="TelemetryRoute.Parts"/>, and then those of its steps, see <see cref="LiveSteps"/>.</param>
internal sealed record LiveRoute(string Id, bool IsMacro, ImmutableArray<string> Parts);

/// <summary>What a joystick has.</summary>
internal sealed record LiveDevice(string Id, ImmutableArray<Axis> Axes, ImmutableArray<int> Buttons, ImmutableArray<int> Hats);

/// <summary>A computed input or a state, by its id in the profile.</summary>
internal readonly record struct LiveComputed(string Source, bool IsAxis, bool IsValue = false)
{
	public RuntimeControlKind Kind => IsValue ? RuntimeControlKind.ComputedValue : IsAxis ? RuntimeControlKind.ComputedAxis : RuntimeControlKind.ComputedButton;
}

internal readonly record struct LiveProgram(string Program, ProcessConditionKind Condition);

/// <summary>What a type of an extension offers by name, whether or not the profile uses it.</summary>
/// <param name="Count">How many entries it has. The page knows them by their places in <see cref="OfferedEntries.Of(CustomSchema, string?)"/>.</param>
/// <param name="Device">The alias of the device that is asked. Null for a type without one.</param>
internal readonly record struct LiveOffers(string Type, string Package, int Count, string? Device = null);

/// <summary>One control whose values are sent.</summary>
/// <param name="Kind">What it is. A <see cref="RuntimeControlKind.Condition"/> is a program.</param>
/// <param name="Group">The place of its device: first the joysticks, then the mouse, then the keyboard. -1 for what has none.</param>
/// <param name="Number">
/// The number of a joystick's or the mouse's control, as in <see cref="RuntimeControl"/>. For the others the place in
/// <see cref="LiveLayout.Keys"/>, <see cref="LiveLayout.Computed"/> or <see cref="LiveLayout.Programs"/>.
/// </param>
internal readonly record struct LiveEntry(RuntimeControlKind Kind, int Group, int Number)
{
	/// <summary>How many bytes its value has.</summary>
	public int Size => Kind switch
	{
		RuntimeControlKind.Axis => 1 + 3 * sizeof(int),
		RuntimeControlKind.MouseAxis or RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedValue => 1 + sizeof(long),
		_ => 1,
	};
}

/// <summary>
/// What the messages with live values are about, and in which order. It is sent once, and the values after it have only
/// numbers.
/// </summary>
internal sealed class LiveLayout
{
	/// <summary>The values that belong to it have the same one. A later question to any profile gets a higher one.</summary>
	public required uint Number { get; init; }

	public required string Profile { get; init; }

	/// <summary>Null for the one that runs.</summary>
	public string? Branch { get; init; }

	public int Revision { get; init; }

	/// <summary>The profile doesn't run, and only its inputs are read.</summary>
	public bool IsWatch { get; init; }

	/// <summary>
	/// A message says what keeps parts of the profile from working, now and each time that something changes. Without this,
	/// nothing in it can say so.
	/// </summary>
	public bool HasProblems { get; init; }

	public ImmutableArray<string> Modes { get; init; } = [];

	/// <summary>The outputs whose buttons a macro can hold down.</summary>
	public ImmutableArray<string> Outputs { get; init; } = [];

	/// <summary>The outputs of extensions that a macro can hold down.</summary>
	public ImmutableArray<CustomButtonTargetDto> Targets { get; init; } = [];

	public ImmutableArray<LiveRoute> Routes { get; init; } = [];
	public ImmutableArray<LiveDevice> Devices { get; init; } = [];
	public ImmutableArray<MouseAxis> MouseAxes { get; init; } = [];
	public ImmutableArray<int> MouseButtons { get; init; } = [];
	public ImmutableArray<Key> Keys { get; init; } = [];
	public ImmutableArray<LiveComputed> Computed { get; init; } = [];
	public ImmutableArray<LiveProgram> Programs { get; init; } = [];

	/// <summary>In a message of their own, see <see cref="LiveOffersReader"/>.</summary>
	public ImmutableArray<LiveOffers> Offers { get; init; } = [];

	/// <summary>-1 without a mouse.</summary>
	public int MouseGroup => MouseAxes.IsEmpty && MouseButtons.IsEmpty ? -1 : Devices.Length;

	/// <summary>-1 without a keyboard.</summary>
	public int KeyboardGroup => Keys.IsEmpty ? -1 : Devices.Length + (MouseGroup < 0 ? 0 : 1);

	public int GroupCount => Devices.Length + (MouseGroup < 0 ? 0 : 1) + (Keys.IsEmpty ? 0 : 1);

	/// <summary>The controls in the order in which their values are sent.</summary>
	public ImmutableArray<LiveEntry> Entries => field.IsDefault ? field = CreateEntries() : field;

	private ImmutableArray<LiveEntry> CreateEntries() =>
	[
		..Devices.SelectMany(static (device, group) => (LiveEntry[])
		[
			..device.Axes.Select(axis => new LiveEntry(RuntimeControlKind.Axis, group, (int)axis)),
			..device.Buttons.Select(button => new LiveEntry(RuntimeControlKind.Button, group, button)),
			..device.Hats.Select(hat => new LiveEntry(RuntimeControlKind.Hat, group, hat)),
		]),
		..MouseAxes.Select(axis => new LiveEntry(RuntimeControlKind.MouseAxis, MouseGroup, (int)axis)),
		..MouseButtons.Select(button => new LiveEntry(RuntimeControlKind.MouseButton, MouseGroup, button)),
		..Keys.Select((_, place) => new LiveEntry(RuntimeControlKind.Key, KeyboardGroup, place)),
		..Computed.Select(static (source, place) => new LiveEntry(source.Kind, -1, place)),
		..Programs.Select(static (_, place) => new LiveEntry(RuntimeControlKind.Condition, -1, place)),
	];

	// The converters want options but don't look at them. JsonSerializerOptions.Default needs reflection, which neither the app nor the page has.
	private static readonly JsonSerializerOptions _NoOptions = new();

	/// <summary>Everything but the number, which is in the header of the message. The names are those of a profile.</summary>
	public void Write(IBufferWriter<byte> buffer)
	{
		var keyConverter = new KeyJsonConverter();
		var buttonConverter = new MouseButtonJsonConverter();
		using var json = new Utf8JsonWriter(buffer);
		json.WriteStartObject();
		json.WriteString("profile", Profile);
		if (Branch is not null)
		{
			json.WriteString("branch", Branch);
		}

		json.WriteNumber("revision", Revision);
		if (IsWatch)
		{
			json.WriteBoolean("watch", true);
		}

		if (HasProblems)
		{
			json.WriteBoolean("problems", true);
		}

		List("modes", Modes, json.WriteStringValue);
		List("outputs", Outputs, json.WriteStringValue);
		List("targets", Targets, target => JsonSerializer.Serialize(json, target, ProfileJsonContext.Default.ButtonTargetDto));
		List("routes", Routes, route =>
		{
			json.WriteStartObject();
			json.WriteString("id", route.Id);
			if (route.IsMacro)
			{
				json.WriteBoolean("macro", true);
			}

			List("parts", route.Parts, json.WriteStringValue);
			json.WriteEndObject();
		});
		List("devices", Devices, device =>
		{
			json.WriteStartObject();
			json.WriteString("device", device.Id);
			List("axes", device.Axes, axis => json.WriteStringValue(ControlNames.Of(axis)));
			List("buttons", device.Buttons, json.WriteNumberValue);
			List("hats", device.Hats, json.WriteNumberValue);
			json.WriteEndObject();
		});
		if (MouseGroup >= 0)
		{
			json.WriteStartObject("mouse");
			List("axes", MouseAxes, axis => json.WriteStringValue(ControlNames.Of(axis)));
			List("buttons", MouseButtons, button => buttonConverter.Write(json, new(button), _NoOptions));
			json.WriteEndObject();
		}

		if (KeyboardGroup >= 0)
		{
			json.WriteStartObject("keyboard");
			List("keys", Keys, key => keyConverter.Write(json, key, _NoOptions));
			json.WriteEndObject();
		}

		List("computed", Computed, source =>
		{
			json.WriteStartObject();
			json.WriteString("source", source.Source);
			if (source.IsAxis)
			{
				json.WriteBoolean("axis", true);
			}

			if (source.IsValue)
			{
				json.WriteBoolean("value", true);
			}

			json.WriteEndObject();
		});
		List("programs", Programs, program =>
		{
			json.WriteStartObject();
			json.WriteString("program", program.Program);
			json.WriteString("condition", program.Condition == ProcessConditionKind.Running ? "running" : "focused");
			json.WriteEndObject();
		});
		List("offers", Offers, offers =>
		{
			json.WriteStartObject();
			json.WriteString("type", offers.Type);
			json.WriteString("package", offers.Package);
			json.WriteNumber("count", offers.Count);
			if (offers.Device is { } device)
			{
				json.WriteString("device", device);
			}

			json.WriteEndObject();
		});
		json.WriteEndObject();
		return;

		void List<T>(string name, ImmutableArray<T> items, Action<T> write)
		{
			if (items.IsEmpty)
			{
				return;
			}

			json.WriteStartArray(name);
			foreach (var item in items)
			{
				write(item);
			}

			json.WriteEndArray();
		}
	}

	/// <summary>Null for something that isn't one.</summary>
	public static LiveLayout? Parse(uint number, ReadOnlyMemory<byte> content)
	{
		try
		{
			using var document = JsonDocument.Parse(content);
			var root = document.RootElement;
			var mouse = root.TryGetProperty("mouse", out var ofMouse) ? ofMouse : default;
			var keyboard = root.TryGetProperty("keyboard", out var ofKeyboard) ? ofKeyboard : default;
			return new()
			{
				Number = number,
				Profile = Text(root, "profile"),
				Branch = root.TryGetProperty("branch", out var branch) ? branch.GetString() : null,
				Revision = root.GetProperty("revision").GetInt32(),
				IsWatch = Is(root, "watch"),
				HasProblems = Is(root, "problems"),
				Modes = List(root, "modes", static mode => mode.GetString()!),
				Outputs = List(root, "outputs", static output => output.GetString()!),
				Targets = List(root, "targets", static target => target.Deserialize(ProfileJsonContext.Default.ButtonTargetDto) as CustomButtonTargetDto ?? throw new JsonException()),
				Routes = List(root, "routes", static route => new LiveRoute(Text(route, "id"), Is(route, "macro"), List(route, "parts", static part => part.GetString()!))),
				Devices = List(root, "devices", static device => new LiveDevice(Text(device, "device"),
					List(device, "axes", static axis => ControlNames.TryParseAxis(axis.GetString()!, out var known) ? known : throw new JsonException()),
					List(device, "buttons", static button => button.GetInt32()), List(device, "hats", static hat => hat.GetInt32()))),
				MouseAxes = List(mouse, "axes", static axis => ControlNames.TryParseMouseAxis(axis.GetString()!, out var known) ? known : throw new JsonException()),
				MouseButtons = List(mouse, "buttons", static button => Read(new MouseButtonJsonConverter(), button).Index),
				Keys = List(keyboard, "keys", static key => Read(new KeyJsonConverter(), key)),
				Computed = List(root, "computed", static source => new LiveComputed(Text(source, "source"), Is(source, "axis"), Is(source, "value"))),
				Programs = List(root, "programs", static program => new LiveProgram(Text(program, "program"),
					Text(program, "condition") == "running" ? ProcessConditionKind.Running : ProcessConditionKind.Focused)),
				Offers = List(root, "offers", static offers => new LiveOffers(Text(offers, "type"), Text(offers, "package"), offers.GetProperty("count").GetInt32(),
					offers.TryGetProperty("device", out var device) ? device.GetString() : null)),
			};
		}
		catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
		{
			return null;
		}

		static string Text(JsonElement element, string name) => element.GetProperty(name).GetString() ?? throw new JsonException();
		static bool Is(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

		static ImmutableArray<T> List<T>(JsonElement element, string name, Func<JsonElement, T> read) =>
			element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var list) ? [..list.EnumerateArray().Select(read)] : [];

		static T Read<T>(JsonConverter<T> converter, JsonElement element)
		{
			var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(element.GetRawText()));
			reader.Read();
			return converter.Read(ref reader, typeof(T), _NoOptions)!;
		}
	}
}
