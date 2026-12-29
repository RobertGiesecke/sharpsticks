using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Reads what a package offers to profiles from the metadata of its assemblies, where our generator has put it. None of its
/// code runs, so that needs no consent of the user. The file can be from anybody, so nothing in it is taken for granted.
/// </summary>
internal sealed class PackageOffers
{
	/// <summary>See <c>TypeDescription</c> in the generator.</summary>
	private const string MetadataKey = "SharpSticks.CustomType";

	/// <summary>Assemblies with custom types are small. A file that claims to be larger could fill the memory.</summary>
	private const int MaxAssembly = 32 * 1024 * 1024;

	private const int MaxAssemblies = 50;
	private const int MaxTypes = 500;

	/// <summary>By the path of the package. The other two notice a file that was replaced.</summary>
	private readonly ConcurrentDictionary<string, (DateTime At, long Length, ImmutableArray<CustomSchema>? Types)> _Known = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>How many files were read.</summary>
	public int Reads { get; private set; }

	/// <param name="path">The .nupkg file.</param>
	/// <param name="packageId">The types get this as their package.</param>
	/// <returns>Null if it doesn't say, because it has no types, was made with an older SharpSticks, or can't be read.</returns>
	public ImmutableArray<CustomSchema>? Of(string path, string packageId)
	{
		var file = new FileInfo(path);
		if (!file.Exists)
		{
			return null;
		}

		if (_Known.TryGetValue(path, out var known) && known.At == file.LastWriteTimeUtc && known.Length == file.Length)
		{
			return known.Types;
		}

		ImmutableArray<CustomSchema>? types;
		try
		{
			Reads++;
			types = Read(path, packageId);
		}
		catch (Exception exception) when (exception is InvalidDataException or BadImageFormatException or JsonException or InvalidOperationException)
		{
			types = null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Perhaps still being written, so the next one asks again.
			return null;
		}

		_Known[path] = (file.LastWriteTimeUtc, file.Length, types);
		return types;
	}

	private static ImmutableArray<CustomSchema>? Read(string path, string packageId)
	{
		using var package = ZipFile.OpenRead(path);
		// lib/net11.0/Name.dll. Only one of the frameworks is used, and all should offer the same.
		var frameworks = package.Entries
			.Select(static entry => (Entry: entry, Parts: entry.FullName.Split('/')))
			.Where(static entry => entry.Parts is ["lib", _, var name] && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
			.GroupBy(static entry => entry.Parts[1], static entry => entry.Entry)
			.OrderByDescending(static framework => VersionOf(framework.Key));
		foreach (var framework in frameworks)
		{
			var types = ImmutableArray.CreateBuilder<CustomSchema>();
			foreach (var entry in framework.Take(MaxAssemblies))
			{
				foreach (var json in Descriptions(entry))
				{
					using var document = JsonDocument.Parse(json);
					types.Add(CustomSchema.Read(document.RootElement) with { Package = packageId });
					if (types.Count == MaxTypes)
					{
						return types.ToImmutable();
					}
				}
			}

			if (types.Count > 0)
			{
				return types.ToImmutable();
			}
		}

		return null;
	}

	private static Version VersionOf(string framework) =>
		framework.StartsWith("net", StringComparison.OrdinalIgnoreCase) && Version.TryParse(framework[3..].Split('-')[0], out var version) ? version : new();

	private static List<string> Descriptions(ZipArchiveEntry entry)
	{
		var found = new List<string>();
		if (entry.Length > MaxAssembly)
		{
			return found;
		}

		// The length in the directory of the archive is only a claim.
		var bytes = new byte[entry.Length];
		using (var content = entry.Open())
		{
			content.ReadExactly(bytes);
		}

		using var image = new PEReader(new MemoryStream(bytes));
		if (!image.HasMetadata)
		{
			return found;
		}

		var metadata = image.GetMetadataReader();
		if (!metadata.IsAssembly)
		{
			return found;
		}

		foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
		{
			var attribute = metadata.GetCustomAttribute(handle);
			if (attribute.Constructor.Kind != HandleKind.MemberReference
			    || metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is not { Kind: HandleKind.TypeReference } parent)
			{
				continue;
			}

			var type = metadata.GetTypeReference((TypeReferenceHandle)parent);
			if (!metadata.StringComparer.Equals(type.Name, "AssemblyMetadataAttribute") || !metadata.StringComparer.Equals(type.Namespace, "System.Reflection"))
			{
				continue;
			}

			// Two strings after the number that each of these starts with.
			var value = metadata.GetBlobReader(attribute.Value);
			if (value.ReadUInt16() == 1 && value.ReadSerializedString() == MetadataKey && value.ReadSerializedString() is { } json)
			{
				found.Add(json);
			}
		}

		return found;
	}
}
