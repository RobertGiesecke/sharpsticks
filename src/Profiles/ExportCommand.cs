using System.Collections.Immutable;
using System.Reflection;

namespace SharpSticks.Profiles;

/// <summary>
/// <c>dotnet run script.cs -- export [file | -] [--force]</c>: writes the script's setup as a JSON
/// profile instead of running it. Opens no device.
/// </summary>
internal static class ExportCommand
{
	public const string Verb = "export";
	private const string Extension = ".sharpsticks.json";

	public const int Complete = 0;
	public const int Failed = 1;
	public const int WrongUsage = 2;

	/// <summary>Written, but something has to be replaced before the profile can run.</summary>
	public const int Incomplete = 3;

	/// <param name="args">The arguments after the verb.</param>
	/// <param name="createSource">Only called once the arguments are valid.</param>
	/// <param name="output">Gets the profile if the file is <c>-</c>.</param>
	/// <param name="messages">Gets everything else, so that a redirected profile stays valid JSON.</param>
	public static int Run(ReadOnlySpan<string> args, Func<ProfileExportSource> createSource, TextWriter output, TextWriter messages)
	{
		string? path = null;
		var force = false;
		foreach (var arg in args)
		{
			if (arg == "--force")
			{
				force = true;
			}
			else if (path is null && (arg == "-" || !arg.StartsWith('-')))
			{
				path = arg;
			}
			else
			{
				messages.WriteLine($"Unexpected argument '{arg}'. Usage: {Verb} [file | -] [--force]");
				return WrongUsage;
			}
		}

		try
		{
			var source = createSource();
			var exported = ProfileExporter.Export(source);
			var json = ProfileJson.Write(exported.Document);
			if (path == "-")
			{
				output.WriteLine(json);
			}
			else
			{
				path = Path.GetFullPath(path ?? FileName(source.Name));
				if (File.Exists(path) && !force)
				{
					messages.WriteLine($"{path} already exists. Add --force to replace it.");
					return Failed;
				}

				File.WriteAllText(path, json + "\n");
				messages.WriteLine($"Wrote {path}");
			}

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
			Console.Error.WriteLine($"Connected devices could not be read: {exception.Message}");
			return [];
		}
	}

	private static string FileName(string profileName)
	{
		// The characters Windows refuses, on every system: the file is meant to be shared.
		var name = string.Concat(profileName.Select(static c => c < ' ' || "<>:\"/\\|?*".Contains(c) ? '_' : c)).Trim(' ', '.');
		return (name.Length == 0 ? "profile" : name) + Extension;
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
