using System.Text.Json;
using System.Text.Json.Serialization;

namespace SharpSticks.Profiles;

/// <summary>
/// The list of all extensions on nuget.org, kept on this PC. What fits the devices and games here is found in it, so nuget.org never
/// gets to know them: it is always asked for the whole list. By itself, that happens at most once a day, and only while an editor is
/// open. The list outlasts the app.
/// </summary>
/// <param name="feed">nuget.org.</param>
public sealed class PackageCatalog(IPackageFeed feed) : IDisposable
{
	private static readonly TimeSpan _Often = TimeSpan.FromDays(1);

	/// <summary>After no answer, for example without a network. Also how old the list may be when the user looks at it.</summary>
	private static readonly TimeSpan _Again = TimeSpan.FromHours(1);

	private readonly Lock _Gate = new();
	private readonly CancellationTokenSource _Over = new();
	private CatalogRecord _Known = new();
	private bool _IsRead;
	private bool _IsRunning;
	private bool _IsWanted;
	private ITimer? _Next;

	/// <summary>The user wants it to ask by itself. Asked each time.</summary>
	public Func<bool> IsOn { get; init; } = static () => true;

	/// <summary>Gives back what <see cref="Keep"/> has got last. Null if there is nothing. Without it, the list is only known as long as the app runs.</summary>
	public Func<string?>? Kept { get; init; }

	/// <summary>Keeps a text until the app runs again. It can get lost at any time.</summary>
	public Action<string>? Keep { get; init; }

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	/// <summary>The list is another one, or it is time to ask again. Raised on any thread.</summary>
	public event Action? Changed;

	/// <summary>nuget.org is being asked now, for tests.</summary>
	internal bool IsLooking
	{
		get
		{
			lock (_Gate)
			{
				return _IsRunning;
			}
		}
	}

	/// <summary>What is known now. Asks nobody.</summary>
	public ImmutableArray<FoundPackage> Known
	{
		get
		{
			lock (_Gate)
			{
				Read();
				return _Known.Packages.OrEmpty();
			}
		}
	}

	/// <summary>What the newest version of each package with a tag for a device or a game says it needs. Asks nobody.</summary>
	/// <returns>By id and version. A package that isn't in it hasn't been read yet.</returns>
	public ImmutableDictionary<string, string> Needs
	{
		get
		{
			lock (_Gate)
			{
				Read();
				return _Known.Needs ?? ImmutableDictionary<string, string>.Empty;
			}
		}
	}

	/// <summary>The entry of a package in <see cref="Needs"/>.</summary>
	public static string KeyOf(FoundPackage package) => $"{package.Id} {package.Versions[0]}".ToLowerInvariant();

	/// <summary>Asks for the list in the background if its time has come. No answer is no fault: it is tried again later.</summary>
	public void LookSoon()
	{
		if (!IsOn())
		{
			return;
		}

		lock (_Gate)
		{
			if (_Over.IsCancellationRequested)
			{
				return;
			}

			Read();
			_IsWanted = true;
			if (_IsRunning || TimeOfNext() > Clock.GetUtcNow())
			{
				WaitForNext();
				return;
			}

			_IsRunning = true;
		}

		_ = Task.Run(async () =>
		{
			var isOther = false;
			try
			{
				isOther = await LookAsync(_Over.Token).ConfigureAwait(false);
			}
			catch (ProfileException)
			{
				lock (_Gate)
				{
					_Known = _Known with { FailedAt = Clock.GetUtcNow() };
					Write();
				}
			}
			catch (OperationCanceledException)
			{
				// The app ends.
			}
			finally
			{
				lock (_Gate)
				{
					_IsRunning = false;
					WaitForNext();
				}
			}

			if (isOther)
			{
				Changed?.Invoke();
			}
		});
	}

	/// <summary>The whole list for the user, who wants to see it now. It can be an hour old.</summary>
	/// <exception cref="ProfileException">There is no answer, and nothing is known from before.</exception>
	public async Task<ImmutableArray<FoundPackage>> AllAsync(CancellationToken cancellation)
	{
		lock (_Gate)
		{
			Read();
			var now = Clock.GetUtcNow();
			if (_Known.Packages is not null && _Known.At <= now && now - _Known.At < _Again)
			{
				return _Known.Packages.OrEmpty();
			}
		}

		try
		{
			var all = await feed.SearchAsync(string.Empty, cancellation).ConfigureAwait(false);
			bool isOther;
			lock (_Gate)
			{
				isOther = Take(all, null);
			}

			if (isOther)
			{
				// Whoever shows what fits also needs what the new ones say, which LookSoon asks for.
				Changed?.Invoke();
			}

			return all;
		}
		catch (ProfileException) when (!Known.IsEmpty)
		{
			return Known;
		}
	}

