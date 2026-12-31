using System.Collections.Immutable;
using System.Net;
using System.Text.Json;
using System.Xml;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Searches nuget.org. Whatever it answers was written by strangers, so ids and versions are checked and texts shortened.</summary>
/// <param name="handler">Answers in place of the network, for tests.</param>
internal sealed class NuGetFeed(HttpMessageHandler? handler = null) : IPackageFeed, IDisposable
{
	/// <summary>What a package has in its tags to be found here. The projects that the app creates have it.</summary>
	// The only place with this text. Everything else, the README and the tests included, takes it from here.
	// The name is confirmed and stays as it is: a package that was published with it would not be found under another one.
	public const string Tag = "sharpsticks-extension";

	private const string Index = "https://api.nuget.org/v3/index.json";
	private const string SearchService = "SearchQueryService";
	private const string VersionsService = "PackageBaseAddress";
	private const int MaxFound = 30;
	private const int MaxVersions = 50;

	/// <summary>Of a single package. Its releases must not be lost behind many previews.</summary>
	private const int MaxVersionsOfOne = 1000;

	private const int MaxText = 300;

	private readonly Lock _Gate = new();
	private HttpClient? _Client;
	private string? _Search;
	private string? _Versions;

	public async Task<ImmutableArray<FoundPackage>> SearchAsync(string text, CancellationToken cancellation)
	{
		var found = await AskAsync($"tags:{Tag} {Plain(text)}".TrimEnd(), MaxFound, cancellation).ConfigureAwait(false);
		return [..found.Where(static package => package.HasTag).Select(static package => package.Package)];
	}

	public async Task<FoundPackage?> FindAsync(string id, CancellationToken cancellation) => !PackageVersion.IsId(id) ? null
		: (await AskAsync($"packageid:{id}", 1, cancellation).ConfigureAwait(false)).Select(static found => found.Package)
			.FirstOrDefault(package => string.Equals(package.Id, id, StringComparison.OrdinalIgnoreCase));

	// The search, because the list that a build uses also has the versions that their maker has withdrawn.
	public async Task<FoundPackage?> LookAsync(string id, CancellationToken cancellation)
	{
		if (!PackageVersion.IsId(id))
		{
			return null;
		}

		var found = (await AskAsync($"packageid:{id}", 1, cancellation, withPreviews: true).ConfigureAwait(false)).Select(static found => found.Package)
			.FirstOrDefault(package => string.Equals(package.Id, id, StringComparison.OrdinalIgnoreCase));
		ImmutableArray<string> versions = [..found?.Versions.Where(static version => PackageVersion.NumberOf(version) is null) ?? []];
		return found is null || versions.IsEmpty ? null : found with { Versions = versions };
	}

	public async Task<PackageAbout?> AboutAsync(string id, string version, CancellationToken cancellation)
	{
		if (!PackageVersion.IsId(id) || !PackageVersion.IsVersion(version))
		{
			return null;
		}

		try
		{
			var service = _Versions ??= await FindServiceAsync(VersionsService, cancellation).ConfigureAwait(false);
			var name = id.ToLowerInvariant();
			using var description = new MemoryStream(await GetBytesAsync($"{service.TrimEnd('/')}/{name}/{PackageVersion.Release(version).ToLowerInvariant()}/{name}.nuspec", cancellation).ConfigureAwait(false));
			return PackageDescription.Read(description).About;
		}
		catch (Exception exception) when (exception is XmlException or HttpRequestException { StatusCode: HttpStatusCode.NotFound } && _Versions is not null)
		{
			return null;
		}
		catch (Exception exception) when (IsUnavailable(exception, cancellation))
		{
			_Versions = null;
			throw Unavailable(exception);
		}
	}

