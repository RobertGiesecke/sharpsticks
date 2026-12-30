using System.Text;

namespace SharpSticks.Profiles;

/// <summary>A device of a script with the inputs or outputs that something uses, as <c>LeftStick.Axes.BrakeLever</c>.</summary>
internal sealed class ScriptDevice
{
	public const string Axes = nameof(Axes);
	public const string Buttons = nameof(Buttons);
	public const string Hats = nameof(Hats);

	private readonly (string Name, ScriptNames Names, List<(string Name, string Expression)> Controls)[] _Groups = [(Axes, new(), []), (Buttons, new(), []), (Hats, new(), [])];

	public required string Variable { get; init; }

	/// <summary>Its variable while its inputs are bound.</summary>
	public string Inner { get; set; } = "";

	public bool HasControls => _Groups.Any(static group => group.Controls.Count > 0);

	/// <summary>
	/// The device itself. Whether it is in a tuple shows only when everything is written, so there are marks around it that
	/// no text of a profile can have. <see cref="WriteSelf"/> replaces it.
	/// </summary>
	public string Self => $"\0{Variable}\0";

	public StringBuilder WriteSelf(StringBuilder script) => script.Replace(Self, HasControls ? Variable + ".Self" : Variable);

	/// <returns>What the routes call it.</returns>
	public string Add(string group, string name, string expression)
	{
		var (_, names, controls) = _Groups.First(entry => entry.Name == group);
		var unique = names.Member(name, group[..^1]);
		controls.Add((unique, expression));
		return $"{Variable}.{group}.{unique}";
	}

	/// <summary>The device with its inputs. One without any stays as it is.</summary>
	public string Bound() => !HasControls ? Inner : Tuple(_Groups.Where(static group => group.Controls.Count > 0)
		.Select(static group => $"{group.Name}: {Group(group.Controls)}").Prepend($"Self: {Inner}"));

	/// <summary>A tuple needs two parts. A single one is an object without a class.</summary>
	private static string Group(List<(string Name, string Expression)> controls) => controls is [var (name, expression)]
		? $"new\n{{\n\t{name} = {expression},\n}}"
		: Tuple(controls.Select(static control => $"{control.Name}: {control.Expression}"));

	public static string Tuple(IEnumerable<string> parts) => $"(\n\t{string.Join(",\n", parts).Replace("\n", "\n\t")}\n)";
}
