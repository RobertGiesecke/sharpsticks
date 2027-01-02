using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The profiles of this PC by their names, for the steps that start one: a profile only has the id of the other.</summary>
public sealed class ProfileNames
{
	private static readonly ProfileNames _OfPage = new();
	private static readonly AsyncLocal<ProfileNames?> _OfTest = new();

	/// <summary>Those of this page. There is one page in a browser, and several in a test.</summary>
	public static ProfileNames Current => _OfTest.Value ?? _OfPage;

	internal static void Use(ProfileNames names) => _OfTest.Value = names;

	public ImmutableArray<(string Id, string Name)> All { get; private set; } = [];

	public void Set(IEnumerable<StoredProfile> profiles) => All = [..profiles.Select(static profile => (profile.Id, profile.Name))];

	public bool Has(string id) => All.Any(profile => ProfileIds.Comparer.Equals(profile.Id, id));

	/// <summary>The id of one that isn't here, because nothing else says which one was meant.</summary>
	public string Of(string id) => All.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, id)).Name is { Length: > 0 } name ? name : id;
}
