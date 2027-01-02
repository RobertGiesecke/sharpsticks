namespace SharpSticks.App;

/// <summary>The packages of a profile that the user hasn't let run on this PC yet, as a question.</summary>
internal sealed record PackageRequest
{
	public required ProfileEntry Profile { get; init; }
	public required ImmutableArray<PackageDto> Packages { get; init; }

	/// <summary>What is asked about, and what it means to say yes. One sentence or one package in each.</summary>
	public required ImmutableArray<string> Lines { get; init; }

	public string Title => $"Allow extensions for “{Profile.Name}”";

	/// <summary>The line to choose.</summary>
	public string Answer => $"Allow this on this PC, and start “{Profile.Name}”";

	public bool Equals(PackageRequest? other) => other is not null && Profile.IsSameAs(other.Profile) && Profile.Name == other.Profile.Name && Packages.SequenceEqual(other.Packages);
	public override int GetHashCode() => Packages.Length;
}

/// <summary>
/// Asks whether the code of others in a profile may run on this PC, where there is no editor to do it. The facts are those that the
/// editor shows, and nothing is built before the answer.
/// </summary>
internal sealed class PackageRequests : IDisposable
{
	/// <summary>The command that asks in a terminal.</summary>
	public const string Verb = "allow";

	/// <summary>The same words as on the page.</summary>
	private static readonly string[] _WhatTheyCan = ["A package can do everything you can do on this PC,", "and its code already runs while it is built."];

	/// <summary>The command for a profile, as a part of a sentence.</summary>
	public static string CommandFor(string path) => $"sharpsticks {Verb} \"{path}\"";

	private readonly ICustomBuilds _Builds;
	private readonly ProfileCatalog _Catalog;
	private readonly Lock _Gate = new();
	private readonly Dictionary<string, ImmutableArray<PackageDto>> _Waiting = new(ProfileIds.Comparer);

	public PackageRequests(ICustomBuilds builds, ProfileCatalog catalog)
	{
		(_Builds, _Catalog) = (builds, catalog);
		_Builds.Changed += OnBuild;
	}

	/// <summary><see cref="Open"/> is another one. Raised on any thread.</summary>
	public event Action? Changed;

	/// <summary>One for each profile that somebody wanted to start.</summary>
	public ImmutableArray<PackageRequest> Open
	{
		get
		{
			KeyValuePair<string, ImmutableArray<PackageDto>>[] waiting;
			lock (_Gate)
			{
				if (_Waiting.Count == 0)
				{
					return [];
				}

				waiting = [.._Waiting];
			}

			var profiles = _Catalog.Read();
			return
			[
				..from entry in waiting
				let profile = profiles.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, entry.Key))
				where profile is not null
				orderby profile.Name
				select Of(_Builds, profile, entry.Value),
			];
		}
	}

	private void OnBuild(CustomBuildReport report)
	{
		lock (_Gate)
		{
			if (report.State.PackagesToAgree.IsEmpty)
			{
				if (!_Waiting.Remove(report.ProfileId))
				{
					return;
				}
			}
			else if (_Waiting.TryGetValue(report.ProfileId, out var known) && known.SequenceEqual(report.State.PackagesToAgree))
			{
				return;
			}
			else
			{
				_Waiting[report.ProfileId] = report.State.PackagesToAgree;
			}
		}

		Changed?.Invoke();
	}

	/// <summary>Builds them in from now on. The packages are those that were shown, whatever the profile says by now.</summary>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	public void Allow(PackageRequest request)
	{
		_Builds.Agree(request.Packages);
		lock (_Gate)
		{
			_Waiting.Remove(request.Profile.Id ?? string.Empty);
		}

		Changed?.Invoke();
	}

	private static PackageRequest Of(ICustomBuilds builds, ProfileEntry profile, ImmutableArray<PackageDto> packages) => new() { Profile = profile, Packages = packages, Lines = Describe(builds, packages) };

	private static ImmutableArray<string> Describe(ICustomBuilds builds, ImmutableArray<PackageDto> packages)
	{
		var local = builds.Packages?.Local() ?? [];
		var lines = ImmutableArray.CreateBuilder<string>();
		PackageDto[] others = [..packages.Where(static package => package.Version != CustomBuildState.SourceVersion)];
		if (others.Length > 0)
		{
			lines.Add("These packages haven’t run on this PC yet:");
			foreach (var package in others)
			{
				var isHere = local.Any(known => package.Is(known.Id) && ProfileIds.Comparer.Equals(known.Version, package.Version));
				var by = isHere ? builds.Packages!.AboutOf(package.Id, package.Version)?.By : null;
				var before = builds.AllowedVersionOf(package.Id) is { } allowed ? $" ({allowed} is allowed)" : null;
				lines.Add($"{package.Id} {package.Version}, {(!isHere ? "from nuget.org" : by is { Length: > 0 } ? $"a file on this PC, made by {by}" : "a file on this PC that doesn’t say who made it")}{before}");
			}
		}

		foreach (var package in packages.Except(others))
		{
			lines.Add($"{package.Id} has code on this PC that SharpSticks didn’t create.");
		}

		lines.AddRange(_WhatTheyCan);
		return lines.DrainToImmutable();
	}

	/// <summary>Asks in a terminal.</summary>
	/// <param name="builds">Knows what is missing.</param>
	/// <param name="profile">Whose packages.</param>
	/// <param name="isAgreed">Says yes without asking, for a script.</param>
	/// <param name="input">Where the answer is typed.</param>
	/// <param name="output">Where the question is written.</param>
	/// <returns>Whether they may run now.</returns>
	public static bool Ask(ICustomBuilds builds, LoadedProfile profile, bool isAgreed, TextReader input, TextWriter output)
	{
		var packages = builds.Get(profile).PackagesToAgree;
		if (packages.IsEmpty)
		{
			output.WriteLine("This profile needs no permission.");
			return true;
		}

		foreach (var line in Describe(builds, packages))
		{
			output.WriteLine(line);
		}

		if (!isAgreed && !IsYes("Allow this on this PC?", input, output))
		{
			output.WriteLine("Nothing was changed.");
			return false;
		}

		builds.Agree(packages);
		output.WriteLine("Allowed.");
		return true;
	}

	/// <summary>Anything but a yes is a no, also the end of the input.</summary>
	internal static bool IsYes(string question, TextReader input, TextWriter output)
	{
		output.Write($"{question} [y/N] ");
		return input.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
	}

	public void Dispose() => _Builds.Changed -= OnBuild;
}
