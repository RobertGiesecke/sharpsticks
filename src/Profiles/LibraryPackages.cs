using System.Collections.Frozen;

namespace SharpSticks.Profiles;

/// <summary>
/// The packages of SharpSticks itself. They always have the version of the app and are in every program anyway, so nobody adds one to a
/// profile. An extension can have a name that begins the same, such as SharpSticks.Virpil, so the name alone doesn't say it.
/// </summary>
public static class LibraryPackages
{
	/// <summary>What all of their names begin with.</summary>
	public const string Prefix = "SharpSticks.";

	/// <summary>Without the <see cref="Prefix"/>, as their projects are called.</summary>
	public static FrozenSet<string> Projects { get; } = FrozenSet.ToFrozenSet(
	[
		"Config", "Console", "DirectInput", "Editor", "Generators", "InputAbstractions", "InputSynthesis", "InputSynthesis.Linux", "InputSynthesis.Windows", "LinuxInput",
		"LinuxNative", "LinuxOutput", "OutputAbstractions", "PlatformDefaults", "PlatformInput", "PlatformOutput",
		"Profiles", "ScriptExport", "Shared", "Testing", "VJoy",
	], StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// Those that were part of the library once, with the first version that they have on their own. Older ones don't fit this library.
	/// Only scripts use them, so they are no extensions for profiles.
	/// </summary>
	private static readonly FrozenDictionary<string, string> _Left = new Dictionary<string, string>
	{
		["Overlay.Integration"] = "0.1.0-preview.4", ["Overlay.WebSockets"] = "0.1.0-preview.4", ["Overlay.WireProtocol"] = "0.1.0-preview.4",
	}.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

	/// <summary>The first version on its own of a package that was part of the library once. Null for any other.</summary>
	/// <param name="id">The id of a package.</param>
	public static string? FirstOwnVersion(string id) =>
		id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? _Left.GetValueOrDefault(id[Prefix.Length..]) : null;

	/// <summary>Whether it is from the makers of the library and not an extension.</summary>
	/// <param name="id">The id of a package.</param>
	public static bool IsNoExtension(string id) => Has(id) || FirstOwnVersion(id) is not null;

	/// <param name="id">The id of a package.</param>
	public static bool Has(string id) => id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && Projects.Contains(id[Prefix.Length..]);
}
