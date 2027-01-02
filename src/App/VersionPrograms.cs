using System.Collections.Immutable;
using System.ComponentModel;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>What the editor can do with the programs of the versions.</summary>
/// <param name="builds">Makes and keeps them.</param>
/// <param name="store">Has the versions.</param>
/// <param name="show">Shows a folder in the file manager.</param>
internal sealed class VersionPrograms(CustomBuilds builds, ProfileStore store, Action<string> show) : IVersionPrograms
{
	public int Keep
	{
		get => store.Settings.Current.KeptPrograms;
		set
		{
			try
			{
				store.Settings.Change(settings => settings with { KeptPrograms = value });
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
			{
				throw Refused("settings.write", $"The setting can’t be stored: {exception.Message}");
			}

			foreach (var profileId in store.List().Select(static profile => profile.Id).Distinct(StringComparer.OrdinalIgnoreCase))
			{
				builds.CleanUpPrograms(profileId);
			}
		}
	}

	public ImmutableArray<VersionProgram> Of(string profileId) => [..builds.Programs(profileId).Select(program => Of(profileId, program))];

	public bool IsMaking(string profileId) => builds.IsMakingProgram(profileId);

	public async Task<ProgramTools> ToolsAsync(CancellationToken cancellation) =>
		new(await builds.HasSdk(cancellation).ConfigureAwait(false), await builds.HasNativeTools(cancellation).ConfigureAwait(false),
			OperatingSystem.IsWindows() ? "“Desktop development with C++” in the Visual Studio Installer" : "clang or gcc");

	public async Task<VersionProgram> MakeAsync(string profileId, string version, CancellationToken cancellation)
	{
		if (StoredVersion.Parse(version) is not { } stored || store.ReadVersion(profileId, stored) is not { } json)
		{
			throw Refused("version.unknown", "This version is gone.");
		}

		var profile = LoadedProfile.FromDocument(ProfileJson.Parse(json), store.ReadDeviceFile);
		return Of(profileId, await builds.MakeProgramAsync(profile, version, isAsked: true, cancellation).ConfigureAwait(false));
	}

	public void Remove(string profileId, string key)
	{
		if (!builds.RemoveProgram(profileId, key))
		{
			throw Refused("program.used", "This program is in use, or it is gone already.");
		}
	}

	public void Show(string profileId, string key)
	{
		var path = builds.Programs(profileId).FirstOrDefault(program => program.Key == key)?.Path;
		if (!File.Exists(path))
		{
			throw Refused("program.unknown", "This program is gone.");
		}

		try
		{
			show(Path.GetDirectoryName(path)!);
		}
		catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
		{
			throw Refused("program.show", $"The folder can’t be opened: {exception.Message}");
		}
	}

	public event Action<string>? Changed
	{
		add => builds.ProgramsChanged += value;
		remove => builds.ProgramsChanged -= value;
	}

	private VersionProgram Of(string profileId, ShelvedProgram program) => new()
	{
		Key = program.Key, Versions = program.About.Versions, BuiltAt = program.About.BuiltAt, IsNative = program.About.IsNative, IsAsked = program.About.IsAsked,
		IsRunning = builds.IsRunningIn(profileId, program.Key), WorkedAt = program.About.WorkedAt, IsBroken = program.About.IsBroken, Size = SizeOf(program), Path = program.Path,
	};

	private static long SizeOf(ShelvedProgram program)
	{
		try
		{
			return program.Size();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// It is being deleted.
			return 0;
		}
	}

	private static ProfileException Refused(string code, string message) =>
		new([new() { Severity = ProblemSeverity.Error, Code = code, Path = string.Empty, Message = message }]);
}
