using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

// What is set for all profiles of this PC. A change counts at once, so there is no draft and no version of it.
public sealed partial class EditorSession
{
	private string? Defaults(string type, JsonElement root, long? id)
	{
		if (type is not ("defaults.get" or "defaults.set"))
		{
			return null;
		}

		if (Services.Defaults is not { } defaults)
		{
			return Error(id, "defaults.unavailable", "What counts for all profiles can’t be changed from here.");
		}

		// What is there before the first change is what later ones are compared with.
		Sessions.NoticeDefaults(store);
		if (type == "defaults.get")
		{
			var all = defaults.Read();
			return Reply(id, json => WriteDefaults(json, all, null));
		}

		var (of, package, setting) = (PathOf(root, "of"), Text(root, "package"), PathOf(root, "setting"));
		var value = root.TryGetProperty("value", out var given) ? given : default;
		if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
		{
			throw Refused("request.invalid", "A default is a number, a text or a choice.");
		}

		defaults.Change(all => all.With(of, package, setting, value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : JsonNode.Parse(value.GetRawText())));
		Sessions.NoticeDefaults(store);
		return Reply(id, static _ => { });
	}

	/// <summary>Null where there are none, and for a file that can't be read: the settings of the app say so.</summary>
	private StoredDefaults? DefaultsOfThisPc()
	{
		try
		{
			return Services.Defaults?.Read();
		}
		catch (ProfileException)
		{
			return null;
		}
	}

	private static void WriteDefaults(Utf8JsonWriter json, StoredDefaults? all, ProfileProblem? problem)
	{
		json.WritePropertyName("defaults");
		json.WriteRawValue(DefaultsFile.ToJson(all ?? StoredDefaults.Empty));
		json.WriteString("problem", problem?.Message);
	}

	/// <summary>Under the gate of the sessions.</summary>
	internal static void TellDefaults(EditorSessions sessions, StoredDefaults? all, ProfileProblem? problem)
	{
		var message = Message("defaults.changed", null, json => WriteDefaults(json, all, problem));
		foreach (var session in sessions.Others(null))
		{
			session.Push?.Invoke(message);
		}
	}
}
