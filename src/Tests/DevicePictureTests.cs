using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Pictures of devices: what the profile says of them, the changes of the page, and the files the app keeps.</summary>
public sealed class DevicePictureTests : IDisposable
{
	private const string Token = "secret";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private static readonly string File1 = new string('a', 64) + ".webp";
	private static readonly string File2 = new string('b', 64) + ".jpg";

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	private static ProfileDocument Profile() => ProfileJson.Parse(Json(ButtonRoute));

	private static ImmutableArray<DevicePicture> Pictures(ProfileDocument document) => PictureEdits.Of(document, "stick");

	/// <summary>The smallest thing that starts like a WebP file. Nobody here looks further.</summary>
	private static byte[] WebP(int size = 64, byte fill = 1)
	{
		var bytes = new byte[size];
		Array.Fill(bytes, fill);
		"RIFF"u8.CopyTo(bytes);
		"WEBP"u8.CopyTo(bytes.AsSpan(8));
		return bytes;
	}

	private static string NameOf(byte[] bytes, string extension = ".webp") => Convert.ToHexStringLower(SHA256.HashData(bytes)) + extension;

	[Fact]
	public void Pictures_SurviveTheFile_WithZonesAndWhatElseIsThere()
	{
		var document = Profile();
		document = document with { Devices = document.Devices!.SetItem("stick", document.Devices["stick"] with { Ui = new JsonObject { ["other"] = 5 } }) };
		document = PictureEdits.Add(document, "stick", File1, "Front", 1600, 900);
		document = PictureEdits.Add(document, "stick", File2, null, 800, 600);
		var first = Pictures(document)[0];
		document = PictureEdits.AddZone(document, "stick", first.Id, "z1", new() { Id = "?", X = 0.25, Y = 0.5, Width = 0.1, Height = 0.2, Shape = PictureZoneShape.Ellipse });
		document = PictureEdits.ChangeZone(document, "stick", first.Id, "z1", zone => PictureEdits.Assigned(zone, "stick", new DeviceAxisSourceDto { Device = "stick", Axis = Axis.Slider1 }));
		document = PictureEdits.AddZone(document, "stick", first.Id, "z2", new() { Id = "?", X = 0.1, Y = 0.1, Width = 0.1, Height = 0.1 });
		document = PictureEdits.ChangeZone(document, "stick", first.Id, "z2", zone => PictureEdits.Assigned(zone, "stick", new DeviceButtonSourceDto { Device = "stick", Button = 7 }));

		var json = ProfileJson.Write(document);
		foreach (var read in (ProfileDocument[])[document, ProfileJson.Parse(json)])
		{
			var pictures = Pictures(read);
			Assert.Equal([File1, File2], pictures.Select(static picture => picture.File));
			Assert.Equal(["Front", "Picture"], pictures.Select(static picture => picture.Name));
			Assert.Equal((1600, 900), (pictures[0].Width, pictures[0].Height));
			Assert.Equal(new PictureZone { Id = "z1", X = 0.25, Y = 0.5, Width = 0.1, Height = 0.2, Shape = PictureZoneShape.Ellipse, Axis = Axis.Slider1 }, pictures[0].Zones[0]);
			Assert.Equal(new PictureZone { Id = "z2", X = 0.1, Y = 0.1, Width = 0.1, Height = 0.1, Button = 7 }, pictures[0].Zones[1]);
			Assert.Equal(5, read.Devices!["stick"].Ui!["other"]!.GetValue<int>());
		}

		// A name and never the bytes.
		Assert.Equal([File1, File2], DevicePictures.FileNamesIn(json));
		Assert.Contains("\"axis\": \"slider1\"", json.Replace("\":\"", "\": \""));
	}

