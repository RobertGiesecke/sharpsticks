namespace SharpSticks.ProfileEditor;

/// <summary>The profile that the user chose or created in the picker.</summary>
public sealed record ProfileChoice
{
	public required string Id { get; init; }

	/// <summary>It has just been created, so the page has nothing to show in it yet.</summary>
	public bool IsNew { get; init; }

	/// <summary>It has just been imported: the Profile tab has the summary.</summary>
	public bool IsImport { get; init; }
}
