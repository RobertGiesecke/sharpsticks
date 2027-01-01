using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

public sealed class ProfileJsonTests
{
	private static string ErrorCode(Action action) =>
		Assert.Single(Assert.Throws<ProfileException>(action).Problems).Code;

	[Fact]
	public void WritingAgain_GivesTheSameText()
	{
		var first = ProfileJson.Write(ProfileJson.Parse(Json(string.Join(",", ButtonRoute, AxisRoute()))));

		Assert.Equal(first, ProfileJson.Write(ProfileJson.Parse(first)));
	}

	[Fact]
	public void KindMayComeLast()
	{
		var profile = ProfileJson.Parse(Json(
			"""
			{ "id": "a", "layer": "main", "source": { "key": "Space", "kind": "key" },
			  "target": { "button": "left", "kind": "mouseButton" }, "kind": "button" }
			"""));

		var route = Assert.IsType<ButtonRouteDto>(Assert.Single(profile.Routes!.Value));
		Assert.Equal(new KeySourceDto { Key = NamedKey.Space }, route.Source);
		Assert.Equal(new MouseButtonTargetDto { Button = OutputMouseButton.Left }, route.Target);
	}

	[Fact]
	public void UnsetValuesStayOutOfTheFile()
	{
		var json = ProfileJson.Write(ProfileJson.Parse(Json(AxisRoute())));

		Assert.DoesNotContain("null", json);
		Assert.DoesNotContain("deadzone", json);
	}

	[Theory]
	[InlineData("\"Space\"")]
	[InlineData("{ \"page\": 7, \"usage\": 250 }")]
	public void Keys_AreWrittenAsTheyWereRead(string key)
	{
		var json = ProfileJson.Write(ProfileJson.Parse(Json(
			$$"""
			{ "kind": "button", "id": "a", "layer": "main", "source": { "kind": "key", "key": {{key}} },
			  "target": { "kind": "key", "key": {{key}} } }
			""")));

		Assert.Contains($"\"key\":{key.Replace(" ", "")}", json.Replace(" ", "").Replace("\n", ""));
	}

	[Theory]
	[InlineData("""{ "id": "x" }""", "format.version")]
	[InlineData("""{ "formatVersion": 99, "id": "x", "fromTheFuture": 1 }""", "format.version")]
	[InlineData("""{ "formatVersion": 1, "id": "x", "typo": 1 }""", "format.json")]
	[InlineData("""{ "formatVersion": 1, "id": "x", "id": "y" }""", "format.json")]
	[InlineData("""{ "formatVersion": 1 }""", "format.json")]
	[InlineData("""{ "formatVersion": 1, "id": "x", "routes": [{ "id": "a", "layer": "main" }] }""", "format.json")]
	[InlineData("[]", "format.version")]
	[InlineData("", "format.json")]
	public void UnreadableFiles_AreRefused(string json, string code) =>
		Assert.Equal(code, ErrorCode(() => ProfileJson.Parse(json)));

	[Theory]
	[InlineData("routes", "[ null ]", "routes[0]")]
	[InlineData("devices", """{ "stick": null }""", "devices.stick")]
	[InlineData("curves", """{ "a": { "kind": "blended", "factors": [ null ] } }""", "curves.a.factors[0]")]
	public void Null_IsRefusedWithItsPlace(string property, string value, string path)
	{
		var problem = Assert.Single(Assert.Throws<ProfileException>(() =>
			ProfileJson.Parse($$"""{ "formatVersion": 1, "id": "x", "{{property}}": {{value}} }""")).Problems);

		Assert.Equal(("format.null", path), (problem.Code, problem.Path));
	}

	[Theory]
	[InlineData("routes", """[ { "id": "a", "layer": "main" } ]""", "routes[0]")]
	[InlineData("curves", """{ "a": { "max": 1 } }""", "curves.a")]
	public void APartWithoutItsKind_IsRefusedWithItsPlace(string property, string value, string path)
	{
		var problem = Assert.Single(Assert.Throws<ProfileException>(() =>
			ProfileJson.Parse($$"""{ "formatVersion": 1, "id": "x", "{{property}}": {{value}} }""")).Problems);

		Assert.Equal(("format.json", path), (problem.Code, problem.Path));
	}

	[Fact]
	public void Null_IsKeptInEditorData() =>
		Assert.Contains("\"zoom\": null",
			ProfileJson.Write(ProfileJson.Parse("""{ "formatVersion": 1, "id": "x", "ui": { "zoom": null } }""")));

	[Theory]
	[InlineData("../other.json")]
	[InlineData("C:\\other.json")]
	[InlineData("..")]
	public void DeviceFile_CanNotLeaveTheFolder(string name)
	{
		var document = ProfileJson.Parse("""{ "formatVersion": 1, "id": "x" }""") with { DeviceFile = name };

		Assert.Equal("device-file.name",
			ErrorCode(() => LoadedProfile.FromDocument(document, _ => throw new InvalidOperationException())));
	}

	[Fact]
	public void DeviceFile_ProvidesTheDevices()
	{
		var folder = Directory.CreateTempSubdirectory("sharpsticks-tests");
		try
		{
			File.WriteAllText(Path.Combine(folder.FullName, "desk.json"),
				"""{ "formatVersion": 1, "fileKind": "devices", "devices": { "stick": { "name": "Shared" } } }""");
			var path = Path.Combine(folder.FullName, "profile.json");
			File.WriteAllText(path, """{ "formatVersion": 1, "id": "x", "deviceFile": "desk.json" }""");

			Assert.Equal("Shared", LoadedProfile.Load(path).Devices["stick"].Name);
		}
		finally
		{
			folder.Delete(recursive: true);
		}
	}

	[Fact]
	public void ExportedPlaceholders_AreKept()
	{
		var json = Json("""{ "kind": "unsupported", "id": "a", "layer": "main", "description": "MouseAssist", "reason": "modifier.no-config" }""")
			.Replace("\"name\": \"Test profile\",",
				"""
				"origin": { "script": "ho3dmam.cs", "exportedAt": "2026-12-27T16:20:00Z", "library": "0.1.0", "os": "windows",
				  "notes": [ { "code": "events.not-exported", "text": "RunEventFactory" } ] },
				""");

		var written = ProfileJson.Write(ProfileJson.Parse(json));

		Assert.Contains("MouseAssist", written);
		Assert.Contains("2026-12-27T16:20:00", written);
		Assert.Equal("unsupported", Assert.Single(ProfileValidator.Validate(Load(written))).Code);
	}
}