	// Unlike the search for extensions, this also knows previews.
	public async Task<bool> HasVersionAsync(string id, string version, CancellationToken cancellation)
	{
		if (!PackageVersion.IsId(id))
		{
			return false;
		}

		try
		{
			var service = _Versions ??= await FindServiceAsync(VersionsService, cancellation).ConfigureAwait(false);
			using var answer = await GetAsync($"{service.TrimEnd('/')}/{id.ToLowerInvariant()}/index.json", cancellation).ConfigureAwait(false);
			return Texts(answer.RootElement, "versions").Contains(version, StringComparer.OrdinalIgnoreCase);
		}
		catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound && _Versions is not null)
		{
			// There is no such package.
			return false;
		}
		catch (Exception exception) when (IsUnavailable(exception, cancellation))
		{
			_Versions = null;
			throw Unavailable(exception);
		}
	}

	private static bool IsUnavailable(Exception exception, CancellationToken cancellation) => !cancellation.IsCancellationRequested
		&& exception is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException;

	private static ProfileException Unavailable(Exception exception) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error, Code = "feed.unavailable", Path = string.Empty,
		Message = exception is OperationCanceledException ? "nuget.org doesn’t answer." : $"nuget.org can’t be searched: {exception.Message}",
	});

	/// <summary>Without what the search would take for one of its commands, such as "owner:".</summary>
	private static string Plain(string text) => string.Join(' ', text.Replace(':', ' ').Replace('"', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));

	private async Task<List<(FoundPackage Package, bool HasTag)>> AskAsync(string query, int take, CancellationToken cancellation, bool withPreviews = false)
	{
		try
		{
			var search = _Search ??= await FindServiceAsync(SearchService, cancellation).ConfigureAwait(false);
			using var answer = await GetAsync($"{search}?q={Uri.EscapeDataString(query)}&take={take}&prerelease={(withPreviews ? "true" : "false")}&semVerLevel=2.0.0", cancellation).ConfigureAwait(false);
			var found = new List<(FoundPackage, bool)>();
			foreach (var item in answer.RootElement.GetProperty("data").EnumerateArray())
			{
				if (Read(item, withPreviews ? MaxVersionsOfOne : MaxVersions) is { } package)
				{
					found.Add((package, Texts(item, "tags").Contains(Tag, StringComparer.OrdinalIgnoreCase)));
				}
			}

			return found;
		}
		catch (Exception exception) when (IsUnavailable(exception, cancellation))
		{
			// Perhaps the service has moved.
			_Search = null;
			throw Unavailable(exception);
		}
	}

	/// <summary>The addresses of the services are in an index, and can change.</summary>
	private async Task<string> FindServiceAsync(string service, CancellationToken cancellation)
	{
		using var index = await GetAsync(Index, cancellation).ConfigureAwait(false);
		foreach (var resource in index.RootElement.GetProperty("resources").EnumerateArray())
		{
			if (Texts(resource, "@type").Any(type => type.Split('/')[0] == service)
			    && Uri.TryCreate(resource.GetProperty("@id").GetString(), UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps)
			{
				return address.GetLeftPart(UriPartial.Path);
			}
		}

		throw new KeyNotFoundException($"It has no {service}.");
	}

	private async Task<JsonDocument> GetAsync(string address, CancellationToken cancellation) => JsonDocument.Parse(await GetBytesAsync(address, cancellation).ConfigureAwait(false));

	private async Task<byte[]> GetBytesAsync(string address, CancellationToken cancellation)
	{
		using var response = await Client().GetAsync(new Uri(address), cancellation).ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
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

	private static FoundPackage? Read(JsonElement item, int maxVersions)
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
				.Distinct(StringComparer.OrdinalIgnoreCase).OrderDescending(PackageVersion.Comparer).Take(maxVersions),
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
		return Cut(plain, length);
	}

	/// <summary>The same with its lines, of which no two empty ones follow each other.</summary>
	public static string Lines(string text, int length)
	{
		List<string> lines = [];
		foreach (var line in text.ReplaceLineEndings("\n").Split('\n').Select(line => Short(line, length)))
		{
			if (line.Length > 0 || lines is [.., { Length: > 0 }])
			{
				lines.Add(line);
			}
		}

		return Cut(string.Join('\n', lines).TrimEnd(), length);
	}

	private static string Cut(string text, int length)
	{
		if (text.Length <= length)
		{
			return text;
		}

		// Not in the middle of a character.
		var end = char.IsHighSurrogate(text[length - 2]) ? length - 2 : length - 1;
		return text[..end].TrimEnd() + "…";
	}
}
