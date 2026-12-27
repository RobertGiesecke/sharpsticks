namespace SharpSticks.Profiles;

/// <summary>A placeholder at the position of something that a profile can't express.</summary>
public interface IUnsupportedDto
{
	/// <summary>What was there, such as the type name of the modifier.</summary>
	string Description { get; }

	/// <summary>Stable code of the reason, such as <c>modifier.no-config</c>.</summary>
	string? Reason { get; }
}

internal static class UnsupportedKind
{
	public const string Discriminator = "unsupported";
}
