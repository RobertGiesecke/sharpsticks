using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>A folder with packages that the user has added.</summary>
/// <param name="Path">Its whole path.</param>
/// <param name="Packages">How many are in it. Null if the folder isn't there, for example on a drive that is not connected.</param>
public sealed record PackageFolder(string Path, int? Packages);

/// <summary>A program on this PC that can open the user's code.</summary>
/// <param name="Id">The same as in <see cref="CodeProgram"/>.</param>
/// <param name="Name">For the user.</param>
/// <param name="Path">Empty for the default program of the system, and for the user's own command.</param>
public sealed record FoundProgram(string Id, string Name, string Path);

/// <summary>What is set for the app on this PC, as far as the settings page shows it.</summary>
public sealed record EditorSettings
{
	/// <summary>How many applied versions stay on each branch, beside those with a name or a note.</summary>
	public required int KeptApplied { get; init; }

	/// <summary>The same for those that the app keeps by itself.</summary>
	public required int KeptAutomatic { get; init; }

	/// <summary>The folder that the app has made for packages. It is always used.</summary>
	public required string OwnFolder { get; init; }

	public ImmutableArray<PackageFolder> Folders { get; init; } = [];

	/// <summary>A sound says that two profiles want to run and one has to be chosen.</summary>
	public bool PlaysSound { get; init; }

	/// <summary>The app asks nuget.org by itself for newer versions of the extensions that are from there.</summary>
	public bool LooksForNewer { get; init; }

	/// <summary>The editor says which extensions there are for the devices and games of a profile.</summary>
	public bool SuggestsExtensions { get; init; } = true;

	/// <summary>The packages that the user doesn't want to be suggested.</summary>
	public ImmutableArray<string> NotSuggested { get; init; } = [];

	/// <summary>The app starts when the user logs in. Null where the app can't say or set it, as in a run for the editor alone.</summary>
	public bool? StartsAtLogin { get; init; }

	/// <summary>
	/// Opens the user's code in a program that the app doesn't know: its whole path, then its arguments with {solution},
	/// {file} and {line}. Empty if there is none.
	/// </summary>
	public string CodeCommand { get; init; } = string.Empty;

	/// <summary>What opens the user's code, "own" for <see cref="CodeCommand"/>. Null for the program that was used last.</summary>
	public FoundProgram? CodeProgram { get; init; }

	/// <summary>Those to choose from. <see cref="CodeProgram"/> isn't among them if it is gone.</summary>
	public ImmutableArray<FoundProgram> CodePrograms { get; init; } = [];
}

/// <summary>Keeps the settings of the app.</summary>
public interface IEditorSettings
{
	EditorSettings Read();

	/// <param name="applied">Null leaves it as it is.</param>
	/// <param name="automatic">The same.</param>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	void KeepVersions(int? applied, int? automatic);

	/// <exception cref="ProfileException">It can't be stored.</exception>
	void PlaySound(bool isOn);

	/// <param name="isOn">See <see cref="EditorSettings.LooksForNewer"/>.</param>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	void LookForNewer(bool isOn);

	/// <summary>See <see cref="EditorSettings.SuggestsExtensions"/>. Asked often, so it is known without reading all of them.</summary>
	bool SuggestsExtensions { get; }

	/// <summary>See <see cref="EditorSettings.NotSuggested"/>. The same.</summary>
	ImmutableArray<string> NotSuggested { get; }

	/// <param name="isOn">See <see cref="EditorSettings.SuggestsExtensions"/>.</param>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	void SuggestExtensions(bool isOn);

	/// <param name="package">The id of a package.</param>
	/// <param name="isWanted">Whether it may be suggested.</param>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	void Suggest(string package, bool isWanted);

	/// <summary>The same as the entry in the menu of the app's icon.</summary>
	/// <exception cref="ProfileException">The system doesn't take it, or the app has no such setting here.</exception>
	void StartAtLogin(bool isOn);

	/// <param name="command">See <see cref="EditorSettings.CodeCommand"/>.</param>
	/// <exception cref="ProfileException">It doesn't start with a program that is there, or it can't be stored.</exception>
	void OpenCodeWith(string command);

	/// <summary>Looks for <see cref="EditorSettings.CodePrograms"/> all over this PC. Until then, only the usual places are known.</summary>
	void FindCodePrograms();

	/// <param name="id">Of one that is there, or empty for the program that was used last.</param>
	/// <exception cref="ProfileException">It isn't there, or it can't be stored.</exception>
	void ChooseCodeProgram(string id);

	/// <summary>Packages in this folder can be used from now on, without copying them.</summary>
	/// <exception cref="ProfileException">There is no such folder, or it can't be stored.</exception>
	void AddFolder(string path);

	/// <summary>The app forgets the folder. Nothing in it is touched.</summary>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	void RemoveFolder(string path);
}

