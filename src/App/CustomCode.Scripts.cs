using SharpSticks.Profiles;

namespace SharpSticks.App;

// Extensions whose code comes from a script.
internal sealed partial class CustomCode
{
	/// <summary>In the folder of a solution: whether it is a copy, and the path of the script.</summary>
	private const string ScriptFile = ".sharpsticks-script";

	private const string Copied = "copy";
	private const string Packed = "pack";

	public CodeSolution CreateFrom(string id, ScriptClasses script, bool isCopy) =>
		Create(id, () => [..CustomCodeTemplate.ScriptFiles(id, version, script, isCopy), (ScriptFile, $"{(isCopy ? Copied : Packed)}\n{script.Path}\n")]);

	public void TakeScript(CodeSolution solution, ScriptClasses script) => Try(() =>
	{
		foreach (var (name, text) in CustomCodeTemplate.CodeOf(solution.Id, script, isCopy: false))
		{
			SafeWrite.Replace(Path.Combine(solution.Folder, name), text);
		}

		return true;
	});

	private static PackedScript? ScriptOf(string folder, string id)
	{
		var file = Path.Combine(folder, ScriptFile);
		if (!File.Exists(file) || File.ReadAllLines(file) is not [var kind, { Length: > 0 } path, ..])
		{
			return null;
		}

		return new() { Path = path, IsCopy = kind == Copied, State = kind == Copied ? ScriptState.Same : State() };

		ScriptState State()
		{
			try
			{
				return !File.Exists(path) ? ScriptState.Missing : ScriptClasses.Read(path, File.ReadAllText(path)) is { } script
					&& CustomCodeTemplate.CodeOf(id, script, isCopy: false).Any(part => Path.Combine(folder, part.Name) is var known
						&& (!File.Exists(known) || File.ReadAllText(known).ReplaceLineEndings() != part.Text)) ? ScriptState.Changed : ScriptState.Same;
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// Its editor may be saving it right now.
				return ScriptState.Same;
			}
		}
	}
}
