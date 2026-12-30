namespace SharpSticks.Profiles;

/// <summary>A file name made from the name of a profile, which is free text.</summary>
internal static class ProfileFileName
{
	private const string Extension = ".sharpsticks.json";
	private const int MaxLength = 80;

	/// <param name="number">2 and up are added to the name, for when the plain one is taken.</param>
	/// <param name="extension">Another one than that of profiles, with its dot.</param>
	public static string For(string name, int number = 1, string extension = Extension)
	{
		// The characters Windows refuses, on every system: the file is meant to be shared. Among them are
		// both slashes, so the result can't lead to another folder. Half a pair of UTF-16 is no text.
		var safe = string.Concat(name.EnumerateRunes().Select(static rune =>
			rune.Value < ' ' || rune.Value is 0x7F or 0xFFFD || "<>:\"/\\|?*".Contains((char)rune.Value) && rune.IsBmp ? "_" : rune.ToString()));
		if (safe.Length > MaxLength)
		{
			safe = safe[..(char.IsHighSurrogate(safe[MaxLength - 1]) ? MaxLength - 1 : MaxLength)];
		}

		safe = safe.Trim(' ', '.');
		if (safe.Length == 0)
		{
			safe = "profile";
		}

		// Windows opens a device for these, whatever comes after the first dot.
		var stem = safe.Split('.')[0].TrimEnd();
		if (stem.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
		    || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
		                        && stem[3] is >= '0' and <= '9' or '¹' or '²' or '³')
		{
			safe = "_" + safe;
		}

		return safe + (number > 1 ? $" {number}" : string.Empty) + extension;
	}
}
