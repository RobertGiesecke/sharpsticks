using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SharpSticks.Profiles;

/// <summary>
/// Puts the free text of a profile into C# code. The result gets run, and a profile can come from somebody else, so no
/// text may end the place where it stands.
/// </summary>
internal sealed partial class ScriptNames
{
	// Also those that are only special in some places, and the names that every script has already.
	private static readonly HashSet<string> _Keywords =
	[
		"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal",
		"default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
		"foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object",
		"operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
		"sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked",
		"unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
		"await", "extension", "field", "file", "nameof", "partial", "record", "required", "scoped", "union", "value", "var", "when", "where", "with", "yield",
	];

	/// <summary>What the script itself says with a capital letter. A variable of that name would hide it.</summary>
	internal static readonly ImmutableArray<string> Types =
	[
		"Axis", "AxisDefault", "AxisMode", "AxisZoneTriggerMode", "BlockedAxisOutput", "DeclaredInputDevices", "DeclaredOutputDevices", "FineAxisOverflow", "Guid",
		"HatDirection", "Keyboard", "Layer", "LayerBlock", "MacroReentry", "MergeMode", "Mouse", "MouseAxis", "MouseAxisMode", "MouseDirection", "MouseScrollUnit",
		"NamedKey", "OperatingSystem", "OutputMouseButton", "ProcessEvents", "ScrollAxis", "ScrollDirection", "ScrollTarget", "TimeSpan", "WhenButtonPressedStateful",
		"ActivateLayer", "BuildAndRunAsConsole", "CycleLayers", "DeactivateLayer", "MoveMouse", "MoveMouseTo", "PressKey", "PressMouseButton", "ReleaseKey",
		"ReleaseMouseButton", "Scroll", "WaitFor", "MacroTimes", "SharedSettings", "TapTimes", "ZoneSettings",
	];

	// What a tuple or an object without a class has already.
	private static readonly HashSet<string> _Members = ["CompareTo", "Deconstruct", "Equals", "GetHashCode", "GetType", "MemberwiseClone", "ReferenceEquals", "Rest", "ToString"];

	private readonly HashSet<string> _Used = ["args", ..Types];

	/// <summary>No variable gets this name.</summary>
	public void Reserve(string name) => _Used.Add(name);

	/// <summary>A variable's name that no other one has.</summary>
	/// <param name="name">What it is made from.</param>
	/// <param name="fallback">What it is called, with a number, if no letter or digit is left.</param>
	public string Unique(string? name, string fallback)
	{
		var words = Words(name);
		return Free(words.Length > 0 ? char.ToLowerInvariant(words[0]) + words[1..] : null, fallback);
	}

	/// <summary>The variable of a device. One like vJoy keeps its small letter.</summary>
	public string Device(string? name, string fallback)
	{
		var words = Words(name);
		return Free(words is [var first, var second, ..] && char.IsLower(first) && char.IsUpper(second) ? words : Capital(words), fallback);
	}

	/// <summary>The same device while its inputs are bound.</summary>
	public string Inner(string device)
	{
		var name = Escape(char.ToLowerInvariant(device[0]) + device[1..]);
		while (!_Used.Add(name))
		{
			name += "_";
		}

		return name;
	}

	/// <summary>The name of an element of a tuple, or of a property of an object without a class.</summary>
	public string Member(string? name, string fallback) => Free(Capital(Words(name)), fallback);

	private string Free(string? text, string fallback)
	{
		var isNamed = !string.IsNullOrEmpty(text);
		text = isNamed ? text! : fallback;
		var unique = Escape(isNamed ? text : text + "1");
		for (var number = 2; !_Used.Add(unique); number++)
		{
			unique = Escape(text + number.ToString(CultureInfo.InvariantCulture));
		}

		return unique;
	}

	private static string Capital(string words) => words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];

	/// <summary>The name of a type or a property.</summary>
	public static string Pascal(string? name, string fallback)
	{
		var words = Words(name);
		return words.Length == 0 ? fallback : Escape(char.ToUpperInvariant(words[0]) + words[1..]);
	}

	/// <summary>Letters and digits only. A letter after something else begins a word.</summary>
	private static string Words(string? name)
	{
		var text = new StringBuilder();
		var startsWord = false;
		foreach (var c in name ?? string.Empty)
		{
			if (!char.IsLetterOrDigit(c))
			{
				startsWord = text.Length > 0;
				continue;
			}

			text.Append(startsWord ? char.ToUpperInvariant(c) : c);
			startsWord = false;
		}

		return text.ToString();
	}

	private static string Escape(string name) =>
		char.IsDigit(name[0]) || _Members.Contains(name) || ItemOfTuple.IsMatch(name) ? "_" + name : _Keywords.Contains(name) ? "@" + name : name;

	[GeneratedRegex("^Item[0-9]+$")]
	private static partial Regex ItemOfTuple { get; }

	/// <summary>A string literal.</summary>
	public static string Literal(string text)
	{
		var literal = new StringBuilder("\"");
		foreach (var c in text)
		{
			_ = c switch
			{
				'"' => literal.Append("\\\""),
				'\\' => literal.Append(@"\\"),
				_ when IsPlain(c) => literal.Append(c),
				_ => literal.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}"),
			};
		}

		return literal.Append('"').ToString();
	}

	/// <summary>For the end of a line that is a comment.</summary>
	public static string Comment(string text) => string.Concat(text.Select(static c => IsPlain(c) ? c : ' ')).Trim();

	// Whatever could end a line, and what an editor doesn't show, such as a mark that turns the direction of the text around.
	private static bool IsPlain(char c) => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
		or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned);

	public static string Number(double number) => number.ToString("R", CultureInfo.InvariantCulture);

	public static string Duration(double milliseconds) => $"TimeSpan.FromMilliseconds({Number(milliseconds)})";
}
