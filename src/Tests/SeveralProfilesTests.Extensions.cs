using System.Collections.Concurrent;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

// Outputs of extensions: the app can't let go of them itself, so it asks the program that has their code.
public sealed partial class SeveralProfilesTests
{
	/// <summary>Every profile runs in a program with the user's code.</summary>
	private sealed class OwnPrograms : IProfileHosts
	{
		public ProfileHost Host { get; } = new() { Program = new("own-code.exe"), Kinds = CustomTypes.All };
		public Task<ProfileHost> GetAsync(LoadedProfile profile) => Task.FromResult(Host);
		public ProfileHost? TryGet(LoadedProfile profile) => Host;

		event Action<CustomBuildReport>? IProfileHosts.Changed
		{
			add { }
			remove { }
		}
	}

	/// <summary>Its key is a light of an extension instead.</summary>
	private ProfileEntry SaveWithLight(string name)
	{
		var entry = Save(name, 1);
		Change(entry, "{ \"kind\": \"key\", \"key\": \"A\" }", $$"""{ "kind": "custom", "type": "test.light", "values": { "place": "{{name}}" } }""");
		return entry;
	}

	[Fact]
	public async Task AfterACrash_ItsProgramLetsGoOfTheOutputsOfExtensions_AndTheNextStartWaitsForThat()
	{
		var hosts = new OwnPrograms();
		var asked = new ConcurrentQueue<string>();
		var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		Create(hosts, releaseExtensions: (program, documents) =>
		{
			asked.Enqueue($"{program.File}: {string.Join(' ', documents.Select(static document => document.Id))}");
			return released.Task;
		});
		var combat = SaveWithLight("Combat");
		await RunAsync(combat);
		Assert.Empty(asked);

		Only("Combat").End();
		Until(() => !asked.IsEmpty, "Nobody let go of them.");
		var again = RunAsync(combat);
		await Task.WhenAny(again, Task.Delay(50.Milliseconds, Cancelled));
		Assert.Single(Of("Combat"));

		released.SetResult();
		await again;
		AssertSends(Of("Combat")[1]);
		Assert.Equal("own-code.exe: Combat", Assert.Single(asked));
	}

	/// <summary>One that ends as it should has let go of them itself, and one without them has nothing to let go of.</summary>
	[Fact]
	public async Task AfterAStop_AndForAProfileWithoutThem_NobodyIsAsked()
	{
		var asked = new ConcurrentQueue<string>();
		Create(new OwnPrograms(), releaseExtensions: (program, _) =>
		{
			asked.Enqueue(program.File);
			return Task.CompletedTask;
		});
		await RunAsync(SaveWithLight("Combat"));
		await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);

		await RunAsync(Save("Landing", 1));
		Only("Landing").End();
		Until(() => !_Cleaned.IsEmpty, "The end was not noticed.");
		await Supervisor.StopAllAsync().WaitAsync(Patience.Short, Cancelled);
		Assert.Empty(asked);
	}
}
