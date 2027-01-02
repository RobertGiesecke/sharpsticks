using System.Text.Json;
using System.Text.Json.Serialization;

namespace SharpSticks.Profiles;

/// <summary>What nuget.org has said about one package.</summary>
public sealed record PackageLook
{
	/// <summary>When it was asked last.</summary>
	public required DateTimeOffset At { get; init; }

	/// <summary>There was no answer then. The rest is from the time before.</summary>
	public bool HasFailed { get; init; }

	/// <summary>With its previews, but without debug versions. Null if there is none with this id.</summary>
	public FoundPackage? Package { get; init; }

	/// <summary>What the newest release and the newest preview say about themselves, by version.</summary>
	public ImmutableDictionary<string, PackageAbout> About { get; init; } = ImmutableDictionary<string, PackageAbout>.Empty;

	/// <summary>An alpha or a beta, for example.</summary>
	public static bool IsPreview(string version) => version.Contains('-');
}

/// <summary>
/// Asks nuget.org by itself whether there are newer versions of packages: about each one at most once a day, and only while
/// somebody wants to know. It also knows which versions the user was told about. Both outlast the app.
/// </summary>
/// <param name="feed">nuget.org.</param>
/// <remarks>It never decides which packages it asks about. The id of one from a folder of the user must not get here.</remarks>
public sealed class PackageNews(IPackageFeed feed) : IDisposable
{
	private const int MaxTold = 500;

	private static readonly TimeSpan _Often = TimeSpan.FromDays(1);

	/// <summary>After no answer, for example without a network.</summary>
	private static readonly TimeSpan _Again = TimeSpan.FromHours(1);

	/// <summary>Nobody has used the package for so long.</summary>
	private static readonly TimeSpan _Forget = TimeSpan.FromDays(60);

	private readonly Lock _Gate = new();
	private readonly CancellationTokenSource _Over = new();

	/// <summary>Being asked about now.</summary>
	private readonly HashSet<string> _Running = new(ProfileIds.Comparer);

	/// <summary>All that somebody has wanted to know since the app runs.</summary>
	private readonly HashSet<string> _Wanted = new(ProfileIds.Comparer);

	private readonly Dictionary<string, PackageLook> _Looks = new(ProfileIds.Comparer);
	private readonly List<string> _Told = [];
	private bool _IsRead;
	private ITimer? _Next;

	/// <summary>The user wants it to ask by itself. Asked each time.</summary>
	public Func<bool> IsOn { get; init; } = static () => true;

	/// <summary>Gives back what <see cref="Keep"/> has got last. Null if there is nothing. Without it, all of this is known only as long as the app runs.</summary>
	public Func<string?>? Kept { get; init; }

	/// <summary>Keeps a text until the app runs again. It can get lost at any time.</summary>
	public Action<string>? Keep { get; init; }

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	/// <summary>Something else is known, or it is time to ask again. Raised on any thread.</summary>
	public event Action? Changed;

	/// <summary>nuget.org is being asked now, for tests.</summary>
	internal bool IsLooking
	{
		get
		{
			lock (_Gate)
			{
				return _Running.Count > 0;
			}
		}
	}

	/// <summary>What is known now. Asks nobody.</summary>
	public PackageLook? Of(string id)
	{
		lock (_Gate)
		{
			Read();
			return _Looks.GetValueOrDefault(id);
		}
	}

	/// <summary>Asks about those whose time has come, in the background. No answer is no fault: it is tried again later.</summary>
	/// <param name="ids">Packages that are from there.</param>
	public void LookSoon(ImmutableArray<string> ids)
	{
		if (ids.IsEmpty || !IsOn())
		{
			return;
		}

		string[] due;
		lock (_Gate)
		{
			if (_Over.IsCancellationRequested)
			{
				return;
			}

			Read();
			_Wanted.UnionWith(ids);
			due = [..ids.Where(id => !_Running.Contains(id) && (!_Looks.TryGetValue(id, out var look) || TimeOf(look) <= Clock.GetUtcNow())).Where(_Running.Add)];
			WaitForNext();
		}

		if (due.Length > 0)
		{
			_ = Task.Run(() => LookAsync(due));
		}
	}

