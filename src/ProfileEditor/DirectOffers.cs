using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What extensions offer and a condition can read at once, without a state for it, see <see cref="DirectSources"/>.</summary>
internal static class DirectOffers
{
	private sealed class OfPage
	{
		public CustomKinds? Kinds { get; set; }
		public ImmutableSortedDictionary<string, DeviceDto>? Devices { get; set; }

		/// <summary>By the id that each has as soon as something reads it.</summary>
		public Dictionary<string, CustomOffer> Offers { get; set; } = [];

		/// <summary>Those that an expression had. Without its extension, nothing else could bring one of them back.</summary>
		public Dictionary<string, ComputedSourceDto> Seen { get; } = [];
	}

	private static readonly ConditionalWeakTable<Workspace, OfPage> _Pages = [];

	private static OfPage Page(Workspace work)
	{
		var page = _Pages.GetValue(work, static _ => new());
		if (!ReferenceEquals(page.Kinds, work.Kinds) || !ReferenceEquals(page.Devices, work.Document.Devices))
		{
			(page.Kinds, page.Devices, page.Offers) = (work.Kinds, work.Document.Devices, []);
			foreach (var offer in CustomOffer.Of(PickerCustom.Schemas(work, CustomCategories.Source), work.Document))
			{
				if (IdOf(work.Document, offer) is { } id)
				{
					page.Offers.TryAdd(id, offer);
				}
			}
		}

		return page;
	}

	/// <summary>Everything that there is, by id.</summary>
	public static IReadOnlyDictionary<string, CustomOffer> All(Workspace work) => Page(work).Offers;

	/// <summary>The id it has if something reads it directly. Null if somebody has to set something up first.</summary>
	public static string? IdOf(ProfileDocument document, CustomOffer offer) =>
		offer.Name is not null && offer.NewValues(document) is var values && DirectSources.EntryOf(offer.Schema, values) is not null
			? DirectSources.IdOf(offer.Schema.Type, offer.Schema.Package, values)
			: null;

	/// <summary>What a condition gets for this offer: the state that the profile has of it, or else the offer itself. Null if that can't be read yet.</summary>
	public static Picked<object>? Pick(ProfileDocument document, CustomOffer offer) =>
		ComputedInputs.IdOf(document, offer) is { } state ? new(Reference(offer.Schema, state))
		: IdOf(document, offer) is { } id ? new(Reference(offer.Schema, id), changed => Add(changed, offer))
		: null;

	public static object Reference(CustomSchema schema, string id) => schema.Output == CustomOutputs.Button ? new ComputedButtonSourceDto { Source = id } : new ComputedAxisSourceDto { Source = id };

	private static ProfileDocument Add(ProfileDocument document, CustomOffer offer) => DirectSources.Add(document, offer.Schema.Type, offer.Schema.Package, offer.NewValues(document)).Document;

	/// <summary>Keeps in mind what an expression has.</summary>
	public static void Remember(Workspace work, string id)
	{
		if (DirectSources.IsDirect(id) && ComputedInputs.Find(work.Document, id) is { } source)
		{
			Page(work).Seen[id] = source;
		}
	}

	/// <summary>Adds what an expression reads and the profile doesn't have. Null if there is nothing to add.</summary>
	public static Func<ProfileDocument, ProfileDocument>? Prepare(Workspace work, ButtonSourceDto tree)
	{
		string[] missing = [..Expressions.Inputs(tree).Select(ComputedInputs.IdIn).OfType<string>().Where(id => DirectSources.IsDirect(id) && ComputedInputs.Find(work.Document, id) is null).Distinct()];
		if (missing.Length == 0)
		{
			return null;
		}

		var page = Page(work);
		return document => missing.Aggregate(document, (changed, id) => page.Offers.TryGetValue(id, out var offer) ? Add(changed, offer)
			: page.Seen.TryGetValue(id, out var source) ? DirectSources.Add(changed, source.Type, source.Package, source.Settings).Document
			: changed);
	}

	/// <summary>What the lists and formulas call it, and the group it is in: "Decoupled" of "Star Citizen", or "Zoom" of "Left stick, Virpil".</summary>
	public static (string Name, string Group) NameOf(ProfileDocument document, CustomKinds kinds, ComputedSourceDto source)
	{
		var extension = source.Package is { } package ? ReportedThings.NameOf(kinds, package) : RouteText.OwnCode;
		var schema = ComputedInputs.Schema(kinds, source);
		if (DirectSources.EntryOf(schema, source.Settings) is not { } entry)
		{
			// Its extension isn't there, or has no such entry any more.
			return (CustomNames.OfOutput(document, source), extension);
		}

		var isTwice = schema!.Entries.OrEmpty().Count(other => other.Name == entry.Name) > 1;
		return (isTwice && entry.Group is { Length: > 0 } heading ? $"{heading}: {entry.Name}" : entry.Name,
			ComputedInputs.DevicesOf(document, schema, source) is { } devices ? $"{devices}, {extension}" : extension);
	}

	/// <summary>Where it is read. Null if that is nowhere.</summary>
	public static Place? ReaderOf(Workspace work, string id) => ControlsModel.Uses(work, ComputedInputs.Group, ComputedInputs.Origin(id)) is [var first, ..] ? first.Place : null;

	/// <summary>The list of everything that its extension reports, with this one chosen.</summary>
	public static Place PlaceOf(Workspace work, string id)
	{
		var source = ComputedInputs.Find(work.Document, id);
		if (source?.Package is { } package && ReportedThings.GroupOf(package) is var group && ReportedThings.Of(work, group).FirstOrDefault(thing => thing.Values.Any(value => IdOf(work.Document, value.Offer) == id)) is { } thing)
		{
			return ReportedThings.PlaceOf(work, group) with { Origin = thing.Origin };
		}

		return new() { Profile = work.ProfileId, Mode = work.Layer.Id, Tab = EditorTab.Profile, Extension = source?.Package };
	}

	/// <summary>Why a state has to stay one. Null if what uses it can read the extension itself.</summary>
	public static string? WhyState(Workspace work, string id)
	{
		var uses = ControlsModel.Uses(work, ComputedInputs.Group, ComputedInputs.Origin(id));
		return uses.Count == 0 ? "Nothing uses it yet."
			: DirectSources.Instead(work.Document, id) is not null ? null
			: uses.FirstOrDefault(static use => use.Route is not null) is { } use ? $"“{use.Text}” needs it as a state."
			: "Something that uses it needs it as a state.";
	}
}
