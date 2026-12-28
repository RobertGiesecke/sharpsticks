using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// <c>sharpsticks custom --id &lt;id&gt; [--profile &lt;file&gt;] [--global]</c>: creates the code of an extension, has it used,
/// and prints its folder. Code that is there already is only used by more profiles then.
/// </summary>
internal static partial class CustomCommand
{
	public const string Verb = "custom";
	private const string IdOption = "--id";
	private const string ProfileOption = "--profile";
	private const string GlobalOption = "--global";

	internal sealed record Options
	{
		public string? Id { get; init; }
		public string? ProfilePath { get; init; }
		public bool IsGlobal { get; init; }
	}

	/// <summary>Null if there is one that isn't known, or twice.</summary>
	internal static Options? Parse(IReadOnlyList<string> arguments)
	{
		var options = new Options();
		for (var index = 0; index < arguments.Count; index++)
		{
			var value = index + 1 < arguments.Count && !arguments[index + 1].StartsWith("--", StringComparison.Ordinal) ? arguments[index + 1] : null;
			switch (arguments[index])
			{
				case GlobalOption when !options.IsGlobal:
					options = options with { IsGlobal = true };
					break;
				case IdOption when value is not null && options.Id is null:
					options = options with { Id = value };
					index++;
					break;
				case ProfileOption when value is not null && options.ProfilePath is null:
					options = options with { ProfilePath = value };
					index++;
					break;
				default:
					return null;
			}
		}

		return options;
	}

	internal static int Run(ICustomCode custom, ExtensionFile file, string id, string? profilePath, bool isGlobal, TextWriter output, TextWriter errors)
	{
		try
		{
			// Read first: nothing is created for a file that isn't a profile.
			var profile = profilePath is null ? null : ProfileJson.Parse(File.ReadAllText(profilePath));
			var solution = custom.Solutions().FirstOrDefault(solution => !solution.IsOld && IsSame(solution.Id, id)) ?? custom.Create(id);
			var package = new PackageDto { Id = solution.Id, Version = file.Read().Source(solution.Id).Version ?? PackageDto.NothingBuilt, Follow = true };
			if (isGlobal)
			{
				file.Update(record => HasPackage(record.Global, id) ? record : record with { Global = record.Global.Add(package) });
			}

			ImmutableArray<PackageDto> packages = [..profile?.Packages ?? []];
			if (profile is not null && !HasPackage(packages, id))
			{
				SafeWrite.Replace(profilePath!, ProfileJson.Write(profile with { Packages = packages.Add(package) }) + "\n");
			}

			output.WriteLine(solution.Folder);
			return 0;
		}
		catch (Exception exception) when (exception is ProfileException or IOException or UnauthorizedAccessException)
		{
			errors.WriteLine(exception.Message);
			return 1;
		}
	}

	private static bool HasPackage(ImmutableArray<PackageDto> packages, string id) => packages.Any(package => IsSame(package.Id, id));

	private static bool IsSame(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
}