	/// <returns>Whether something is different now.</returns>
	private async Task<bool> LookAsync(CancellationToken cancellation)
	{
		var all = await feed.SearchAsync(string.Empty, cancellation).ConfigureAwait(false);
		var before = Needs;
		var needs = ImmutableDictionary.CreateBuilder<string, string>();
		foreach (var package in all.Where(static package => IsForSomething(package)))
		{
			// About every one that could be suggested to anybody, so the questions say nothing about this PC.
			var key = KeyOf(package);
			if (before.TryGetValue(key, out var known))
			{
				needs[key] = known;
				continue;
			}

			try
			{
				needs[key] = (await feed.AboutAsync(package.Id, package.Versions[0], cancellation).ConfigureAwait(false))?.Needs ?? string.Empty;
			}
			catch (ProfileException)
			{
				// It isn't suggested until this is known, with the next look.
			}
		}

		lock (_Gate)
		{
			return Take(all, needs.ToImmutable());
		}
	}

	private static bool IsForSomething(FoundPackage package) => PackageFit.Of(package.Tags) is { IsForDevices: true } or { IsForGames: true };

	/// <summary>Under the gate.</summary>
	/// <param name="needs">Null for those known before.</param>
	private bool Take(ImmutableArray<FoundPackage> all, ImmutableDictionary<string, string>? needs)
	{
		var before = _Known;
		var known = needs ?? before.Needs ?? ImmutableDictionary<string, string>.Empty;
		var now = Clock.GetUtcNow();
		var isPart = all.Any(package => IsForSomething(package) && !known.ContainsKey(KeyOf(package)));
		_Known = new()
		{
			At = now, Packages = all, Needs = known,
			// Without what the new ones need, the list isn't complete. After a question about that, there was no answer for some.
			Due = !isPart ? now + _Often : needs is null ? now : now + _Again,
		};
		Write();
		return Text(before) != Text(_Known);

		// The number of downloads is another one each day.
		static string Text(CatalogRecord record) => JsonSerializer.Serialize(new()
		{
			Packages = [..record.Packages.OrEmpty().Select(static package => package with { Downloads = 0 }).OrderBy(static package => package.Id, ProfileIds.Comparer)],
		}, PackageCatalogJsonContext.Default.CatalogRecord) + string.Join('\n', (record.Needs ?? ImmutableDictionary<string, string>.Empty).OrderBy(static need => need.Key, StringComparer.Ordinal));
	}

	/// <summary>Under the gate.</summary>
	private DateTimeOffset TimeOfNext()
	{
		var now = Clock.GetUtcNow();
		// The clock of this PC may have been wrong then.
		var failed = _Known.FailedAt is { } at && at <= now ? at + _Again : DateTimeOffset.MinValue;
		var due = _Known.Packages is null || _Known.At > now ? DateTimeOffset.MinValue : _Known.Due;
		return failed > due ? failed : due;
	}

	/// <summary>An editor can be open for days. Under the gate.</summary>
	private void WaitForNext()
	{
		if (!_IsWanted || _Over.IsCancellationRequested)
		{
			return;
		}

		var wait = TimeOfNext() - Clock.GetUtcNow();
		var least = TimeSpan.FromSeconds(1);
		_Next ??= Clock.CreateTimer(_ => Changed?.Invoke(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
		_Next.Change(wait > least ? wait : least, Timeout.InfiniteTimeSpan);
	}

	// Under the gate.
	private void Read()
	{
		if (_IsRead)
		{
			return;
		}

		_IsRead = true;
		try
		{
			if (Kept?.Invoke() is { } text && JsonSerializer.Deserialize(text, PackageCatalogJsonContext.Default.CatalogRecord) is { } record)
			{
				_Known = record with
				{
					Packages = record.Packages is { } packages
						? [..packages.OrEmpty().Where(static package => package is { Id: not null, Versions.IsDefaultOrEmpty: false })
							.Select(static package => package with { Tags = package.Tags.OrEmpty(), Owners = package.Owners.OrEmpty(), By = package.By ?? string.Empty, About = package.About ?? string.Empty, Title = package.Title ?? string.Empty })]
						: null,
				};
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			// It is asked for again.
		}
	}

	// Under the gate.
	private void Write()
	{
		try
		{
			Keep?.Invoke(JsonSerializer.Serialize(_Known, PackageCatalogJsonContext.Default.CatalogRecord) + "\n");
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// It is known as long as the app runs.
		}
	}

	public void Dispose()
	{
		_Over.Cancel();
		lock (_Gate)
		{
			_Next?.Dispose();
		}
	}
}

/// <summary>What <see cref="PackageCatalog"/> keeps in its file.</summary>
internal sealed record CatalogRecord
{
	public DateTimeOffset At { get; init; }
	public DateTimeOffset? FailedAt { get; init; }

	/// <summary>Null before the first answer.</summary>
	public ImmutableArray<FoundPackage>? Packages { get; init; }

	/// <summary>The lowest version of SharpSticks by <see cref="PackageCatalog.KeyOf"/>. Empty for one that doesn't say.</summary>
	public ImmutableDictionary<string, string>? Needs { get; init; }

	/// <summary>When to ask for the list again.</summary>
	public DateTimeOffset Due { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(CatalogRecord))]
internal sealed partial class PackageCatalogJsonContext : JsonSerializerContext;
