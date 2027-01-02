using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>The solutions with the user's own code. Each of them makes one package.</summary>
public interface ICustomCode
{
	/// <summary>The programs found on this PC that can open a solution, the last choice first.</summary>
	ImmutableArray<CodeProgram> Programs();

	/// <summary>All solutions, as they are now.</summary>
	/// <exception cref="ProfileException">The folders can't be read.</exception>
	ImmutableArray<CodeSolution> Solutions();

	/// <summary>An id that can be used, such as <c>YourName.SharpSticks.InTheBlack</c>.</summary>
	/// <param name="name">Free text, such as the name of a profile. Null for any.</param>
	string Suggest(string? name);

	/// <summary>Why no new extension can have this id, in words for the user. Null if it can.</summary>
	string? WhyNot(string id);

	/// <summary>Creates a solution. Its code may run on this PC without a question.</summary>
	/// <exception cref="ProfileException">The id can't be used, or the folder can't be written.</exception>
	CodeSolution Create(string id);

	/// <summary>Why no class can be added with this name, in words for the user. Null if it can.</summary>
	/// <param name="folder">Of one of the <see cref="Solutions"/>. Null for one that is still to be created.</param>
	/// <param name="kind">What the class is.</param>
	/// <param name="name">Free text: "soft centre" becomes the class SoftCentre.</param>
	/// <exception cref="ProfileException">The code can't be read.</exception>
	string? WhyNotClass(string? folder, CustomClassKind kind, string name);

	/// <summary>Adds a class that works as it is, and a test for it.</summary>
	/// <returns>The file of the class.</returns>
	/// <exception cref="ProfileException">The name can't be used, or the files can't be written.</exception>
	CustomCodePlace AddClass(string folder, CustomClassKind kind, string name);

	/// <summary>Creates a solution with the types that a script declares.</summary>
	/// <param name="isCopy">The user takes the code over. Otherwise the script stays the source of it.</param>
	/// <exception cref="ProfileException">As for <see cref="Create"/>.</exception>
	CodeSolution CreateFrom(string id, ScriptClasses script, bool isCopy);

	/// <summary>Writes the script's types into its solution again.</summary>
	/// <exception cref="ProfileException">The folder can't be written.</exception>
	void TakeScript(CodeSolution solution, ScriptClasses script);

	/// <summary>The user lets this code run on this PC, though the app hasn't created the folder.</summary>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	void Trust(string id, string folder);

	/// <summary>Gives a solution from before they were packages an id. That is also the user's consent to it.</summary>
	/// <returns>What it is now.</returns>
	/// <exception cref="ProfileException">The id can't be used, or the project can't be written.</exception>
	CodeSolution Convert(string folder, string id);

	/// <summary>The last step of <see cref="Convert"/>.</summary>
	/// <param name="solution">What it has returned.</param>
	/// <param name="restore">Null if all went well. Else the text of <see cref="ReadProject"/> from before, to undo it.</param>
	/// <exception cref="ProfileException">A file can't be written.</exception>
	void FinishConversion(CodeSolution solution, string? restore);

	/// <summary>The text of the project that makes the package.</summary>
	/// <exception cref="ProfileException">It can't be read.</exception>
	string ReadProject(string folder);

	/// <summary>Sets our packages in the solution to the version of this app.</summary>
	/// <exception cref="ProfileException">A file can't be written.</exception>
	void KeepVersions(string folder);

	/// <param name="folder">Of one of the <see cref="Solutions"/>.</param>
	/// <param name="program">The id of one of <see cref="Programs"/>.</param>
	/// <param name="place">A file to show in it. Programs that can't do that open only the solution.</param>
	/// <returns>The place, if the program couldn't be told the line: the path of the file and the line. Otherwise null.</returns>
	/// <exception cref="ProfileException">There is no such program or file, or it doesn't start.</exception>
	string? Open(string folder, string program, CustomCodePlace? place = null);
}

/// <summary>A folder with the user's code for one package.</summary>
public sealed record CodeSolution
{
	public required string Folder { get; init; }

	/// <summary>The id of the package. For an old one only what it could be.</summary>
	public required string Id { get; init; }

	/// <summary>The version that the project has.</summary>
	public required string Version { get; init; }

	/// <summary>The app has created it, or the user was asked.</summary>
	public bool IsTrusted { get; init; }

	/// <summary>The script that its code came from. Null for most.</summary>
	public PackedScript? Script { get; init; }

	/// <summary>It is from before solutions were packages, and needs <see cref="ICustomCode.Convert"/>.</summary>
	public bool IsOld { get; init; }

	/// <summary>The profile that an old one was made for. Null if it was for all.</summary>
	public string? OldOwner { get; init; }
}

/// <summary>What a class of the user's code adds to profiles.</summary>
public enum CustomClassKind
{
	Modifier,
	MacroAction,

	/// <summary>A computed source that is an axis.</summary>
	AxisSource,

