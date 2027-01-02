using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A request to show a part of the modifier of a route, see <see cref="Place.Stage"/>.</summary>
public sealed record StageRequest(string RouteId, string Path)
{
	/// <summary>Whether the path starts with a part, or goes through it first.</summary>
	public bool Has(string part) => Path.Split('/').Contains(part);
}

/// <summary>The places of a route that hold a modifier, and the words for the parts inside one.</summary>
public static class ModifierSlots
{
	/// <summary>The side of a blend that is not shown first.</summary>
	public const string Precision = "precision";

	/// <summary>What a modifier does while its button is pressed, which is not shown first.</summary>
	public const string Pressed = "pressed";

	/// <summary>One of several modifiers that apply one after the other, by its place from 0.</summary>
	public static string Step(int index) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"step{index}");

	/// <summary>The second input of a merged axis.</summary>
	public const string Second = "second";

	/// <summary>The halves of a split axis. Both are shown, so neither is the first.</summary>
	public const string Lower = SplitAxisRouteDto.LowerPath;

	/// <inheritdoc cref="Lower"/>
	public const string Upper = SplitAxisRouteDto.UpperPath;

	/// <summary>What the ids of the elements of a place end with.</summary>
	public static string KeyOf(string slot) => slot.Length == 0 ? slot : $"-{slot}";

	/// <summary>The place that the elements with such an end belong to, also those of a part inside its modifier.</summary>
	public static string OfKey(string key) => key.Split('-') is [_, Second or Lower or Upper, ..] parts ? parts[1] : string.Empty;

	/// <summary>The modifiers of a route with the name of where each one is. The first has no name.</summary>
	public static IEnumerable<(string Slot, ModifierDto? Modifier)> Of(RouteDto route) => route switch
	{
		MergedAxisRouteDto merged => [(string.Empty, merged.First.Modifier), (Second, merged.Second.Modifier)],
		FineAxisRouteDto fine => [(string.Empty, fine.Modifier)],
		SplitAxisRouteDto split => [(Lower, split.Lower.Modifier), (Upper, split.Upper.Modifier)],
		_ => [(string.Empty, RouteModifier.Get(route))],
	};
}