	private async Task LookAsync(string[] due)
	{
		var isOther = false;
		foreach (var id in due)
		{
			try
			{
				var before = Of(id);
				isOther |= !IsSame(before, await LookAsync(id, _Over.Token).ConfigureAwait(false));
			}
			catch (ProfileException)
			{
				lock (_Gate)
				{
					_Looks[id] = (_Looks.GetValueOrDefault(id) ?? new PackageLook { At = default }) with { At = Clock.GetUtcNow(), HasFailed = true };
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
					_Running.Remove(id);
				}
			}
		}

		lock (_Gate)
		{
			WaitForNext();
		}

		if (isOther)
		{
			Changed?.Invoke();
		}
	}

	/// <summary>Asks at once, because the user wants to know.</summary>
	/// <exception cref="ProfileException">There is no answer.</exception>
	public async Task<PackageLook> LookAsync(string id, CancellationToken cancellation)
	{
		var found = await feed.LookAsync(id, cancellation).ConfigureAwait(false);
		var about = ImmutableDictionary.CreateBuilder<string, PackageAbout>();
		var versions = found?.Versions ?? [];
		foreach (var version in new[] { versions.FirstOrDefault(), versions.FirstOrDefault(static version => !PackageLook.IsPreview(version)) }.OfType<string>().Distinct())
		{
			if (await feed.AboutAsync(id, version, cancellation).ConfigureAwait(false) is { } says)
			{
				about[version] = says;
			}
		}

		var look = new PackageLook { At = Clock.GetUtcNow(), Package = found, About = about.ToImmutable() };
		lock (_Gate)
		{
			Read();
			_Looks[id] = look;
			Write();
		}

		return look;
	}

	/// <summary>Notes that the user is told about a version.</summary>
	/// <returns>Whether nobody has done that before.</returns>
	public bool Tell(string id, string version)
	{
		var entry = $"{id} {version}".ToLowerInvariant();
		lock (_Gate)
		{
			Read();
			if (_Told.Contains(entry))
			{
				return false;
			}

			_Told.Add(entry);
			Write();
			return true;
		}
	}

	private DateTimeOffset TimeOf(PackageLook look) =>
		// The clock of this PC may have been wrong then.
		look.At > Clock.GetUtcNow() ? DateTimeOffset.MinValue : look.At + (look.HasFailed ? _Again : _Often);

	private static bool IsSame(PackageLook? one, PackageLook other) => one is not null && Text(one) == Text(other);

	private static string Text(PackageLook look) =>
		// The number of downloads is another one each day.
		JsonSerializer.Serialize(look with { At = default, HasFailed = false, Package = look.Package is { } package ? package with { Downloads = 0 } : null }, PackageNewsJsonContext.Default.PackageLook);

	/// <summary>An editor can be open for days. Under the gate.</summary>
	private void WaitForNext()
	{
		var next = _Wanted.Where(id => !_Running.Contains(id)).Select(_Looks.GetValueOrDefault).OfType<PackageLook>().Select(TimeOf).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
		if (next == DateTimeOffset.MaxValue || _Over.IsCancellationRequested)
		{
			return;
		}

		var wait = next - Clock.GetUtcNow();
		_Next ??= Clock.CreateTimer(_ => Changed?.Invoke(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
		_Next.Change(wait > TimeSpan.FromSeconds(1) ? wait : TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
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
			if (Kept?.Invoke() is { } text && JsonSerializer.Deserialize(text, PackageNewsJsonContext.Default.PackageNewsRecord) is { } record)
			{
				foreach (var (id, look) in record.Looks ?? [])
				{
					_Looks[id] = look with { About = look.About ?? ImmutableDictionary<string, PackageAbout>.Empty };
				}

				_Told.AddRange(record.Told ?? []);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			// It is asked again, and told once more.
		}
	}

	// Under the gate.
	private void Write()
	{
		if (Keep is null)
		{
			return;
		}

		var oldest = Clock.GetUtcNow() - _Forget;
		try
		{
			Keep(JsonSerializer.Serialize(new()
			{
				Looks = _Looks.Where(look => look.Value.At > oldest).ToDictionary(), Told = [.._Told.TakeLast(MaxTold)],
			}, PackageNewsJsonContext.Default.PackageNewsRecord) + "\n");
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

/// <summary>What <see cref="PackageNews"/> keeps in its file.</summary>
internal sealed record PackageNewsRecord
{
	public Dictionary<string, PackageLook>? Looks { get; init; }
	public string[]? Told { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(PackageNewsRecord))]
internal sealed partial class PackageNewsJsonContext : JsonSerializerContext;
