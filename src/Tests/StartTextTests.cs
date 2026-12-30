using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What the page says about a profile that starts with a program.</summary>
public sealed class StartTextTests
{
	private static StoredProfile Profile(string name, ProfileRunState state, string? program = null) => new()
	{
		Id = name, Name = name, File = name + ".json", IsRunning = state is ProfileRunState.Running or ProfileRunState.Paused, Status = new() { State = state, Program = program },
	};

	/// <summary>Several can be paused at once, and each of them counts as running as far as edits go.</summary>
	[Fact]
	public void ThatAnotherOneRunsInstead_IsNeverSaidOfAPausedOne()
	{
		StoredProfile[] profiles = [Profile("Combat", ProfileRunState.Paused), Profile("Landing", ProfileRunState.Running), Profile("Docking", ProfileRunState.Stopped)];
		Assert.Equal("Landing", StartText.RunsInstead(profiles, "Docking")?.Name);
		Assert.Equal("Landing", StartText.RunsInstead(profiles, "Combat")?.Name);
		Assert.Null(StartText.RunsInstead(profiles, "Landing"));
		Assert.Equal("Not running", StartText.State(profiles[2], null, [profiles[0], profiles[2]]));
	}
}
