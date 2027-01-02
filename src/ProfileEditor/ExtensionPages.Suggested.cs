using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// What fits the devices and games of a profile, and what an extension is for.
public static partial class ExtensionPages
{
	private const string ForGames = "games";
	private const string ForDevices = "devices";
	private const string ForAll = "For your devices and programs";

	private static ImmutableArray<PickerFilter> Filters { get; } =
	[
		new("All", null, string.Empty, "List all extensions."),
		new("For games", ForGames, "No extension here is for a game.", "List only extensions for a game or another program."),
		new("For devices", ForDevices, "No extension here is for a device.", "List only extensions for devices."),
	];

	/// <summary>"Add extension" with all that fits one device or program at the top.</summary>
	/// <param name="name">What they are for, as the profile calls it.</param>
	internal static PickerPage AddFor(Workspace work, string name, ImmutableArray<SuggestedPackage> fits) => Add(work, $"For {ExtensionTags.WithoutExe(name)}", fits);

	/// <summary>The same with what fits some devices first, and then all else that fits something here.</summary>
	internal static PickerPage AddFor(Workspace work, IEnumerable<ConnectedDevice> devices)
	{
		ImmutableArray<SuggestedPackage> first = [..devices.SelectMany(device => work.Code!.Extensions.Suggestions.For(device)).DistinctBy(static package => package.Id, ProfileIds.Comparer)];
		return Add(work, ForAll, [..first, ..FitsAny(work).Where(package => !first.Any(other => ProfileIds.Comparer.Equals(other.Id, package.Id)))]);
	}

	/// <summary>What fits the profile or a connected device, also what the user doesn't want to be suggested: here it was looked for.</summary>
	private static ImmutableArray<SuggestedPackage> FitsAny(Workspace work)
	{
		var fits = ExtensionFits.ForProfile(work);
		return [..work.Code!.Extensions.Suggestions.All.Where(package => fits(package.Fit)).OrderByDescending(static package => package.IsLocal).ThenByDescending(static package => package.Downloads)];
	}

	private static PickerPage Add(Workspace work, string heading, ImmutableArray<SuggestedPackage> fits)
	{
		var others = work.Code!.Extensions.Others;
		var words = ExtensionFits.WordsFor(work);
		return new()
		{
			Title = "Search nuget.org and this PC, or type a path to a .cs or .nupkg file",
			Items =
			[
				..fits.Select(package => (others.FirstOrDefault(other => ProfileIds.Comparer.Equals(other.Id, package.Id)) is { } here ? OnThisPc(work, words, here) : Online(work, words, package))
					with { Group = heading, KeepsHeading = true, Choose = () => AddSuggested(work, package) }),
				..others.Where(other => !fits.Any(package => ProfileIds.Comparer.Equals(package.Id, other.Id))).Select(package => OnThisPc(work, words, package)),
			],
			Filters = Filters,
			SearchName = NuGet,
			// A path says much about this PC, so it isn't sent anywhere.
			Search = async typed => IsPath(typed) ? new([]) : await SearchAsync(work, async list => [..(await list.SearchAsync(typed)).Where(found => !fits.Any(package => !package.IsLocal && ProfileIds.Comparer.Equals(package.Id, found.Id)))],
				typed.Length == 0 ? "No other extensions are on nuget.org." : fits.IsEmpty ? "Nothing on nuget.org fits." : "Nothing else on nuget.org fits."),
			Create = typed => IsPath(typed) ? FromFile(work, typed) :
			[
				new() { Text = NewText(typed), Sub = "code of your own", IsNew = true, Choose = () => New(work, typed) },
				new() { Text = "From a file…", Sub = "a script or a .nupkg file on this PC", IsNew = true, Choose = () => File(work) },
			],
		};
	}

