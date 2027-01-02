using System.Runtime.CompilerServices;

namespace SharpSticks.Profiles;

/// <summary>What this PC remembers for the next file of another program.</summary>
public sealed record ImportsDto
{
	/// <summary>The importers from nuget.org that the user has got, in the versions that are used.</summary>
	public ImmutableArray<PackageDto>? Importers { get; init; }

	/// <summary>Which device of this PC one of another program is, by the type of the importer and its own key. See <see cref="AskedDevice.Key"/>.</summary>
	public ImmutableSortedDictionary<string, Guid>? Devices { get; init; }
}

/// <summary>Keeps <see cref="ImportsDto"/> in the settings of the app.</summary>
public sealed class ImportMemory(IAppSettings settings)
{
	public ImmutableArray<PackageDto> Importers => settings.Read().Imports?.Importers.OrEmpty() ?? [];

	/// <summary>It is listed from now on, in place of another version of it.</summary>
	/// <exception cref="ProfileException">The settings can't be stored.</exception>
	public void Add(PackageDto importer) => Change(imports => imports with
	{
		Importers = [..imports.Importers.OrEmpty().Where(other => !other.Is(importer.Id)), importer],
	});

	/// <param name="type">Of the importer.</param>
	/// <param name="key">What the other program knows the device by.</param>
	/// <returns>The instance of the device on this PC. Null if nobody has said it.</returns>
	public Guid? DeviceOf(string type, string key) =>
		settings.Read().Imports?.Devices is { } devices && devices.TryGetValue(NameOf(type, key), out var device) ? device : null;

	/// <exception cref="ProfileException">The settings can't be stored.</exception>
	public void Remember(string type, IEnumerable<KeyValuePair<string, Guid>> devices) => Change(imports => imports with
	{
		Devices = (imports.Devices ?? ImmutableSortedDictionary.Create<string, Guid>(StringComparer.Ordinal))
			.SetItems(devices.Select(device => KeyValuePair.Create(NameOf(type, device.Key), device.Value))),
	});

	private static string NameOf(string type, string key) => $"{type}/{key}";

	private void Change(Func<ImportsDto, ImportsDto> change) => settings.Change(document => document with { Imports = change(document.Imports ?? new()) });
}
