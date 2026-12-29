namespace SharpSticks.ProfileEditor;

/// <summary>A path in two parts for the component PathText: the head gives way and ends with "…", the tail is always shown.</summary>
public static class PathParts
{
	/// <summary>A longer last name is cut itself, so that the head keeps some room.</summary>
	public const int MaxTail = 28;

	/// <returns>The tail is the last name with its separator, or the end of it. The head is empty for a path that is one name.</returns>
	public static (string Head, string Tail) Split(string path)
	{
		var trimmed = path.AsSpan().TrimEnd(['\\', '/']);
		var separator = trimmed.LastIndexOfAny('\\', '/');
		if (separator <= 0)
		{
			return (string.Empty, path);
		}

		var start = path.Length - separator > MaxTail ? path.Length - MaxTail : separator;
		return (path[..start], path[start..]);
	}
}