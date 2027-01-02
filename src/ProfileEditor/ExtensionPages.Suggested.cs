using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// What fits the devices and games of a profile, and what an extension is for.
public static partial class ExtensionPages
{
	private const string ForGames = "games";
	private const string ForDevices = "devices";

	/// <summary>More of them for one device or program are only in "Add extension".</summary>
	internal const int MaxSuggested = 3;

	private static ImmutableArray<PickerFilter> Filters { get; } =
	[
		new("All", null, string.Empty, "List all extensions."),
		new("For games", ForGames, "No extension here is for a game.", "List only extensions for a game or another program."),
		new("For devices", ForDevices, "No extension here is for a device.", "List only extensions for devices."),
	];

	/// <summary>"Add extension" with all that fits one device or program at the top.</summary>
	/// <param name="name">What they are for, as the profile calls it.</param>
	internal static PickerPage AddFor(Workspace work, string name, ImmutableArray<SuggestedPackage> fits) => Add(work, $"For {name}", fits);

	/// <summary>What fits the profile, also what the user doesn't want to be suggested: here it was looked for.</summary>
	private static ImmutableArray<SuggestedPackage> FitsProfile(Workspace work)
	{
		var fits = ExtensionFits.ForProfile(work);
		return [..work.Code!.Extensions.Suggestions.All.Where(package => fits(package.Fit)).OrderByDescending(static package => package.IsLocal).ThenByDescending(static package => package.Downloads)];
	}

	private static PickerPage Add(Workspace work, string heading, ImmutableArray<SuggestedPackage> fits)
	{
		var others = work.Code!.Extensions.Others;
		return new()
		{
			Title = "Search nuget.org and this PC, or type a path to a .cs or .nupkg file",
			Items =
			[
				..fits.Select(package => others.FirstOrDefault(other => ProfileIds.Comparer.Equals(other.Id, package.Id)) is { } here
					? OnThisPc(work, here) with { Group = heading, KeepsHeading = true }
					: Online(work, package, () => ChooseOnline(work, package)) with { Group = heading, KeepsHeading = true }),
				..others.Where(other => !fits.Any(package => ProfileIds.Comparer.Equals(package.Id, other.Id))).Select(package => OnThisPc(work, package)),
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
	private static PickerItem Online(Workspace work, SuggestedPackage package, Func<PickerPage?> choose) => Described(work, new()
	{
		Text = package.Id,
		Sub = package.IsPreview ? package.About.Length > 0 ? $"preview · {package.About}" : "preview" : package.About,
		Category = package.Version ?? string.Empty,
		Choose = choose,
	}, package.Fit, package.Title, package.By);

	/// <summary>Says in the line what the extension is for, and has it found by that.</summary>
	private static PickerItem Described(Workspace work, PickerItem item, PackageFit fit, string title, string? by)
	{
		var words = fit.Words(ExtensionFits.ProgramsOf(work));
		ImmutableArray<string> parts = [..words.IsEmpty ? [] : new[] { $"for {string.Join(", ", words)}" }, ..title.Length > 0 ? [title] : Array.Empty<string>(), ..item.Sub.Length > 0 ? [item.Sub] : Array.Empty<string>()];
		return item with
		{
			Sub = string.Join(" · ", parts),
			Kinds = [..fit.IsForGames ? [ForGames] : Array.Empty<string>(), ..fit.IsForDevices ? [ForDevices] : Array.Empty<string>()],
			Words = [..words, ..fit.Games.Select(static game => $"{game}.exe"), ..fit.Games.Select(static game => game.Replace('-', ' ')), ..by is { Length: > 0 } ? [by] : Array.Empty<string>()],
		};
	}

	/// <summary>
	/// The question before a suggested extension is added. The user has said for which profiles already, so it is only about who has
	/// made it and what its code may do.
	/// </summary>
	internal static PickerPage AddSuggested(Workspace work, SuggestedPackage package, bool isGlobal) => new()
	{
		Title = isGlobal ? $"Add {package.Id} for all profiles?" : $"Add {package.Id} to {work.Document.Name}?",
		IsFixed = true,
		Note = FromText(package),
		Items =
		[
			new()
			{
				Text = "Add",
				Choose = () =>
				{
					// The list says how it went.
					_ = AddSuggestedAsync(work, package, isGlobal);
					return null;
				},
			},
			PickerItem.Cancel,
		],
	};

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
		: package.IsOurs ? $"{package.Id} {package.Version} is by SharpSticks, from nuget.org. Its code {WhatCodeMay}"
		: $"{MadeText(package)} {WhatThisMay}";

	private static string MadeText(SuggestedPackage package) =>
		$"{package.Id} {package.Version}{(package.IsPreview ? ", a preview," : null)} is from {(package.By.Length > 0 ? $"{package.By} on nuget.org" : "nuget.org")}. Only add it if you trust them.";
}
