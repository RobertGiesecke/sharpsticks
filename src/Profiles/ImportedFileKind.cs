using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>One kind of file that an <see cref="IProfileImporter"/> reads, from <see cref="ImportsFilesAttribute"/>.</summary>
public sealed record ImportedFileKind
{
	/// <summary>What the user calls such a file.</summary>
	public required string Name { get; init; }

	/// <summary>How its name ends, each with the dot.</summary>
	public required ImmutableArray<string> Extensions { get; init; }

	/// <inheritdoc cref="ImportsFilesAttribute.Folders"/>
	public ImmutableArray<string> Folders { get; init; } = [];

	public bool Takes(string fileName) => Extensions.OrEmpty().Any(extension => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

	internal static void Write(Utf8JsonWriter writer, ImmutableArray<ImportedFileKind> files)
	{
		if (files.IsDefaultOrEmpty)
		{
			return;
		}

		writer.WriteStartArray("files");
		foreach (var file in files)
		{
			writer.WriteStartObject();
			writer.WriteString("name", file.Name);
			WriteTexts("extensions", file.Extensions);
			WriteTexts("folders", file.Folders);
			writer.WriteEndObject();
		}

		writer.WriteEndArray();

		void WriteTexts(string name, ImmutableArray<string> texts)
		{
			if (texts.IsDefaultOrEmpty)
			{
				return;
			}

			writer.WriteStartArray(name);
			foreach (var text in texts)
			{
				writer.WriteStringValue(text);
			}

			writer.WriteEndArray();
		}
	}

	internal static ImmutableArray<ImportedFileKind> ReadAll(JsonElement json)
	{
		return json.TryGetProperty("files", out var files) ? [..files.EnumerateArray().Select(Read)] : [];

		static ImportedFileKind Read(JsonElement file) => new()
		{
			Name = file.GetProperty("name").GetString() ?? throw new JsonException("A kind of file needs a name."),
			Extensions = Texts(file, "extensions"),
			Folders = Texts(file, "folders"),
		};

		static ImmutableArray<string> Texts(JsonElement file, string name) =>
			file.TryGetProperty(name, out var texts) ? [..texts.EnumerateArray().Select(static text => text.GetString()!)] : [];
	}
}
