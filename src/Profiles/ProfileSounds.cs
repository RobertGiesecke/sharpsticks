namespace SharpSticks.Profiles;

/// <summary>The sounds of macros: files in a folder beside the profiles, which a profile names.</summary>
public static class ProfileSounds
{
	public const string Folder = "sounds";

	/// <summary>About a minute without compression. Nobody waits longer for what a macro says.</summary>
	public const int MaxBytes = 10_000_000;

	/// <summary>What Windows and Linux can both play.</summary>
	public static ImmutableArray<string> Extensions { get; } = [".wav", ".mp3", ".flac"];

	/// <summary>Whether it can be the name of a sound here, and can't lead anywhere else.</summary>
	public static bool IsFileName(string? name) => name is { Length: > 0 and <= 120 } && LoadedProfile.IsPlainFileName(name) && name.AsSpan().IndexOfAny("\"<>|?*") < 0
		&& !name.Any(char.IsControl) && name[0] is not ('.' or ' ') && Extensions.Any(extension => name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

	/// <summary>What the content is, whatever the file is called. Null if it is none of <see cref="Extensions"/>.</summary>
	public static string? ExtensionOf(ReadOnlySpan<byte> bytes) =>
		bytes.Length > 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WAVE"u8) ? ".wav"
		: bytes.StartsWith("fLaC"u8) ? ".flac"
		: bytes.StartsWith("ID3"u8) || bytes.Length > 2 && bytes[0] == 0xFF && (bytes[1] & 0xE6) == 0xE2 ? ".mp3"
		: null;

	/// <summary>All that the steps of a profile play, each once.</summary>
	public static ImmutableArray<string> Of(ProfileDocument document) =>
		[..DocumentParts.Of(document).OfType<PlaySoundDto>().Select(static step => step.File).Where(IsFileName).Distinct(StringComparer.OrdinalIgnoreCase)];

	/// <summary>The files of <see cref="Of"/> that there are. None for a profile that doesn't come from a folder.</summary>
	public static IEnumerable<string> FilesOf(LoadedProfile profile) =>
		profile.SoundFolder is { } folder ? Of(profile.Document).Select(name => Path.Combine(folder, name)).Where(File.Exists) : [];

	/// <summary>The same for the text of a profile. Only changed if a name is another one here.</summary>
	public static string Rename(string text, IReadOnlyDictionary<string, string> names) =>
		names.All(static name => name.Key == name.Value) ? text : ProfileJson.Write(Rename(ProfileJson.Parse(text), names));

	/// <summary>The profile with other names for some of its sounds. All at once, so two can swap theirs.</summary>
	public static ProfileDocument Rename(ProfileDocument document, IReadOnlyDictionary<string, string> names) => names.Count == 0
		? document
		: MacroStepEdits.Change(document, step => step is PlaySoundDto sound && names.TryGetValue(sound.File, out var name) ? sound with { File = name } : step);
}

/// <summary>Changes steps wherever a profile has some.</summary>
internal static class MacroStepEdits
{
	public static ProfileDocument Change(ProfileDocument document, Func<MacroActionDto, MacroActionDto> change) => document with
	{
		Routes = document.Routes is { IsDefault: false } routes
			? [..routes.Select(route => route is MacroRouteDto macro ? macro with { OnPress = Steps(macro.OnPress, change), OnRelease = Steps(macro.OnRelease, change) } : route)]
			: document.Routes,
		Layers = document.Layers is { IsDefault: false } layers
			? [..layers.Select(layer => layer with { OnActivated = Steps(layer.OnActivated, change), OnDeactivated = Steps(layer.OnDeactivated, change) })]
			: document.Layers,
	};

	private static ImmutableArray<MacroActionDto>? Steps(ImmutableArray<MacroActionDto>? steps, Func<MacroActionDto, MacroActionDto> change) =>
		steps is { IsDefault: false } some ? [..some.Select(change)] : steps;

	/// <summary>A step that says the name of its mode, with that name. All others stay as they are.</summary>
	public static MacroActionDto WithText(MacroActionDto step, LayerDto mode) => step is SayDto { Text: null } say ? say with { Text = NameOf(mode) } : step;

	/// <summary>The whole profile with <see cref="WithText"/>.</summary>
	public static ProfileDocument WithTexts(ProfileDocument document) => document.Layers is { IsDefault: false } layers
	                                                                     && layers.Any(static layer => layer.OnActivated.OrEmpty().Concat(layer.OnDeactivated.OrEmpty()).Any(static step => step is SayDto { Text: null }))
		? document with
		{
			Layers = [..layers.Select(static layer => layer with
			{
				OnActivated = Steps(layer.OnActivated, step => WithText(step, layer)), OnDeactivated = Steps(layer.OnDeactivated, step => WithText(step, layer)),
			})],
		}
		: document;

	public static string NameOf(LayerDto mode) => string.IsNullOrWhiteSpace(mode.Name) ? ProfileIds.IsMain(mode.Id) ? "Main" : mode.Id : mode.Name;
}