public sealed partial class EditorSession
{
	private string? Settings(string type, JsonElement root, long? id)
	{
		if (!type.StartsWith("settings.", StringComparison.Ordinal))
		{
			return null;
		}

		if (Services.Settings is not { } settings)
		{
			return Error(id, "settings.unavailable", "The settings can’t be changed from here.");
		}

		switch (type)
		{
			case "settings.get":
				break;
			case "settings.versions":
				settings.KeepVersions(Limit("applied"), Limit("automatic"));
				break;
			case "settings.sound":
				settings.PlaySound(root.TryGetProperty("on", out var isOn) && isOn.ValueKind is JsonValueKind.True or JsonValueKind.False
					? isOn.GetBoolean()
					: throw Refused("request.invalid", "This request needs on, true or false."));
				break;
			case "settings.newer":
				settings.LookForNewer(root.TryGetProperty("on", out var looks) && looks.ValueKind is JsonValueKind.True or JsonValueKind.False
					? looks.GetBoolean()
					: throw Refused("request.invalid", "This request needs on, true or false."));
				// Whoever asks for the list again has it look, if it is time.
				TellExtensions();
				break;
			case "settings.suggest":
				settings.SuggestExtensions(root.TryGetProperty("on", out var suggests) && suggests.ValueKind is JsonValueKind.True or JsonValueKind.False
					? suggests.GetBoolean()
					: throw Refused("request.invalid", "This request needs on, true or false."));
				TellExtensions();
				break;
			case "settings.suggestAgain":
				settings.Suggest(PackageId(root), true);
				TellExtensions();
				break;
			case "settings.login":
				settings.StartAtLogin(root.TryGetProperty("on", out var atLogin) && atLogin.ValueKind is JsonValueKind.True or JsonValueKind.False
					? atLogin.GetBoolean()
					: throw Refused("request.invalid", "This request needs on, true or false."));
				break;
			case "settings.codeCommand":
				settings.OpenCodeWith(Text(root, "command") ?? throw Refused("request.invalid", "This request needs a command."));
				break;
			case "settings.findCodePrograms":
				settings.FindCodePrograms();
				break;
			case "settings.codeProgram":
				settings.ChooseCodeProgram(Text(root, "program") ?? throw Refused("request.invalid", "This request needs a program."));
				break;
			case "settings.addFolder":
				settings.AddFolder(Text(root, "path") ?? throw Refused("request.invalid", "This request needs a path."));
				// All pages have other packages to offer now.
				TellExtensions();
				break;
			case "settings.removeFolder":
				settings.RemoveFolder(Text(root, "path") ?? throw Refused("request.invalid", "This request needs a path."));
				TellExtensions();
				break;
			default:
				return null;
		}

		var now = settings.Read();
		return Reply(id, json =>
		{
			json.WriteNumber("applied", now.KeptApplied);
			json.WriteNumber("automatic", now.KeptAutomatic);
			json.WriteString("ownFolder", now.OwnFolder);
			json.WriteBoolean("sound", now.PlaysSound);
			json.WriteBoolean("newer", now.LooksForNewer);
			json.WriteBoolean("suggests", now.SuggestsExtensions);
			json.WriteStartArray("notSuggested");
			foreach (var package in now.NotSuggested)
			{
				json.WriteStringValue(package);
			}

			json.WriteEndArray();
			json.WriteBoolean("linux", Services.IsLinux);
			if (now.StartsAtLogin is { } startsAtLogin)
			{
				json.WriteBoolean("login", startsAtLogin);
			}

			json.WriteString("codeCommand", now.CodeCommand);
			if (now.CodeProgram is { } chosen)
			{
				json.WritePropertyName("codeProgram");
				Program(json, chosen);
			}

			json.WriteStartArray("codePrograms");
			foreach (var program in now.CodePrograms)
			{
				Program(json, program);
			}

			json.WriteEndArray();
			json.WriteStartArray("folders");
			foreach (var folder in now.Folders)
			{
				json.WriteStartObject();
				json.WriteString("path", folder.Path);
				if (folder.Packages is { } packages)
				{
					json.WriteNumber("packages", packages);
				}

				json.WriteEndObject();
			}

			json.WriteEndArray();
		});

		static void Program(Utf8JsonWriter json, FoundProgram program)
		{
			json.WriteStartObject();
			json.WriteString("id", program.Id);
			json.WriteString("name", program.Name);
			json.WriteString("path", program.Path);
			json.WriteEndObject();
		}

		int? Limit(string name) =>
			!root.TryGetProperty(name, out var given) ? null
			: given.ValueKind == JsonValueKind.Number && given.TryGetInt32(out var limit) && limit >= 1 ? limit
			: throw Refused("request.invalid", "At least one version stays.");
	}
}
