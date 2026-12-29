namespace SharpSticks.ProfileEditor;

/// <summary>The words of the notice about devices that were disconnected. Short, because it lies over the details: the rest is its tooltip.</summary>
public static class LostText
{
	/// <summary>"Right stick disconnected. 8 routes wait for it.", or with several "Left stick, Right stick and Pedals disconnected. 11 routes wait for them."</summary>
	/// <param name="names">The devices, in the order they were lost. At least one.</param>
	/// <param name="routes">How many routes of the shown mode read any of them.</param>
	public static string Of(IReadOnlyList<string> names, int routes)
	{
		var them = names.Count == 1 ? "it" : "them";
		return $"{Names(names)} disconnected. " + routes switch
		{
			0 => $"No active route uses {them}.",
			1 => $"1 route waits for {them}.",
			_ => $"{routes} routes wait for {them}.",
		};
	}

	/// <summary>What else there is to know, for the tooltip.</summary>
	public static string Tip(int devices) => devices == 1
		? "Its buttons are released and its axes are in neutral. The other devices keep working."
		: "Their buttons are released and their axes are in neutral. The other devices keep working.";

	/// <summary>"A", "A and B", "A, B and C".</summary>
	public static string Names(IReadOnlyList<string> names) => names.Count switch
	{
		0 => string.Empty,
		1 => names[0],
		_ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}",
	};
}
