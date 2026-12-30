using System.Text.RegularExpressions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the search calls a control of the page, if the control doesn't say it itself, and which key it has.</summary>
public static partial class ActionNames
{
	/// <summary>A select with more choices than this is one action that leads to it, and only the few choices with a name of their own are actions too. With fewer, each choice is one.</summary>
	public const int MaxChoices = 6;

	/// <summary>"Max" is "Edit max", but "ID" stays as it is.</summary>
	public static string Edit(string label) => $"Edit {Lower(label)}";

	public static string Choose(string noun) => $"Choose {Lower(noun)}…";

	public static string Set(string noun, string choice) => $"Set {Lower(noun)} to {choice.Trim()}";

	public static string Toggle(string label, bool isOn) => $"Turn {(isOn ? "off" : "on")} {Lower(label)}";

	public static string Rename(MacroRouteDto macro) => macro.Name is null ? "Name this route" : "Rename this route";

	internal static string Lower(string text)
	{
		text = text.Trim();
		return text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1]) ? char.ToLowerInvariant(text[0]) + text[1..] : text;
	}

	/// <summary>
	/// The shortcut in a tooltip. It is in brackets at the end, such as "(Alt+Left or mouse back button)". So the
	/// tooltip and the search can't say different things.
	/// </summary>
	public static string? KeysOf(string? title)
	{
		if (title is null || !title.EndsWith(')') || title.LastIndexOf('(') is not (>= 0 and var start))
		{
			return null;
		}

		var keys = title[(start + 1)..^1];
		var end = keys.IndexOf(" or ", StringComparison.Ordinal);
		keys = end < 0 ? keys : keys[..end];
		return keys == "Shift twice" ? "Shift Shift" : Keys().IsMatch(keys) ? keys : null;
	}

	[GeneratedRegex(@"^((Ctrl|Alt|Shift)\+)*(F\d{1,2}|Insert|Delete|Enter|Esc|Left|Right|Up|Down|[A-Z0-9])$")]
	private static partial Regex Keys();
}
