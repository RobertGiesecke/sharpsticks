namespace SharpSticks.Profiles;

/// <summary>A placeholder at the position of something that a profile can't express.</summary>
public interface IUnsupportedDto
{
	/// <summary>What was there, such as the type name of the modifier, or what the other program calls it (<see cref="OriginDto.Program"/>).</summary>
	string Description { get; }

	/// <summary>Stable code of the reason, such as <c>modifier.no-config</c>.</summary>
	string? Reason { get; }

	/// <summary>
	/// Only from an importer of another program's files: the reason as a sentence for the user. Such a part was never more than a note, so the
	/// profile runs without it. One without this comes from a script and would be missing.
	/// </summary>
	string? Why => null;
}

internal static class UnsupportedKind
{
	public const string Discriminator = "unsupported";
}
