using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What this PC lets a profile do with a program.</summary>
public enum ProgramAnswer
{
	/// <summary>The app hasn't said it yet, or can't.</summary>
	Unknown,

	/// <summary>The user hasn't decided yet.</summary>
	Open,
	Allowed,
	Refused,
}

/// <summary>
/// What the page asks the app for the steps of macros: the sounds and voices of this PC, and whether the programs of the profile may be started.
/// </summary>
public sealed class MacroCalls
{
	private readonly Workspace _Work;
	private readonly Dictionary<ProgramPermission, ProgramAnswer> _Answers = [];
	private ProfileDocument? _Followed;
	private int _Questions;
	private bool _CanAllow = true;

	/// <param name="host">The app.</param>
	/// <param name="work">The profile.</param>
	public MacroCalls(HostConnection host, Workspace work)
	{
		(Host, _Work) = (host, work);
		work.Changed += Follow;
		host.On("defaults.changed", TakeDefaults);
	}

	public HostConnection Host { get; }

	/// <summary>The names of the sounds on this PC.</summary>
	public ImmutableArray<string> Sounds { get; private set; } = [];

	/// <summary>Empty on a PC without speech.</summary>
	public ImmutableArray<string> Voices { get; private set; } = [];

	/// <summary>The app has said what there is. Until then nobody can say that something is missing.</summary>
	public bool IsKnown { get; private set; }

	/// <summary>What counts for all profiles of this PC.</summary>
	public ImmutableArray<DefaultSettingsDto> DefaultsOfThisPc { get; private set; } = [];

	/// <summary>The programs that the profile starts, as it is now, each once.</summary>
	public ImmutableArray<ProgramPermission> Commands { get; private set; } = [];

	/// <summary>Those that nobody has allowed or refused yet.</summary>
	public ImmutableArray<ProgramPermission> Waiting => [..Commands.Where(command => AnswerTo(command) == ProgramAnswer.Open)];

	public ProgramAnswer AnswerTo(ProgramPermission command) => _Answers.GetValueOrDefault(command);

	public bool HasSound(string file) => Sounds.Contains(file, StringComparer.OrdinalIgnoreCase);

	/// <summary>The step names a sound that isn't on this PC. False as long as nobody knows.</summary>
	public bool Lacks(PlaySoundDto step) => IsKnown && step.File.Length > 0 && !HasSound(step.File);

	/// <summary>What the route plays that isn't on this PC, as a sentence. Null if nothing is missing.</summary>
	public string? Missing(MacroRouteDto route)
	{
		string[] files = [..route.OnPress.OrEmpty().Concat(route.OnRelease.OrEmpty()).OfType<PlaySoundDto>().Where(Lacks).Select(static step => step.File).Distinct(StringComparer.OrdinalIgnoreCase)];
		return files.Length == 0 ? null : $"{string.Join(", ", files)} {(files.Length == 1 ? "isn’t" : "aren’t")} on this PC. All else works.";
	}

	public void AddSound(string file)
	{
		if (!HasSound(file))
		{
			Sounds = [..Sounds.Append(file).Order(StringComparer.CurrentCultureIgnoreCase)];
			_Work.Redraw();
		}
	}

	public async Task LoadAsync()
	{
		if (await AskAsync("macros.offers") is { } offers)
		{
			(Sounds, Voices, IsKnown) = (Texts(offers, "sounds"), Texts(offers, "voices"), true);
			_Work.Redraw();
		}

		if (await AskAsync("defaults.get") is { } defaults)
		{
			TakeDefaults(defaults);
		}

		Follow();
	}

	/// <summary>Only for what the user has clicked at a question that shows the whole command.</summary>
	/// <exception cref="HostException">It isn't stored.</exception>
	public async Task AnswerAsync(ProgramPermission command, bool isAllowed)
	{
		await Host.AskAsync("programs.set", json =>
		{
			json.WriteString("profile", command.Profile);
			Write(json, command);
			json.WriteBoolean("allowed", isAllowed);
		});
		_Answers[command] = isAllowed ? ProgramAnswer.Allowed : ProgramAnswer.Refused;
		_Work.Redraw();
	}

