using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>
/// Writes binary messages with live values as text, with the names from their layout, so that a test can say what it expects.
/// As a page does, it leaves out what belongs to another layout.
/// </summary>
internal sealed class LiveText(Action<string> add)
{
	private static readonly JsonSerializerOptions _NoOptions = new();

	private LiveLayout? _Layout;
	private readonly HashSet<int> _Available = [];

	/// <summary>Everything that a page is sent, in one order.</summary>
	public static void Subscribe(IProfileTelemetry telemetry, object receiver, string profileId, ImmutableArray<string> routes, int maxHz, Action<string> send, bool controls) =>
		telemetry.Subscribe(receiver, profileId, routes, maxHz, send, new LiveText(send).Add, controls);

	public void Add(ReadOnlySpan<byte> message)
	{
		Assert.True(LiveMessage.TryReadHeader(message, out var kind, out var number));
		if (kind == LiveMessageKind.Layout)
		{
			_Layout = LiveLayout.Parse(number, message[LiveMessage.HeaderSize..].ToArray());
			Assert.NotNull(_Layout);
			return;
		}

		if (_Layout is not { } layout || layout.Number != number)
		{
			return;
		}

		var buffer = new ArrayBufferWriter<byte>();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			json.WriteString("type", kind switch
			{
				LiveMessageKind.Routes => "telemetry", LiveMessageKind.Controls => "controls", LiveMessageKind.Problems => "problems", _ => "layer.changed",
			});
			if (layout.IsWatch)
			{
				json.WriteString("source", "watch");
			}

			switch (kind)
			{
				case LiveMessageKind.Routes:
					Assert.True(LiveRoutesReader.TryRead(layout, message, out var routes));
					Write(json, layout, routes);
					break;
				case LiveMessageKind.Controls:
					Assert.True(LiveControlsReader.TryRead(layout, message, out var controls));
					Write(json, layout, controls);
					break;
				case LiveMessageKind.Problems:
					Assert.True(LiveProblemsReader.TryRead(message, out var problems));
					json.WriteStartObject("parts");
					while (problems.MoveNext())
					{
						json.WriteString($"{problems.Kind} {problems.Key}", problems.Text);
					}

					json.WriteEndObject();
					break;
				default:
					Assert.True(LiveMessage.TryReadMode(layout, message, out var change));
					json.WriteString("layer", layout.Modes[change.Layer]);
					json.WriteString("previous", layout.Modes[change.Previous]);
					json.WriteString("cause", change.Cause.ToString().ToLowerInvariant());
					break;
			}

			json.WriteEndObject();
		}

