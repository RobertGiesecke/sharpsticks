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
				return File.Exists(PlacesPath) ? LastPlace.Read(File.ReadAllText(PlacesPath)) : [];
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return [];
		}
	}

	public void KeepPlace(LastPlace place)
	{
		try
		{
			lock (_Gate)
			{
				Directory.CreateDirectory(Path.GetDirectoryName(PlacesPath)!);
				var temporary = PlacesPath + ".new";
				File.WriteAllText(temporary, LastPlace.Write(place.Before(LastPlaces())));
				File.Move(temporary, PlacesPath, overwrite: true);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// The editor then opens where it was before. That is no reason to disturb anybody.
		}
	}
}
