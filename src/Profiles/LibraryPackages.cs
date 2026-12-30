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
		"LinuxNative", "LinuxOutput", "OutputAbstractions", "Overlay.Integration", "Overlay.WebSockets", "Overlay.WireProtocol", "PlatformDefaults", "PlatformInput", "PlatformOutput",
		"Profiles", "ScriptExport", "Shared", "Testing", "VJoy",
	], StringComparer.OrdinalIgnoreCase);

	/// <param name="id">The id of a package.</param>
	public static bool Has(string id) => id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && Projects.Contains(id[Prefix.Length..]);
}