	private void Follow()
	{
		if (ReferenceEquals(_Followed, _Work.Document))
		{
			return;
		}

		_Followed = _Work.Document;
		Commands = ProgramPermission.In(_Work.Document);
		if (_CanAllow && Commands.Any(command => !_Answers.ContainsKey(command)))
		{
			_ = AskAboutProgramsAsync(Commands);
		}
	}

	private async Task AskAboutProgramsAsync(ImmutableArray<ProgramPermission> commands)
	{
		var question = ++_Questions;
		try
		{
			var reply = await Host.AskAsync("programs.get", json =>
			{
				json.WriteString("profile", commands[0].Profile);
				json.WriteStartArray("programs");
				foreach (var command in commands)
				{
					json.WriteStartObject();
					Write(json, command);
					json.WriteEndObject();
				}

				json.WriteEndArray();
			});
			if (question != _Questions)
			{
				return;
			}

			foreach (var (command, answer) in commands.Zip(Texts(reply, "answers")))
			{
				_Answers[command] = answer switch { "allowed" => ProgramAnswer.Allowed, "refused" => ProgramAnswer.Refused, _ => ProgramAnswer.Open };
			}

			_Work.Redraw();
		}
		catch (HostException exception)
		{
			// An app without this part starts no programs either.
			_CanAllow = exception.Code is not ("programs.unavailable" or "request.unknown");
		}
		catch (Exception exception) when (IsClosed(exception))
		{
			// The page says that the connection is gone.
		}
	}

	private async Task<JsonElement?> AskAsync(string type)
	{
		try
		{
			return await Host.AskAsync(type);
		}
		catch (HostException)
		{
			// An older app. What it doesn't know isn't offered.
			return null;
		}
		catch (Exception exception) when (IsClosed(exception))
		{
			return null;
		}
	}

	private void TakeDefaults(JsonElement message)
	{
		try
		{
			DefaultsOfThisPc = DefaultsFile.Parse(message.GetProperty("defaults").GetRawText()).Defaults.OrEmpty();
			_Work.Redraw();
		}
		catch (JsonException)
		{
			// From a later version. The usual values are shown then.
		}
	}

	private static void Write(Utf8JsonWriter json, ProgramPermission command)
	{
		json.WriteString("program", command.Program);
		json.WriteString("arguments", command.Arguments);
		json.WriteString("workingFolder", command.WorkingFolder);
	}

	private static ImmutableArray<string> Texts(JsonElement reply, string name) => [..reply.GetProperty(name).EnumerateArray().Select(static text => text.GetString()!)];

	private static bool IsClosed(Exception exception) => exception is System.Net.WebSockets.WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException;
}

/// <summary>The times of a macro that says nothing itself: those of its named settings, its mode, the profile or this PC.</summary>
internal static class MacroTimesThatApply
{
	/// <summary>How long a macro waits before it starts again.</summary>
	public static double PauseMs(Workspace work, MacroRouteDto route)
	{
		var document = work.Document;
		return Of(Named(document, route.Repeat?.Settings)) ?? OfMode(document, route.Layer) ?? Of(document, document.Defaults) ?? Of(document, work.Calls?.DefaultsOfThisPc) ?? new MacroTimes().PauseMs;
	}

	private static double? OfMode(ProfileDocument document, string? layer)
	{
		// A profile with modes in a circle can't run, but it can be open here.
		var layers = document.Layers.OrEmpty();
		for (var left = layers.Length; layer is not null && left >= 0 && ModeTree.Find(layers, layer) is { } mode; left--)
		{
			if (Of(document, mode.Defaults) is { } pause)
			{
				return pause;
			}

			layer = ModeTree.ParentId(mode);
		}

		return null;
	}

	private static double? Of(ProfileDocument document, ImmutableArray<DefaultSettingsDto>? defaults) =>
		defaults.OrEmpty().FirstOrDefault(static one => one.IsFor(SharedSettingTypes.Macros, null)) is { } macros ? Of(macros.Values) ?? Of(Named(document, macros.Named)) : null;

	private static JsonObject? Named(ProfileDocument document, string? id) => id is null ? null : document.NamedSettings?.GetValueOrDefault(id)?.Values;
	private static double? Of(JsonObject? values) => values?["pauseMs"] is JsonValue value && value.TryGetValue<double>(out var pause) ? pause : null;
}
