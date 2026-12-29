using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Searches nuget.org. Whatever it answers was written by strangers, so ids and versions are checked and texts shortened.</summary>
/// <param name="handler">Answers in place of the network, for tests.</param>
internal sealed class NuGetFeed(HttpMessageHandler? handler = null) : IPackageFeed, IDisposable
{
	/// <summary>What a package has in its tags to be found here. The projects that the app creates have it.</summary>
	// The only place with this text. Everything else, the README and the tests included, takes it from here.
	//TODO: have the name confirmed before the first package goes to nuget.org. After that it can't change anymore.
	public const string Tag = "sharpsticks-extension";

	private const string Index = "https://api.nuget.org/v3/index.json";
	private const string SearchService = "SearchQueryService";
	private const int MaxFound = 30;
	private const int MaxVersions = 50;
	private const int MaxText = 300;

	private readonly Lock _Gate = new();
	private HttpClient? _Client;
	private string? _Search;

	public async Task<ImmutableArray<FoundPackage>> SearchAsync(string text, CancellationToken cancellation)
	{
		var found = await AskAsync($"tags:{Tag} {Plain(text)}".TrimEnd(), MaxFound, cancellation).ConfigureAwait(false);
		return [..found.Where(static package => package.HasTag).Select(static package => package.Package)];
	}

	public async Task<FoundPackage?> FindAsync(string id, CancellationToken cancellation) => !PackageVersion.IsId(id) ? null
		: (await AskAsync($"packageid:{id}", 1, cancellation).ConfigureAwait(false)).Select(static found => found.Package)
			.FirstOrDefault(package => string.Equals(package.Id, id, StringComparison.OrdinalIgnoreCase));

	/// <summary>Without what the search would take for one of its commands, such as "owner:".</summary>
	private static string Plain(string text) => string.Join(' ', text.Replace(':', ' ').Replace('"', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));

	private async Task<List<(FoundPackage Package, bool HasTag)>> AskAsync(string query, int take, CancellationToken cancellation)
	{
		try
		{
			var search = _Search ??= await FindSearchAsync(cancellation).ConfigureAwait(false);
			using var answer = await GetAsync($"{search}?q={Uri.EscapeDataString(query)}&take={take}&prerelease=false&semVerLevel=2.0.0", cancellation).ConfigureAwait(false);
			var found = new List<(FoundPackage, bool)>();
			foreach (var item in answer.RootElement.GetProperty("data").EnumerateArray())
			{
				if (Read(item) is { } package)
				{
					found.Add((package, Texts(item, "tags").Contains(Tag, StringComparer.OrdinalIgnoreCase)));
				}
			}

			return found;
		}
		catch (Exception exception) when (!cancellation.IsCancellationRequested
		                                  && exception is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
		{
			// Perhaps the service has moved.
			_Search = null;
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error, Code = "feed.unavailable", Path = string.Empty,
				Message = exception is OperationCanceledException ? "nuget.org doesn’t answer." : $"nuget.org can’t be searched: {exception.Message}",
			});
		}
	}

	/// <summary>The address of the search is in an index, and can change.</summary>
	private async Task<string> FindSearchAsync(CancellationToken cancellation)
	{
		using var index = await GetAsync(Index, cancellation).ConfigureAwait(false);
		foreach (var resource in index.RootElement.GetProperty("resources").EnumerateArray())
		{
			if (Texts(resource, "@type").Any(static type => type.Split('/')[0] == SearchService)
			    && Uri.TryCreate(resource.GetProperty("@id").GetString(), UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps)
			{
				return address.GetLeftPart(UriPartial.Path);
			}
		}

		throw new KeyNotFoundException("It has no search.");
	}

	private async Task<JsonDocument> GetAsync(string address, CancellationToken cancellation)
	{
		using var response = await Client().GetAsync(new Uri(address), cancellation).ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
		return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false));
	}

	private HttpClient Client()
	{
		lock (_Gate)
		{
			if (_Client is null)
			{
				_Client = handler is null ? new() : new HttpClient(handler, disposeHandler: false);
				_Client.Timeout = TimeSpan.FromSeconds(10);
				_Client.MaxResponseContentBufferSize = 8 * 1024 * 1024;
				// Only the name of the app, nothing about this PC.
				_Client.DefaultRequestHeaders.UserAgent.ParseAdd("SharpSticks");
			}

			return _Client;
		}
	}

	private static FoundPackage? Read(JsonElement item)
	{
		if (Text(item, "id") is not { } id || !PackageVersion.IsId(id) || Text(item, "version") is not { } newest)
		{
			return null;
		}

		var versions = item.TryGetProperty("versions", out var all) && all.ValueKind == JsonValueKind.Array
			? all.EnumerateArray().Select(static version => Text(version, "version")).OfType<string>()
			: [];
		ImmutableArray<string> known =
		[
			..versions.Append(newest).Select(static version => version.Split('+')[0]).Where(PackageVersion.IsVersion)
				.Distinct(StringComparer.OrdinalIgnoreCase).OrderDescending(PackageVersion.Comparer).Take(MaxVersions),
		];
		return known.IsEmpty ? null : new()
		{
			Id = id,
			Versions = known,
			By = PackageText.Short(string.Join(", ", Texts(item, "owners")), MaxText),
			About = PackageText.Short(Text(item, "description") ?? string.Empty, MaxText),
		};
	}

	private static string? Text(JsonElement item, string name) =>
		item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	/// <summary>The service may give one text or a list of them.</summary>
	private static IEnumerable<string> Texts(JsonElement item, string name) => !item.TryGetProperty(name, out var value) ? []
		: value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Where(static entry => entry.ValueKind == JsonValueKind.String).Select(static entry => entry.GetString()!)
		: value.ValueKind == JsonValueKind.String ? [value.GetString()!]
		: [];

	public void Dispose() => _Client?.Dispose();
}

/// <summary>Texts that strangers have written into a package.</summary>
internal static class PackageText
{
	/// <summary>On one line, without anything that could change how the text around it looks.</summary>
	public static string Short(string text, int length)
	{
		var plain = string.Join(' ', string.Concat(text.Select(static c => char.IsControl(c) || char.IsSeparator(c) ? ' ' : c)
			.Where(static c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)).Split(' ', StringSplitOptions.RemoveEmptyEntries));
		return plain.Length <= length ? plain : plain[..(length - 1)].TrimEnd() + "…";
	}
}
