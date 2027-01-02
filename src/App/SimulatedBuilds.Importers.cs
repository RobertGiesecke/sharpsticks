using System.Text;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <remarks>
/// Importers that read nothing. What each gives is in the file, by its type:
/// <c>"imports": { "other.program": { "profile": {}, "devices": [ { "alias": "", "key": "", "suggested": "" } ], "problem": "", "throws": "", "takes": 1000 } }</c>.
/// Their descriptions are in the <c>offers</c> of a package, also of one that is <c>online</c>, which needs <c>"importer": true</c> to be found.
/// </remarks>
internal sealed partial class SimulatedBuilds
{
	/// <summary>Of the packages on nuget.org. They count once they are allowed.</summary>
	private readonly Dictionary<string, ImmutableArray<CustomSchema>> _OnlineOffers = new(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _OnlineImporters = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>What is wrong with the companions while the profile runs, by their keys: <c>"companions": { "my.package/my.type": "" }</c>. Read anew each time.</summary>
	public static ImmutableDictionary<string, string> CompanionsFromEnvironment()
	{
		if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } path)
		{
			return [];
		}

		using var document = JsonDocument.Parse(File.ReadAllText(path));
		return document.RootElement.TryGetProperty("companions", out var all)
			? all.EnumerateObject().ToImmutableDictionary(static entry => entry.Name, static entry => entry.Value.GetString()!)
			: [];
	}

	/// <summary>Those that a profile runs without. With one that it needs, it doesn't run, and nothing says it at the switch.</summary>
	public static ImmutableDictionary<string, string> FailingFromEnvironment()
	{
		var kinds = KindsFromEnvironment();
		return CompanionsFromEnvironment().RemoveRange(kinds.Where(static kind => kind.Schema.IsNeeded).Select(static kind => CompanionDto.KeyOf(kind.Schema.Type, kind.Schema.Package)));
	}

	/// <summary>As a profile that needs a companion which can't work. Null if it runs.</summary>
	public static RunObstacle? WhyNotFromEnvironment(ProfileEntry entry)
	{
		var (said, kinds) = (CompanionsFromEnvironment(), KindsFromEnvironment());
		if (said.IsEmpty)
		{
			return null;
		}

		var needed = LoadedProfile.Load(entry.Path).Document.Companions.OrEmpty()
			.FirstOrDefault(companion => companion.Off != true && said.ContainsKey(companion.Key) && kinds.Find(companion.Type, companion.Package)?.Schema.IsNeeded == true);
		return needed is null ? null : ProfileCompanions.Obstacle(said[needed.Key], kinds.Find(needed.Type, needed.Package)!.Schema.Label ?? needed.Type);
	}

	/// <summary>What was read, for tests.</summary>
	internal System.Collections.Concurrent.ConcurrentQueue<ProfileImportRequest> Imports { get; } = new();

	public Task<ImmutableArray<FoundPackage>> SearchImportersAsync(string text, CancellationToken cancellation) =>
		OnlineAsync(online => _OnlineImporters.Contains(online.Package.Id), cancellation, withPreviews: false);

	public async Task<ImmutableArray<CustomSchema>> ImportersAsync(PackageDto package, CancellationToken cancellation)
	{
		await Task.Delay(_Interval, cancellation).ConfigureAwait(false);
		return [..OffersOf(package.Id, package.Version).OrEmpty().Where(static schema => schema.Category == CustomCategories.Importer)];
	}

	public async Task<ProfileImportResult> ImportAsync(PackageDto package, string? type, ProfileImportRequest request, Action? began, CancellationToken cancellation)
	{
		Imports.Enqueue(request);
		using var document = JsonDocument.Parse(_Text);
		var schema = (await ImportersAsync(package, cancellation).ConfigureAwait(false)).First(schema => type is null || schema.Type == type);
		began?.Invoke();
		var import = document.RootElement.GetProperty("imports").GetProperty(schema.Type);
		if (import.TryGetProperty("takes", out var takes))
		{
			await Task.Delay(takes.GetInt32(), cancellation).ConfigureAwait(false);
		}

		return import.TryGetProperty("throws", out var message) ? throw Refused("custom.crashed", $"The extension for {schema.Label} failed: {message.GetString()}")
			: import.TryGetProperty("problem", out var problem) ? ProfileImportResult.Refused(problem.GetString()!)
			: ProfileImportResult.Of(Encoding.UTF8.GetBytes(import.GetProperty("profile").GetRawText()),
			[
				..import.TryGetProperty("devices", out var devices) ? devices.EnumerateArray().Select(static device => new AskedDevice
				{
					Alias = device.GetProperty("alias").GetString()!,
					Key = device.TryGetProperty("key", out var key) ? key.GetString() : null,
					Suggested = device.TryGetProperty("suggested", out var suggested) ? suggested.GetGuid() : null,
				}) : [],
			]);
	}
}
