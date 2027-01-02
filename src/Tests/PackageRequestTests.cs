using System.Text.Json;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The question whether extensions may run, where there is no editor to ask it.</summary>
public sealed class PackageRequestTests : IDisposable
{
	private readonly string _Folder = Path.Combine(Path.GetTempPath(), $"sharpsticks-allow-{Guid.NewGuid():N}");
	private readonly ProfileCatalog _Catalog;
	private readonly Permissions _Builds = new();

	public PackageRequestTests()
	{
		Directory.CreateDirectory(_Folder);
		File.WriteAllText(Path.Combine(_Folder, "test.json"), Json(ButtonRoute));
		_Catalog = new(_Folder);
	}

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	/// <summary>Only knows what nobody has allowed yet.</summary>
	internal sealed class Permissions : ICustomBuilds
	{
		public ImmutableArray<PackageDto> Missing { get; set; } = [new() { Id = "Contoso.Lights", Version = "1.2.0" }, new() { Id = "My.Code", Version = CustomBuildState.SourceVersion, Follow = true }];
		public List<PackageDto> Agreed { get; } = [];
		public string? Allowed { get; init; }
		public string? AllowedVersionOf(string packageId) => packageId == "Contoso.Lights" ? Allowed : null;
		public event Action<CustomBuildReport>? Changed;
		public event Action<CustomOutput>? Wrote { add { } remove { } }

		public void Tell(string profileId = "test") => Changed?.Invoke(new() { ProfileId = profileId, State = State });

		private CustomBuildState State => new() { Status = Missing.IsEmpty ? CustomBuildStatus.Ok : CustomBuildStatus.Failed, PackagesToAgree = Missing };

		public CustomBuildState Get(LoadedProfile profile, bool retry = false) => State;

		public void Agree(ImmutableArray<PackageDto> packages)
		{
			Agreed.AddRange(packages);
			Missing = Missing.RemoveRange(packages);
			Tell();
		}

		public Task<CustomBuildState> BuildAsync(LoadedProfile profile, CancellationToken cancellation) => throw new NotSupportedException();
		public Task<CustomBuildState> ReloadAsync(LoadedProfile profile, CancellationToken cancellation, string? branch = null) => throw new NotSupportedException();
		public Task<ImmutableArray<ProfileProblem>> ValidateAsync(LoadedProfile profile, CancellationToken cancellation) => throw new NotSupportedException();
		public Task<GridAnswer> PreviewAsync(LoadedProfile profile, GridQuestion question, CancellationToken cancellation) => throw new NotSupportedException();
		public Task<JsonElement> EntriesAsync(LoadedProfile profile, ImmutableSortedDictionary<string, DeviceDescription> devices, CancellationToken cancellation) => throw new NotSupportedException();
		public Task<IOpenModifier> OpenAsync(LoadedProfile prepared, ModifierListener listener, CancellationToken cancellation) => throw new NotSupportedException();
		public void Follow(object follower, LoadedProfile profile) => throw new NotSupportedException();
		public void Unfollow(object follower) => throw new NotSupportedException();
	}

	private static readonly string[] _Question =
	[
		"These packages haven’t run on this PC yet:", "Contoso.Lights 1.2.0, from nuget.org", "My.Code has code on this PC that SharpSticks didn’t create.",
		"A package can do everything you can do on this PC,", "and its code already runs while it is built.",
	];

	[Fact]
	public void AProfileThatWaits_IsAskedAbout_UntilSomebodySaysYes()
	{
		using var requests = new PackageRequests(_Builds, _Catalog);
		var changes = 0;
		requests.Changed += () => changes++;
		Assert.Empty(requests.Open);

		_Builds.Tell();
		// The same again is no news.
		_Builds.Tell();
		Assert.Equal(1, changes);
		var request = Assert.Single(requests.Open);
		Assert.Equal(("Allow extensions for “Test profile”", "Allow this on this PC, and start “Test profile”"), (request.Title, request.Answer));
		Assert.Equal(_Question, request.Lines);

		requests.Allow(request);
		Assert.Equal(["Contoso.Lights", "My.Code"], _Builds.Agreed.Select(static package => package.Id));
		Assert.Empty(requests.Open);
	}

	[Fact]
	public void ANewerVersion_SaysWhichOneIsAllowed()
	{
		var builds = new Permissions { Allowed = "1.1.0" };
		using var requests = new PackageRequests(builds, _Catalog);
		builds.Tell();
		Assert.Equal("Contoso.Lights 1.2.0, from nuget.org (1.1.0 is allowed)", Assert.Single(requests.Open).Lines[1]);
	}

	[Fact]
	public void TheVersionThatWasAllowedLast_IsFound()
	{
		var agreed = new AgreedPackages(Path.Combine(_Folder, "agreed.txt"));
		Assert.Null(agreed.NewestOf("Contoso.Lights"));
		agreed.Add([new() { Id = "Contoso.Lights", Version = "1.0.0" }, new() { Id = "Contoso.Lights.More", Version = "9.0.0" }]);
		agreed.Add([new() { Id = "contoso.lights", Version = "1.1.0" }]);
		Assert.Equal("1.1.0", agreed.NewestOf("Contoso.LIGHTS"));
	}

	[Fact]
	public void AProfileThatIsGone_IsNotAskedAbout()
	{
		using var requests = new PackageRequests(_Builds, _Catalog);
		_Builds.Tell("other");
		Assert.Empty(requests.Open);
	}

	[Theory]
	[InlineData("y", true)]
	[InlineData(" Yes ", true)]
	[InlineData("", false)]
	[InlineData("n", false)]
	[InlineData(null, false)]
	public void TheCommand_TakesOnlyAYes(string? answer, bool isAllowed)
	{
		var written = new StringWriter();
		Assert.Equal(isAllowed, PackageRequests.Ask(_Builds, LoadedProfile.Load(Path.Combine(_Folder, "test.json")), isAgreed: false, new StringReader(answer ?? string.Empty), written));
		Assert.Equal(string.Join(Environment.NewLine, [.._Question, $"Allow this on this PC? [y/N] {(isAllowed ? "Allowed." : "Nothing was changed.")}", string.Empty]), written.ToString());
		Assert.Equal(isAllowed ? 2 : 0, _Builds.Agreed.Count);
	}

	[Fact]
	public void WithYes_TheCommandOnlyShowsIt_AndWithoutNeedItSaysSo()
	{
		var written = new StringWriter();
		var profile = LoadedProfile.Load(Path.Combine(_Folder, "test.json"));
		Assert.True(PackageRequests.Ask(_Builds, profile, isAgreed: true, TextReader.Null, written));
		Assert.Contains("Contoso.Lights 1.2.0", written.ToString());
		Assert.DoesNotContain("[y/N]", written.ToString());

		written.GetStringBuilder().Clear();
		Assert.True(PackageRequests.Ask(_Builds, profile, isAgreed: false, TextReader.Null, written));
		Assert.Equal("This profile needs no permission.", written.ToString().Trim());
	}
}
