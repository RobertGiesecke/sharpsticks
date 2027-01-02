namespace SharpSticks.Profiles;

/// <summary>The sounds of this PC that profiles can play, see <see cref="ProfileSounds"/>.</summary>
public interface ISoundFiles
{
	/// <summary>The names of all that are there.</summary>
	ImmutableArray<string> List();

	/// <summary>How many bytes one has. Null if it isn't here.</summary>
	long? SizeOf(string name);
}
