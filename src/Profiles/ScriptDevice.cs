using System.Text;

namespace SharpSticks.Profiles;

/// <summary>A device of a script with the inputs, zones and outputs that something uses, as <c>LeftStick.Axes.BrakeLever</c>.</summary>
internal sealed class ScriptDevice
{
	public const string Axes = nameof(Axes);
	public const string Buttons = nameof(Buttons);
	public const string Hats = nameof(Hats);
	public const string Zones = nameof(Zones);

	private readonly (string Name, ScriptNames Names, List<(string Name, string Expression)> Controls)[] _Groups = [(Axes, new(), []), (Buttons, new(), []), (Hats, new(), []), (Zones, new(), [])];

	/// <summary>The axes that have zones, by what the routes call them: their place among the axes, and their variable while the zones are made.</summary>
	private readonly Dictionary<string, (int Index, string Variable)> _Zoned = [];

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

	/// <summary>A zone on one of the axes.</summary>
	/// <param name="axis">What the routes call the axis.</param>
	/// <param name="name">What the zone is called.</param>
	/// <param name="ofAxis">What comes after the axis.</param>
	/// <param name="variables">All variables of the script.</param>
	/// <returns>What the routes call the zone.</returns>
	public string AddZone(string axis, string name, string ofAxis, ScriptNames variables)
	{
		if (!_Zoned.TryGetValue(axis, out var zoned))
		{
			var member = axis[(axis.LastIndexOf('.') + 1)..];
			_Zoned[axis] = zoned = (_Groups[0].Controls.FindIndex(control => control.Name == member), variables.Unique(member, "axis"));
		}

		return Add(Zones, name, zoned.Variable + ofAxis);
	}

	/// <summary>
	/// The device with its inputs. One without any stays as it is. An axis that has zones gets a variable first, so that its zones are
	/// on the axis with all its settings.
	/// </summary>
	public string Bound()
	{
		if (!HasControls)
		{
			return Inner;
		}

		(int Index, string Variable, string Expression)[] zoned = [.._Zoned.Values.OrderBy(static axis => axis.Index).Select(axis => (axis.Index, axis.Variable, _Groups[0].Controls[axis.Index].Expression))];
		var bound = Tuple(_Groups.Where(static group => group.Controls.Count > 0)
			.Select(group => $"{group.Name}: {Group([..group.Controls.Select((control, index) => group.Name == Axes && Array.Find(zoned, axis => axis.Index == index) is { Variable: { } variable } ? (control.Name, variable) : control)])}")
			.Prepend($"Self: {Inner}"));
		var (axes, names) = zoned switch
		{
			[] => (null, null),
			[var single] => (single.Expression, single.Variable),
			_ => (Tuple(zoned.Select(static axis => axis.Expression)), $"({string.Join(", ", zoned.Select(static axis => axis.Variable))})"),
		};
		return axes is null ? bound : $"{axes} switch\n{{\n\tvar {names} => {bound.Replace("\n", "\n\t")},\n}}";
	}

	/// <summary>A tuple needs two parts. A single one is an object without a class.</summary>
	public static string Group(List<(string Name, string Expression)> controls) => controls is [var (name, expression)]
		? $"new\n{{\n\t{name} = {expression.Replace("\n", "\n\t")},\n}}"
		: Tuple(controls.Select(static control => $"{control.Name}: {control.Expression}"));

	public static string Tuple(IEnumerable<string> parts) => $"(\n\t{string.Join(",\n", parts).Replace("\n", "\n\t")}\n)";
}