	/// <summary>A line for an extension on nuget.org.</summary>
	/// <param name="words">See <see cref="ExtensionFits.WordsFor"/>.</param>
	private static PickerItem Online(Workspace work, Func<PackageFit, ImmutableArray<string>> words, SuggestedPackage package) =>
		Described(package, words(package.Fit), package.Version ?? string.Empty, package.IsPreview ? "preview" : null, () => ChooseOnline(work, package));

	/// <summary>A line that says what the extension is for, and that is found by it.</summary>
	/// <param name="state">What else there is to know before what it says about itself.</param>
	private static PickerItem Described(SuggestedPackage package, ImmutableArray<string> words, string version, string? state, Func<PickerPage?> choose)
	{
		var (fit, isFor) = (package.Fit, string.Join(", ", words));
		return new()
		{
			Text = package.Id,
			Sub = string.Join(" · ", new[] { isFor.Length > 0 ? $"for {isFor}" : null, state, package.Title, package.About }.Where(static part => !string.IsNullOrEmpty(part))),
			Category = version,
			Kinds = [..fit.IsForGames ? [ForGames] : Array.Empty<string>(), ..fit.IsForDevices ? [ForDevices] : Array.Empty<string>()],
			Words = [..words, ..fit.Games.Select(static game => $"{game}.exe"), ..fit.Games.Select(static game => game.Replace('-', ' ')), ..ExtensionFits.MakerOf(package) is { Length: > 0 } maker ? [maker] : Array.Empty<string>()],
			Of = new CardSubject.Found(package, version, isFor),
			Choose = choose,
		};
	}

	/// <summary>The question before a suggested extension is added: who has made it, what its code may do, and which profiles get it.</summary>
	/// <param name="isGlobal">The user has clicked the answer for all profiles already, so that one has the focus.</param>
	internal static PickerPage AddSuggested(Workspace work, SuggestedPackage package, bool isGlobal = false)
	{
		return new()
		{
			Title = $"Add {package.Id}?",
			IsFixed = true,
			StartsOn = isGlobal ? 1 : 0,
			Note = package.IsOwnCode ? WhatItMay : FromText(package),
			Items =
			[
				new() { Text = "Add to this profile", Choose = () => Do(AddSuggestedAsync(work, package, false)) },
				new() { Text = "Add for all profiles", Choose = () => Do(AddSuggestedAsync(work, package, true)) },
				..work.Code!.Extensions.Suggestions.CanHide(package.Id) ? [new() { Text = "Don’t suggest", Choose = () => Do(work.Code!.Extensions.DontSuggestAsync(package.Id)) }] : Array.Empty<PickerItem>(),
				PickerItem.Cancel,
			],
		};

		// A notice or the list says how it went.
		static PickerPage? Do(Task doing) => null;
	}

	/// <summary>The same without a question, for the user's own code.</summary>
	internal static async Task AddSuggestedAsync(Workspace work, SuggestedPackage package, bool isGlobal)
	{
		// The newest version on this PC, or the code itself. Of nuget.org the one that was shown.
		if (await AddAndShowAsync(work, package.Id, work.Code!.Extensions.AddAsync(package.Id, isGlobal, package.IsOwnCode ? null : package.Version)))
		{
			work.Say(isGlobal ? $"All profiles have {package.Id} now." : $"{work.Document.Name} has {package.Id} now.");
		}
	}

	/// <summary>Who has made it, where it is from, and what its code may do.</summary>
	private static string FromText(SuggestedPackage package) => package.IsLocal ? $"{FileText($"{package.Id} {package.Version}", package.By)} {WhatThisMay}"
		: package.IsOurs ? $"{package.Id} {package.Version} is made by SharpSticks, from nuget.org. Its code {WhatCodeMay}"
		: $"{MadeText(package)} {WhatThisMay}";

	private static string MadeText(SuggestedPackage package) =>
		$"{package.Id} {package.Version}{(package.IsPreview ? ", a preview," : null)} is {(package.By.Length > 0 ? $"made by {package.By}, " : null)}from nuget.org. Only add it if you trust them.";
}