		add(Encoding.UTF8.GetString(buffer.WrittenSpan));
		if (kind == LiveMessageKind.Routes && LiveRoutesReader.TryRead(layout, message, out var both) && !both.Rest.IsEmpty)
		{
			Add(both.Rest);
		}
	}

	private static void Write(Utf8JsonWriter json, LiveLayout layout, LiveRoutesReader routes)
	{
		json.WriteNumber("revision", layout.Revision);
		json.WriteNumber("t", Math.Round(routes.Milliseconds, 1));
		json.WriteString("layer", layout.Modes[routes.Mode]);
		json.WriteStartArray("routes");
		while (routes.MoveNext())
		{
			var (route, sample) = (layout.Routes[routes.Index], routes.Sample);
			json.WriteStartObject();
			json.WriteString("route", route.Id);
			json.WriteBoolean("active", sample.Active);
			json.WriteBoolean("available", sample.Available);
			Number("raw", sample.Raw);
			Number("rawMin", sample.RawMin);
			Number("rawMax", sample.RawMax);
			Number("normalized", sample.Normalized);
			Number("scaled", sample.Scaled);
			Number("modified", sample.Modified);
			Number("output", sample.Output);
			Number("blend", sample.Blend);
			if (route.IsMacro)
			{
				json.WriteStartArray("held");
				foreach (var held in routes.Held)
				{
					json.WriteStartObject();
					switch (held.Kind)
					{
						case HeldControlKind.OutputButton:
							json.WriteString("output", layout.Outputs[held.Output]);
							json.WriteNumber("button", held.Number);
							break;
						case HeldControlKind.OutputHat:
							json.WriteString("output", layout.Outputs[held.Output]);
							json.WriteNumber("hat", held.Hat.Hat);
							json.WriteString("direction", held.Hat.Direction.ToString());
							break;
						case HeldControlKind.Key:
							json.WritePropertyName("key");
							Write(json, new Key(held.Number));
							break;
						default:
							json.WritePropertyName("mouseButton");
							new MouseButtonJsonConverter().Write(json, new(held.Number), _NoOptions);
							break;
					}

					json.WriteEndObject();
				}

				json.WriteEndArray();
			}

			if (!route.Parts.IsEmpty)
			{
				json.WriteStartArray("parts");
				foreach (var part in routes.Parts)
				{
					json.WriteStartObject();
					json.WriteString("target", route.Parts[part.Index]);
					json.WriteBoolean("active", part.Active);
					Number("scaled", part.Scaled);
					Number("modified", part.Modified);
					Number("output", part.Output);
					json.WriteEndObject();
				}

				json.WriteEndArray();
			}

			json.WriteEndObject();
		}

		json.WriteEndArray();
		return;

		void Number(string name, double? value)
		{
			if (value is { } number)
			{
				json.WriteNumber(name, number);
			}
			else
			{
				json.WriteNull(name);
			}
		}
	}

	private static void Write(Utf8JsonWriter json, Key key) => new KeyJsonConverter().Write(json, key, _NoOptions);

	private void Write(Utf8JsonWriter json, LiveLayout layout, LiveControlsReader controls)
	{
		var values = new Dictionary<int, ControlSample>();
		while (controls.MoveNext())
		{
			values.Add(controls.Index, controls.Sample);
		}

		json.WriteNumber("revision", layout.Revision);
		json.WriteNumber("t", Math.Round(controls.Milliseconds, 1));
		json.WriteBoolean("full", controls.IsFull);
		var changed = new HashSet<int>();
		for (var group = 0; group < layout.GroupCount; group++)
		{
			var isOther = controls.IsAvailable(group) ? _Available.Add(group) : _Available.Remove(group);
			if (isOther || controls.IsFull || values.Keys.Any(entry => layout.Entries[entry].Group == group))
			{
				changed.Add(group);
			}
		}

		var isAvailable = Enumerable.Range(0, layout.GroupCount).Select(group => _Available.Contains(group)).ToArray();
		json.WriteStartArray("devices");
		for (var group = 0; group < layout.Devices.Length; group++)
		{
			if (!changed.Contains(group))
			{
				continue;
			}

			json.WriteStartObject();
			json.WriteString("device", layout.Devices[group].Id);
			json.WriteBoolean("available", isAvailable[group]);
			List("axes", group, RuntimeControlKind.Axis);
			List("buttons", group, RuntimeControlKind.Button);
			if (!layout.Devices[group].Hats.IsEmpty)
			{
				List("hats", group, RuntimeControlKind.Hat);
			}

			json.WriteEndObject();
		}

		json.WriteEndArray();
		if (changed.Contains(layout.MouseGroup))
		{
			json.WriteStartObject("mouse");
			json.WriteBoolean("available", isAvailable[layout.MouseGroup]);
			List("axes", layout.MouseGroup, RuntimeControlKind.MouseAxis);
			List("buttons", layout.MouseGroup, RuntimeControlKind.MouseButton);
			json.WriteEndObject();
		}

		if (changed.Contains(layout.KeyboardGroup))
		{
			json.WriteStartObject("keyboard");
			json.WriteBoolean("available", isAvailable[layout.KeyboardGroup]);
			List("keys", layout.KeyboardGroup, RuntimeControlKind.Key);
			json.WriteEndObject();
		}

		var computed = values.Where(value => layout.Entries[value.Key].Kind is RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedButton).ToArray();
		if (computed.Length > 0)
		{
			json.WriteStartArray("computed");
			foreach (var (entry, sample) in computed)
			{
				var source = layout.Computed[layout.Entries[entry].Number];
				json.WriteStartObject();
				json.WriteString("source", source.Source);
				json.WriteBoolean("available", sample.IsAvailable);
				if (sample.IsAvailable && source.IsAxis)
				{
					json.WriteNumber("value", sample.Position);
				}
				else if (sample.IsAvailable)
				{
					json.WriteBoolean("pressed", sample.Value != 0);
				}

				json.WriteEndObject();
			}

			json.WriteEndArray();
		}

		var programs = values.Where(value => layout.Entries[value.Key].Kind == RuntimeControlKind.Condition).ToArray();
		if (programs.Length > 0)
		{
			json.WriteStartArray("programs");
			foreach (var (entry, sample) in programs)
			{
				var program = layout.Programs[layout.Entries[entry].Number];
				json.WriteStartObject();
				json.WriteString("program", program.Program);
				json.WriteString("condition", program.Condition.ToString().ToLowerInvariant());
				json.WriteBoolean("active", sample.Value != 0);
				json.WriteEndObject();
			}

			json.WriteEndArray();
		}

		return;

		void List(string name, int group, RuntimeControlKind kind)
		{
			json.WriteStartArray(name);
			foreach (var (place, sample) in values)
			{
				var entry = layout.Entries[place];
				if (entry.Group != group || entry.Kind != kind)
				{
					continue;
				}

				json.WriteStartObject();
				switch (kind)
				{
					case RuntimeControlKind.Axis:
						json.WriteString("axis", ControlNames.Of((Axis)entry.Number));
						if (sample.IsAvailable)
						{
							json.WriteNumber("raw", sample.Value);
							json.WriteNumber("rawMin", sample.Min);
							json.WriteNumber("rawMax", sample.Max);
						}
						else
						{
							json.WriteNull("raw");
						}

						break;
					case RuntimeControlKind.MouseAxis:
						json.WriteString("axis", ControlNames.Of((MouseAxis)entry.Number));
						json.WriteNumber("raw", sample.Value);
						break;
					case RuntimeControlKind.Hat:
						json.WriteNumber("hat", entry.Number);
						json.WriteString("direction", JoystickControls.HatDirectionOf(sample.Value) is { } direction ? JsonNamingPolicy.CamelCase.ConvertName(direction.ToString()) : null);
						break;
					default:
						if (kind == RuntimeControlKind.Button)
						{
							json.WriteNumber("button", entry.Number);
						}
						else if (kind == RuntimeControlKind.MouseButton)
						{
							json.WritePropertyName("button");
							new MouseButtonJsonConverter().Write(json, new(entry.Number), _NoOptions);
						}
						else
						{
							json.WritePropertyName("key");
							Write(json, layout.Keys[entry.Number]);
						}

						json.WriteBoolean("pressed", sample.Value != 0);
						break;
				}

				json.WriteEndObject();
			}

			json.WriteEndArray();
		}
	}
}

