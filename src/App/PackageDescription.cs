using System.Xml;
using System.Xml.Linq;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Reads the .nuspec file of a package, wherever the package is. A stranger can have written it.</summary>
internal static class PackageDescription
{
	private const int MaxText = 300;
	private const int MaxNotes = 1500;

	/// <summary>The id and the version are as they are written, without what comes after a +. Null if there are none.</summary>
	/// <exception cref="XmlException">It isn't one.</exception>
	public static (string? Id, string? Version, PackageAbout About) Read(Stream stream)
	{
		using var reader = XmlReader.Create(stream, new() { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 2_000_000 });
		var metadata = XDocument.Load(reader).Root?.Elements().FirstOrDefault(static element => element.Name.LocalName == "metadata");
		return (Text("id"), Text("version")?.Split('+')[0], new()
		{
			By = PackageText.Short(Text("authors") ?? string.Empty, MaxText),
			About = PackageText.Short(Text("description") ?? string.Empty, MaxText),
			Title = PackageText.Title(Text("title"), Text("id") ?? string.Empty),
			Tags = ExtensionTags.Of([Text("tags") ?? string.Empty]),
			Notes = PackageText.Lines(Text("releaseNotes") ?? string.Empty, MaxNotes),
			// All of ours have the same version, so the highest one counts.
			Needs = metadata?.Descendants().Where(static element => element.Name.LocalName == "dependency" && LibraryPackages.Has((string?)element.Attribute("id") ?? string.Empty))
				.Select(static element => Lowest((string?)element.Attribute("version") ?? string.Empty)).OfType<string>().OrderDescending(PackageVersion.Comparer).FirstOrDefault(),
		});

		string? Text(string name) => metadata?.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim();
	}

	/// <summary>1.0.0 stands for "1.0.0 or later", as [1.0.0, 2.0.0) and [1.0.0] begin with it too.</summary>
	private static string? Lowest(string range) => range.Split(',')[0].Trim(' ', '[', '(', ']', ')') is var version && PackageVersion.IsVersion(version) ? version : null;
}
