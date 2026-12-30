using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// Where the user was last, for all profiles in one file. It is beside the folders of the versions: a folder's name
// has no dot, so it is none of them, and nothing looks for profiles there.
internal sealed partial class ProfileStore
{
	private string PlacesPath => Path.Combine(catalog.Folder, "versions", "last-places.json");

	public ImmutableArray<LastPlace> LastPlaces()
	{
		try
		{
			lock (_Gate)
			{
				return ReadPlaces();
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return [];
		}
	}

	/// <summary>Under the gate.</summary>
	private ImmutableArray<LastPlace> ReadPlaces() => SafeRead.TextOrNull(PlacesPath) is { } text ? LastPlace.Read(text) : [];

	public void KeepPlace(LastPlace place)
	{
		try
		{
			lock (_Gate)
			{
				Directory.CreateDirectory(Path.GetDirectoryName(PlacesPath)!);
				SafeWrite.Replace(PlacesPath, LastPlace.Write(place.Before(ReadPlaces())));
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// The editor then opens where it was before. That is no reason to disturb anybody.
		}
	}
}
