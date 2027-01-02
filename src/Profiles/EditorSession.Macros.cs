using System.Text.Json;

namespace SharpSticks.Profiles;

// What the steps of macros can choose on this PC, and which programs they may start.
public sealed partial class EditorSession
{
	private string? Macros(string type, JsonElement root, long? id) => type switch
	{
		"macros.offers" => GetMacroOffers(id),
		"programs.get" => GetPrograms(root, id),
		"programs.set" => SetProgram(root, id),
		_ => null,
	};

	private string GetMacroOffers(long? id)
	{
		var sounds = Services.Sounds?.List() ?? [];
		IReadOnlyList<string> voices = [];
		try
		{
			voices = Services.Voices?.Invoke() ?? [];
		}
		catch (Exception exception) when (exception is not OutOfMemoryException)
		{
			// A PC whose speech is broken has no voices to choose, and everything else works.
		}

		return Reply(id, json =>
		{
			WriteTexts(json, "sounds", sounds);
			WriteTexts(json, "voices", voices);
		});

		static void WriteTexts(Utf8JsonWriter json, string name, IEnumerable<string> texts)
		{
			json.WriteStartArray(name);
			foreach (var text in texts)
			{
				json.WriteStringValue(text);
			}

			json.WriteEndArray();
		}
	}

	/// <summary>
	/// <c>programs</c> are the commands of <c>profile</c>. The answer has one word for each: <c>allowed</c>, <c>refused</c>, or <c>asked</c>
	/// for one that nobody has said anything about.
	/// </summary>
	private string GetPrograms(JsonElement root, long? id)
	{
		if (Services.Permissions is not { } permissions)
		{
			return Error(id, "programs.unavailable", "Programs can’t be allowed from here.");
		}

		var profile = Text(root, "profile") ?? throw Invalid("programs.get needs a profile.");
		if (!root.TryGetProperty("programs", out var given) || given.ValueKind != JsonValueKind.Array)
		{
			throw Invalid("programs.get needs programs.");
		}

		bool?[] answers = [..given.EnumerateArray().Select(command => permissions.Find(CommandOf(command, profile)))];
		return Reply(id, json =>
		{
			json.WriteStartArray("answers");
			foreach (var answer in answers)
			{
				json.WriteStringValue(answer switch { true => "allowed", false => "refused", null => "asked" });
			}

			json.WriteEndArray();
		});
	}

	/// <summary>Only for what the user has clicked at a question that shows the whole command.</summary>
	private string SetProgram(JsonElement root, long? id)
	{
		if (Services.Permissions is not { } permissions)
		{
			return Error(id, "programs.unavailable", "Programs can’t be allowed from here.");
		}

		if (!root.TryGetProperty("allowed", out var allowed) || allowed.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
		{
			throw Invalid("programs.set needs allowed.");
		}

		permissions.Set(CommandOf(root, Text(root, "profile") ?? throw Invalid("programs.set needs a profile.")) with { IsAllowed = allowed.GetBoolean() });
		return Reply(id, static _ => { });
	}

	private static ProgramPermission CommandOf(JsonElement element, string profile) => ProgramPermission.Of(profile, new StartProgramDto
	{
		Program = Text(element, "program") ?? throw Invalid("A command needs a program."), Arguments = Text(element, "arguments"), WorkingFolder = Text(element, "workingFolder"),
	});
}
