using System.Runtime.CompilerServices;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// The names that a script gives its states and the outputs that show values. Nothing needs one. They are there for the profile that is made
/// from the script, and for messages.
/// </summary>
public static class DeclaredNames
{
	// By the object itself: another one that happens to be equal wasn't named.
	private static readonly ConditionalWeakTable<object, string> Names = [];
	private static readonly ConditionalWeakTable<object, object> Listed = [];

	/// <summary>Names a state, or another input that is worked out: <c>var ready = (gearUp &amp; brake &lt; 0.2).Named("Ready to jump");</c></summary>
	/// <returns>The same source.</returns>
	public static T Named<T>(this T source, string name) where T : class, IFillDevices
	{
		Names.AddOrUpdate(source, name);
		return source;
	}

	/// <summary>
	/// Says that a zone is one of the states in the profile that is made from the script: <c>crime.InZone(1, 2).ListedAsState()</c>. Without it, the editor
	/// shows the zone only on the bar of its axis or value. It works the same either way, and all other states are listed anyway.
	/// </summary>
	/// <returns>The same source.</returns>
	public static T ListedAsState<T>(this T zone) where T : class, IButtonSource
	{
		Listed.AddOrUpdate(zone, Listed);
		return zone;
	}

	/// <summary>Names an output and what it shows.</summary>
	/// <returns>The same rules.</returns>
	public static OutputRules Named(this OutputRules output, string name)
	{
		Names.AddOrUpdate(output, name);
		return output;
	}

	internal static bool IsListed(object zone) => Listed.TryGetValue(zone, out _) || zone is InvertedButton { Button: var inner } && IsListed(inner);

	/// <returns>Null if it has none.</returns>
	public static string? Find(object named) => Names.TryGetValue(named, out var name) ? name : null;
}