/// <summary>The controls without a reporter around them.</summary>
internal sealed class LiveControlsText(TelemetryControls controls)
{
	private readonly LiveMessageWriter _Writer = new();
	private readonly List<string> _Texts = [];

	private readonly LiveLayout _Layout = new()
	{
		Number = 1, Profile = "test", Devices = controls.Joysticks, MouseAxes = controls.MouseAxes, MouseButtons = controls.MouseButtons,
		Keys = controls.Keys, Computed = controls.Computed, Programs = controls.Programs,
	};

	private LiveText? _Reader;

	/// <summary>The message with what has changed since the last call.</summary>
	public string Next()
	{
		if (_Reader is null)
		{
			_Reader = new(_Texts.Add);
			_Writer.WriteLayout(_Layout);
			_Reader.Add(_Writer.Written);
		}

		controls.Write(_Writer, _Layout, 1.0);
		controls.Keep();
		_Reader.Add(_Writer.Written);
		return _Texts[^1];
	}
}

/// <summary>For the tests that read live messages as text.</summary>
internal static class LiveTextExtensions
{
	/// <inheritdoc cref="LiveText.Subscribe"/>
	public static void Subscribe(this IProfileTelemetry telemetry, object receiver, string profileId, ImmutableArray<string> routes, int maxHz, Action<string> send,
		bool controls = false) => LiveText.Subscribe(telemetry, receiver, profileId, routes, maxHz, send, controls);

	/// <summary>Gives the messages of a running profile as text.</summary>
	public static TelemetryReporter ReportAsText<TInputDevice, TOutputDevice>(this ProfileRuntime<TInputDevice, TOutputDevice> profile, Action<string> add)
		where TInputDevice : JoystickDevice where TOutputDevice : OutputDevice => profile.ReportTo(new LiveText(add).Add);
}
