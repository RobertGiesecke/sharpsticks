using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>How this browser shows expressions.</summary>
internal static class FormulaSettings
{
	private const string StyleKey = "sharpsticks.formulas", ViewKey = "sharpsticks.expressions";

	/// <summary>How formulas are written.</summary>
	public static FormulaStyle Style(IJSRuntime js) => Read(js, StyleKey) == "signs" ? FormulaStyle.Signs : FormulaStyle.Words;

	public static void SetStyle(IJSRuntime js, FormulaStyle style) => Write(js, StyleKey, style == FormulaStyle.Signs ? "signs" : "words");

	/// <summary>Expressions are shown as a formula, and not as a list.</summary>
	public static bool IsFormula(IJSRuntime js) => Read(js, ViewKey) == "formula";

	public static void SetFormula(IJSRuntime js, bool isFormula) => Write(js, ViewKey, isFormula ? "formula" : "list");

	private static string? Read(IJSRuntime js, string key) => (js as IJSInProcessRuntime)?.Invoke<string?>("localStorage.getItem", key);

	private static void Write(IJSRuntime js, string key, string value) => (js as IJSInProcessRuntime)?.InvokeVoid("localStorage.setItem", key, value);
}
