using System.Collections.Immutable;
using System.Reflection;
using SharpSticks.Profiles;

namespace SharpSticks.Console;

/// <summary>Writes the setup of a script as a JSON profile. Opens no device.</summary>
internal static class ExportCommand
{
	// ScriptImporter in the app knows these too.
	public const int Complete = 0;
	public const int Failed = 1;

	/// <summary>Written, but something has to be replaced before the profile can run.</summary>
	public const int Incomplete = 3;

	/// <param name="output">Gets the profile.</param>
	/// <param name="messages">Gets everything else.</param>
	public static int Run(Func<ProfileExportSource> createSource, TextWriter output, TextWriter messages)
	{
		try
		{
			var exported = ProfileExporter.Export(createSource());
			output.WriteLine(ProfileJson.Write(exported.Document));
			foreach (var note in exported.Document.Origin?.Notes.OrEmpty() ?? [])
			{
				messages.WriteLine($"Not in the profile: {note.Text ?? note.Code}");
			}

			foreach (var problem in exported.Problems)
			{
				messages.WriteLine($"{problem.Severity}: {problem}");
			}

			return exported.IsComplete ? Complete : Incomplete;
		}
		catch (Exception exception)
		{
			messages.WriteLine($"The export failed: {exception.Message}");
			return Failed;
		}
	}

	/// <summary>The devices only add details, so a missing driver must not stop the export.</summary>
	public static ImmutableArray<T> Snapshot<T>(Func<ImmutableArray<T>> enumerate)
	{
		try
		{
			return enumerate();
		}
		catch (Exception exception)
		{
			System.Console.Error.WriteLine($"Connected devices could not be read: {exception.Message}");
			return [];
		}
	}

	/// <summary>The script's file name; for a compiled program, the name of its assembly.</summary>
	public static string? ScriptName =>
		AppContext.GetData("EntryPointFilePath") as string ?? Assembly.GetEntryAssembly()?.GetName().Name;

	/// <summary>Without the commit that the SDK appends after a plus sign.</summary>
	public static string? LibraryVersion =>
		typeof(ExportCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
			?.InformationalVersion.Split('+')[0];

	public static OriginNoteDto NotExported(string property, string text) =>
		new() { Code = $"options.{property}", Text = text };
}