	[Fact]
	public void TheLabelOfAZone_KeepsItsPlace_AlsoBesideThePicture()
	{
		var document = PictureEdits.Add(Profile(), "stick", File1, "Front", 1600, 900);
		var picture = Pictures(document)[0].Id;
		document = PictureEdits.AddZone(document, "stick", picture, "z1", new() { Id = "?", Width = 0.1, Height = 0.1, Button = 1, LabelX = -0.25, LabelY = 1.12344 });
		document = PictureEdits.AddZone(document, "stick", picture, "z2", new() { Id = "?", Width = 0.1, Height = 0.1, Button = 2 });

		var json = ProfileJson.Write(document);
		var zones = Pictures(ProfileJson.Parse(json))[0].Zones;
		Assert.Equal((-0.25, 1.1234), (zones[0].LabelX, zones[0].LabelY));
		Assert.Equal((null, null), (zones[1].LabelX, zones[1].LabelY));
		// A label that places itself leaves nothing in the file.
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "labelX"));
	}

	[Theory]
	[InlineData("\"labelX\": 0.5")]
	[InlineData("\"labelY\": 0.5")]
	[InlineData("\"labelX\": 0.5, \"labelY\": \"top\"")]
	public void HalfAPlace_OfALabel_IsNone(string label)
	{
		var ui = (JsonObject)JsonNode.Parse($$"""{ "pictures": [ { "file": "{{File1}}", "zones": [ { "x": 0, "y": 0, "width": 0.5, "height": 0.5, {{label}} } ] } ] }""")!;
		var zone = Assert.Single(Assert.Single(DevicePictures.Read(ui)).Zones);
		Assert.Equal((null, null), (zone.LabelX, zone.LabelY));
	}

	[Fact]
	public void TheLastPicture_TakesItsEntryOutOfTheFile()
	{
		var document = PictureEdits.Add(Profile(), "stick", File1, "Front", 10, 10);
		var removed = PictureEdits.Remove(document, "stick", Pictures(document)[0].Id);
		Assert.Null(removed.Devices!["stick"].Ui);
		Assert.Same(removed, PictureEdits.Remove(removed, "stick", "p1"));
	}

	[Fact]
	public void WhatIsNoPicture_IsLeftOut()
	{
		var ui = (JsonObject)JsonNode.Parse($$"""
			{ "pictures": [ { "file": "../../secret.webp" }, { "file": "{{File1}}", "zones": [ { "x": 0.1 }, { "x": 0, "y": 0, "width": 0.5, "height": 0.5, "button": 3, "hat": 1 } ] }, 5, { "name": "x" } ] }
			""")!;
		var picture = Assert.Single(DevicePictures.Read(ui));
		var zone = Assert.Single(picture.Zones);
		Assert.Equal((3, null), (zone.Button, zone.Hat));
		Assert.False(DevicePictures.IsFileName("x" + File1));
		Assert.False(DevicePictures.IsFileName(File1.ToUpperInvariant()));
		Assert.False(DevicePictures.IsFileName(new string('a', 64) + ".png"));
	}

	[Fact]
	public void Zones_KeepTheirMiddleOnThePicture_AndCanBeHit()
	{
		var zone = new PictureZone { Id = "z", X = 0.9, Y = 0.9, Width = 0.05, Height = 0.05 };
		Assert.Equal((0.975, 0.975), (PictureEdits.Moved(zone, 2.0, 1.5).X, PictureEdits.Moved(zone, 2.0, 1.5).Y));
		Assert.Equal((-0.025, -0.025), (PictureEdits.Moved(zone, -1.0, -0.2).X, PictureEdits.Moved(zone, -1.0, -0.2).Y));
		Assert.Equal((-0.01, 0.96), (PictureEdits.Fit(zone with { X = -0.01, Y = 0.96 }).X, PictureEdits.Fit(zone with { X = -0.01, Y = 0.96 }).Y));
		var sized = PictureEdits.Sized(zone, 0.5, -1.0);
		Assert.Equal(0.2, sized.Width, 6);
		Assert.Equal(0.06, PictureEdits.Sized(zone with { X = -0.03, Width = 0.1 }, 0.01, 0.1).Width, 6);
		Assert.Equal(PictureEdits.LeastSide, sized.Height);
		var drawn = PictureEdits.Between(zone, (0.5, 0.6), (0.2, 0.1));
		Assert.Equal((0.2, 0.1), (drawn.X, drawn.Y));
		Assert.Equal(0.3, drawn.Width, 6);
		Assert.Equal(0.5, drawn.Height, 6);
		var beyond = PictureEdits.Between(zone, (0.1, 0.5), (-0.5, 1.2));
		Assert.Equal((-0.1, 0.5), (beyond.X, beyond.Y));
		Assert.Equal(0.2, beyond.Width, 6);
		Assert.Equal(0.7, beyond.Height, 6);
		Assert.Equal(PictureEdits.LeastSide, PictureEdits.Fit(zone with { Width = double.NaN }).Width);
	}

	[Fact]
	public void AZone_StandsOnlyForAControlOfItsOwnDevice()
	{
		var zone = new PictureZone { Id = "z", Width = 0.1, Height = 0.1 };
		Assert.False(PictureEdits.Assigned(zone, "stick", new DeviceButtonSourceDto { Device = "other", Button = 1 }).IsAssigned);
		Assert.False(PictureEdits.Assigned(zone, "stick", new KeySourceDto { Key = (Key)NamedKey.A }).IsAssigned);
		var hat = PictureEdits.Assigned(PictureEdits.Assigned(zone, "stick", new DeviceButtonSourceDto { Device = "stick", Button = 1 }), "stick",
			new HatSourceDto { Device = "stick", Hat = 2, Direction = HatDirection.Left });
		Assert.Equal((null, 2), (hat.Button, hat.Hat));
		Assert.True(PictureEdits.IsFor("stick", hat, new HatSourceDto { Device = "stick", Hat = 2, Direction = HatDirection.Up }));
		Assert.False(PictureEdits.IsFor("stick", hat, new HatSourceDto { Device = "stick", Hat = 1, Direction = HatDirection.Up }));
	}

	[Fact]
	public void TwoStates_AreComparedByPictureAndZone()
	{
		var before = PictureEdits.Add(Profile(), "stick", File1, "Front", 10, 10);
		var id = Pictures(before)[0].Id;
		before = PictureEdits.AddZone(before, "stick", id, "z1", new() { Id = "?", X = 0.1, Y = 0.1, Width = 0.1, Height = 0.1 });
		var after = PictureEdits.ChangeZone(before, "stick", id, "z1", static zone => zone with { X = 0.3 });
		after = PictureEdits.AddZone(after, "stick", id, "z2", new() { Id = "?", X = 0.5, Y = 0.5, Width = 0.1, Height = 0.1 });
		var changes = ProfileDiff.Compare(before, after);
		Assert.Contains(changes, static change => change.Path.SequenceEqual(["devices", "stick", "ui", "pictures", "p1", "zones", "z1", "x"]));
		Assert.Contains(changes, static change => change.Path.SequenceEqual(["devices", "stick", "ui", "pictures", "p1", "zones", "z2"]) && change.Before is null);
		Assert.Equal(2, changes.Length);
		Assert.Equal(Pictures(after), Pictures(ProfileDiff.Apply(before, changes)), PictureComparer.Instance);
	}

	private sealed class PictureComparer : IEqualityComparer<DevicePicture>
	{
		public static readonly PictureComparer Instance = new();

		public bool Equals(DevicePicture? x, DevicePicture? y) => x! with { Zones = [] } == y! with { Zones = [] } && x.Zones.SequenceEqual(y.Zones);
		public int GetHashCode(DevicePicture picture) => picture.Id.GetHashCode();
	}

	[Fact]
	public void AFile_IsNamedByItsContent_AndStoredOnce()
	{
		var files = new PictureFiles(_Folder);
		var bytes = WebP();
		var (name, refusal) = files.Save(bytes);
		Assert.Null(refusal);
		Assert.Equal(NameOf(bytes), name);
		Assert.Equal(name, files.Save(bytes).Name);
		Assert.Equal([Path.Combine(_Folder, "pictures", name!)], Directory.GetFiles(Path.Combine(_Folder, "pictures")));
		Assert.Equal(bytes, File.ReadAllBytes(files.Find(name!)!));

		byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
		Assert.Equal(NameOf(jpeg, ".jpg"), files.Save(jpeg).Name);
	}

	[Fact]
	public void WhatIsTooLargeOrNoPicture_IsRefusedWithWords()
	{
		var files = new PictureFiles(_Folder);
		Assert.Contains("larger than 2 MB", files.Save(WebP(DevicePictures.MaxBytes + 1)).Refusal);
		Assert.Contains("isn’t a picture", files.Save("<svg onload='x'/>"u8).Refusal);
		Assert.Contains("isn’t a picture", files.Save([]).Refusal);
		Assert.False(Directory.Exists(Path.Combine(_Folder, "pictures")) && Directory.GetFiles(Path.Combine(_Folder, "pictures")).Length > 0);
		Assert.Null(files.Find("..\\Test.sharpsticks.json"));
		Assert.Null(files.Find(File1));
	}

	/// <summary>A picture that was stored by an earlier run of the app, long enough ago.</summary>
	private string Old(byte fill)
	{
		var bytes = WebP(fill: fill);
		var folder = Directory.CreateDirectory(Path.Combine(_Folder, "pictures")).FullName;
		var path = Path.Combine(folder, NameOf(bytes));
		File.WriteAllBytes(path, bytes);
		File.SetLastWriteTimeUtc(path, DateTime.UtcNow - PictureFiles.KeptFor - FromHours(1));
		return Path.GetFileName(path);
	}

	[Fact]
	public void Cleanup_KeepsWhatAProfileAVersionABranchOrADraftNames()
	{
		var (inProfile, inVersion, inDraft, inBranch, inDeviceFile, unused) = (Old(1), Old(2), Old(3), Old(4), Old(5), Old(6));
		var files = new PictureFiles(_Folder);
		// The store isn't told of the pictures here: it would clean up by itself, at a time of its own.
		var store = new ProfileStore(new(_Folder), static () => null);
		string With(string file) => ProfileJson.Write(PictureEdits.Add(Profile(), "stick", file, "Front", 10, 10));
		store.Create("Test", With(inVersion));

		// Applied twice: the first state is only a version from then on.
		store.Write("test", With(inVersion));
		store.Write("test", With(inProfile));
		store.WriteDraft("test", BranchList.MainId, With(inDraft));
		store.CreateBranch("test", BranchList.MainId, "Try", With(inBranch));
		File.WriteAllText(Path.Combine(_Folder, "shared.devices.json"), $$"""{ "formatVersion": 1, "fileKind": "devices", "devices": { "a": { "ui": { "pictures": [ { "file": "{{inDeviceFile}}" } ] } } } }""");
		File.WriteAllText(Path.Combine(_Folder, "pictures", "notes.txt"), "not ours");

		Assert.Equal([unused], files.CleanUp(DateTime.UtcNow));
		Assert.Equal(new[] { inProfile, inVersion, inDraft, inBranch, inDeviceFile, "notes.txt" }.Order(), Directory.GetFiles(Path.Combine(_Folder, "pictures")).Select(Path.GetFileName).Order());
	}

	/// <summary>It runs right after a save, and just then a list of the folder can leave the saved file out.</summary>
	[Fact]
	public void Cleanup_KeepsWhatAFileNames_ThatTheListLeavesOut()
	{
		var (inProfile, unused) = (Old(1), Old(2));
		File.WriteAllText(Path.Combine(_Folder, "test.json"), ProfileJson.Write(PictureEdits.Add(Profile(), "stick", inProfile, "Front", 10, 10)));
		var lists = 0;
		var files = new PictureFiles(_Folder) { List = folder => lists++ == 0 ? [] : Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories) };

		Assert.Equal([unused], files.CleanUp(DateTime.UtcNow));
	}

	[Fact]
	public void Cleanup_KeepsWhatAnOpenEditorMayStillName()
	{
		var (shown, young, gone) = (Old(1), Old(2), Old(3));
		var files = new PictureFiles(_Folder);

		// A page has it, so one of its undo steps may bring it back. And one that was sent just now isn't in any file yet.
		Assert.NotNull(files.Find(shown));
		File.SetLastWriteTimeUtc(Path.Combine(_Folder, "pictures", young), DateTime.UtcNow);
		var sent = files.Save(WebP(fill: 9)).Name!;
		Assert.Equal([gone], files.CleanUp(DateTime.UtcNow));

		// The next run of the app knows of no page.
		Assert.Equal(new[] { shown, young, sent }.Order(), new PictureFiles(_Folder).CleanUp(DateTime.UtcNow + PictureFiles.KeptFor + FromHours(1)).Order());
	}

	[Fact]
	public async Task TheApp_GivesAndTakesPictures_OnlyWithTheToken()
	{
		var root = Directory.CreateDirectory(Path.Combine(_Folder, "page")).FullName;
		File.WriteAllText(Path.Combine(root, "index.html"), "<html></html>");
		var files = new PictureFiles(_Folder);
		using var server = new EditorServer(root, new ProfileStore(new(_Folder), static () => null), pictures: files);
		server.Start();
		var address = new Uri(server.Url.Split('#')[0]);
		var token = server.Url.Split("#token=")[1];
		using var client = new HttpClient { BaseAddress = address };

		async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? with, byte[]? body = null, string? origin = null)
		{
			var request = new HttpRequestMessage(method, path) { Content = body is null ? null : new ByteArrayContent(body) };
			request.Headers.Authorization = with is null ? null : new AuthenticationHeaderValue("Bearer", with);
			if (origin is not null)
			{
				request.Headers.Add("Origin", origin);
			}

			return await client.SendAsync(request, TestContext.Current.CancellationToken);
		}

		var bytes = WebP();
		Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, "pictures", null, bytes)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, "pictures", "wrong", bytes)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, "pictures", token, bytes, "http://elsewhere.example")).StatusCode);
		Assert.False(Directory.Exists(Path.Combine(_Folder, "pictures")));

		var stored = await Send(HttpMethod.Post, "pictures", token, bytes, address.GetLeftPart(UriPartial.Authority));
		Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
		var name = JsonDocument.Parse(await stored.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.GetProperty("file").GetString()!;
		Assert.Equal(NameOf(bytes), name);

		Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Get, $"pictures/{name}", null)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Get, $"pictures/{name}", "wrong")).StatusCode);
		var got = await Send(HttpMethod.Get, $"pictures/{name}", token);
		Assert.Equal(bytes, await got.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
		Assert.Equal("image/webp", got.Content.Headers.ContentType!.MediaType);
		Assert.Equal("nosniff", got.Headers.GetValues("X-Content-Type-Options").Single());

		Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, $"pictures/{File1}", token)).StatusCode);
		Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, "pictures/..%2FTest.sharpsticks.json", token)).StatusCode);
		Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Send(HttpMethod.Delete, $"pictures/{name}", token)).StatusCode);

		var refused = await Send(HttpMethod.Post, "pictures", token, "no picture"u8.ToArray());
		Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
		Assert.Contains("isn’t a picture", JsonDocument.Parse(await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.GetProperty("message").GetString());

		// The page itself needs no token, as before.
		Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "", null)).StatusCode);
		// A server that takes no packages.
		Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, "packages", token, bytes)).StatusCode);
	}
}
