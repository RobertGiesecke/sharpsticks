namespace SharpSticks.ProfileEditor;

/// <summary>The profile that the user chose or created in the picker.</summary>
public sealed record ProfileChoice
{
	public required string Id { get; init; }

	/// <summary>It has just been created, so the page has nothing to show in it yet.</summary>
	public bool IsNew { get; init; }

	/// <summary>It has just been imported: the Profile tab has the summary.</summary>
	public bool IsImport { get; init; }

	/// <summary>Its script was imported again, and this branch has what is new. Null if that isn't so, or nothing is.</summary>
	public string? Branch { get; init; }

	/// <summary>The user has asked for that branch, so it is shown.</summary>
	public bool OpensBranch { get; init; }

	/// <summary>The script that was imported again and gave the same as last time.</summary>
	public string? SameAsBefore { get; init; }

	/// <summary>How many devices of the imported profile follow the library now, and how many don't. Null for one that came with a library of its own.</summary>
	public (int Following, int Own)? Joined { get; init; }
}
