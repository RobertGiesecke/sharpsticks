using System.Text;
using SharpSticks.App;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests;

/// <summary>What an importer notes about parts that work differently here. Ids can change after the import, and the notes have to follow them.</summary>
public sealed class OriginDifferenceTests : CustomBuildTestBase
{
	private static ProfileDocument With(ProfileDocument document, params OriginDifferenceDto[] differences) =>
		document with { Origin = new() { Program = "Other program", Script = "old.setup", Differences = [..differences] } };

	private static OriginDifferenceDto Only(ProfileDocument document) => Assert.Single(OriginDifferences.In(document));

	[Fact]
	public void ItIsNoProblem_AndNothingThatWasNotImported()
	{
		var document = With(Flight, new() { Text = "It is slower here." }, new() { Text = " " });

		Assert.Equal("It is slower here.", Only(document).Text);
		Assert.Empty(NotImported.In(document));
		Assert.Equal(ProfileValidator.Validate(LoadedProfile.FromDocument(Flight), CustomTypes.All), ProfileValidator.Validate(LoadedProfile.FromDocument(document), CustomTypes.All));
	}

	[Fact]
	public void ADeviceWithAnotherId_IsNamedByThat()
	{
		var document = With(Flight, new() { Text = "It rests elsewhere.", Device = "LEFT" }, new() { Text = "Not this.", Route = "left" });

		var changed = DeviceFileJoin.Rewrite(document, new Dictionary<string, string> { ["left"] = "stick" });

		Assert.Equal(["stick", null], OriginDifferences.In(changed).Select(static difference => difference.Device));
		// A note is no use of the device.
		Assert.Equal(DeviceFileJoin.Uses(Flight, "left"), DeviceFileJoin.Uses(document, "left"));
	}

	[Fact]
	public void ARouteThatGetsItsIdOfTheLastImport_IsNamedByThat()
	{
		var routes = Flight.Routes!.Value;
		var now = With(Flight with { Routes = [routes[0] with { Id = routes[0].Id + "-2" }, ..routes[1..]] }, new OriginDifferenceDto { Text = "It is slower here.", Route = routes[0].Id + "-2" });

		Assert.Equal(routes[0].Id, Only(ImportPairing.Align(Flight, now)).Route);
	}

	[Fact]
	public void AfterItsModeWasDeleted_ItIsAboutTheWholeProfile()
	{
		var document = ModeEdits.Delete(With(Flight, new OriginDifferenceDto { Text = "It starts later here.", Layer = "landing" }), "landing");

		Assert.Null(Only(document).Layer);
		Assert.Equal("Whole profile", DifferencePlace.Words(document, Only(document)));
	}

	[Fact]
	public async Task ItComesOutOfTheProgramOfTheImporter()
	{
		var package = new PackageDto { Id = "Contoso.Import", Version = "1.0.0" };
		_Builds.Agree([package]);
		_StartProxy = static () => new InProcessProxy(static () => CustomTypes.All);

		var result = await ((ICustomBuilds)_Builds).ImportAsync(package, null, new() { FileName = "one.differs", Content = default }, null, default).WaitAsync(Patience.Limit);

		Assert.Equal(new() { Text = "It is slower here.", Output = "vjoy" }, Only(ProfileJson.Parse(Encoding.UTF8.GetString(result.Profile.Span))));
	}
}

/// <summary>Makes an empty profile with a note.</summary>
[DeriveConfig("test.differentImporter")]
[System.ComponentModel.DisplayName("Different files")]
[ImportsFiles("Different file", ".differs")]
public sealed record DifferentImporter : IProfileImporter
{
	public ProfileImportResult Import(ProfileImportRequest request) => ProfileImportResult.Of(Encoding.UTF8.GetBytes(ProfileJson.Write(new ProfileDocument
	{
		FormatVersion = ProfileDocument.CurrentFormatVersion, Id = "x", Name = "Different", Layers = [new() { Id = LayerDto.MainId }],
		Outputs = ImmutableSortedDictionary<string, OutputDto>.Empty.Add("vjoy", new() { DeviceId = 1 }),
		Origin = new() { Differences = [new() { Text = "It is slower here.", Output = "vjoy" }] },
	})));
}