	/// <summary>A computed source that is a button.</summary>
	ButtonSource,

	/// <summary>Something that can be pressed.</summary>
	Output,

	/// <summary>Something that shows a value, such as a light with a color.</summary>
	ValueOutput,
}

public sealed record CustomCodePlace
{
	/// <summary>Relative to the folder of all solutions, as in <see cref="CustomBuildError.File"/>.</summary>
	public required string File { get; init; }

	/// <summary>From 1.</summary>
	public int? Line { get; init; }
}

public sealed record CodeProgram
{
	public required string Id { get; init; }
	public required string Name { get; init; }
}

// The user's own code (app design, "Custom code"). The page names an extension and a program from the list,
// never a command, and as a path only that of an existing file in that code.
public sealed partial class EditorSession
{
	private string? Custom(string type, JsonElement root, long? id)
	{
		if (type is not ("custom.get" or "custom.open"))
		{
			return Importers(type, root, id) ?? Extensions(type, root, id);
		}

		if (Services.Custom is not { } custom)
		{
			return Error(id, "custom.unavailable", "Your own code can’t be opened from here.");
		}

		return type == "custom.get" ? GetCustom(custom, root, id) : OpenCustom(custom, root, id);
	}

	/// <summary>With <c>profile</c>, it also says whether that profile has code of its own. Creates nothing.</summary>
	private string GetCustom(ICustomCode custom, JsonElement root, long? id)
	{
		var profileId = Text(root, "profile");
		if (profileId is not null && NameOf(profileId) is null)
		{
			return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
		}

		var global = FirstSolution(custom, null);
		var own = profileId is null ? null : FirstSolution(custom, profileId);
		var programs = custom.Programs();
		return Reply(id, json =>
		{
			// Null for one that isn't there yet.
			json.WriteStartObject("folders");
			json.WriteString("global", global?.Folder);
			json.WriteString("profile", own?.Folder);
			json.WriteEndObject();
			WritePrograms(json, programs);
		});
	}

	private static void WritePrograms(Utf8JsonWriter json, ImmutableArray<CodeProgram> programs)
	{
		json.WriteStartArray("programs");
		foreach (var program in programs)
		{
			json.WriteStartObject();
			json.WriteString("id", program.Id);
			json.WriteString("name", program.Name);
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	/// <summary>The first extension with code here that all profiles get, or that this one has in its list.</summary>
	private CodeSolution? FirstSolution(ICustomCode custom, string? profileId)
	{
		var packages = profileId is null ? GlobalPackages() : Current(profileId, BranchShown(profileId)).Document.Packages.OrEmpty();
		var solutions = custom.Solutions();
		return packages.Select(package => solutions.FirstOrDefault(solution => !solution.IsOld && package.Is(solution.Id))).FirstOrDefault(static solution => solution is not null);
	}

	/// <summary>Names the code by its <c>package</c>, or by a <c>file</c> in it.</summary>
	private string OpenCustom(ICustomCode custom, JsonElement root, long? id)
	{
		CustomCodePlace? place = null;
		if (Text(root, "file") is { } file)
		{
			place = new() { File = file, Line = root.TryGetProperty("line", out var line) && line.ValueKind == JsonValueKind.Number && line.TryGetInt32(out var number) && number > 0 ? number : null };
		}

		var program = Program(custom, root);
		CodeSolution found;
		if (place is not null)
		{
			var folder = place.File.Split('/', '\\')[0];
			found = custom.Solutions().FirstOrDefault(solution => ProfileIds.Comparer.Equals(Path.GetFileName(solution.Folder), folder))
			        ?? throw Refused("custom.file", $"The file {place.File} was not found in your code.");
		}
		else
		{
			var packageId = PackageId(root);
			found = SolutionOf(custom, packageId) ?? throw Refused("extension.unknown", $"There is no code for '{packageId}' on this PC.");
		}

		var untold = custom.Open(found.Folder, program, place);
		return Reply(id, json =>
		{
			json.WriteString("folder", found.Folder);
			if (untold is not null)
			{
				// The user has to go there, so the page puts it on the clipboard.
				json.WriteString("place", untold);
			}
		});
	}

	/// <summary>The program that the request names with <c>with</c>.</summary>
	private static string Program(ICustomCode custom, JsonElement root) =>
		Text(root, "with") is { } program && custom.Programs().Any(known => known.Id == program)
			? program
			: throw Refused("custom.program", "This program was not found on this PC. Choose another one.");

	private static CodeSolution? SolutionOf(ICustomCode? custom, string packageId) =>
		custom?.Solutions().FirstOrDefault(solution => !solution.IsOld && ProfileIds.Comparer.Equals(solution.Id, packageId));

	private static ProfileException Refused(string code, string message) =>
		new(new ProfileProblem { Severity = ProblemSeverity.Error, Code = code, Path = string.Empty, Message = message });
}
