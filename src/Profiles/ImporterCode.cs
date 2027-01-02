namespace SharpSticks.Profiles;

/// <summary>Runs an <see cref="IProfileImporter"/>, in the program that has its code.</summary>
public static class ImporterCode
{
	/// <summary>The code of a problem: there is nothing that could read the file.</summary>
	public const string UnavailableCode = "importer.unavailable";

	/// <param name="kinds">All types of the program.</param>
	/// <param name="type">The name from its <see cref="DeriveConfigAttribute"/>.</param>
	/// <param name="package">The package that it is in, if the kinds know theirs.</param>
	/// <param name="request">The file.</param>
	/// <exception cref="ProfileException">There is no such importer here.</exception>
	public static ProfileImportResult Run(CustomKinds kinds, string type, string? package, ProfileImportRequest request)
	{
		var kind = kinds.Find(type, package) ?? kinds.Find(type);
		return kind is { Schema.Category: CustomCategories.Importer, Create: { } create }
			? ((IProfileImporter)create(new([], PreviewKeys.NoParts.Instance))).Import(request)
			: throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error, Code = UnavailableCode, Path = string.Empty, Message = "This extension can’t read files of other programs.",
			});
	}
}
