using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What the store has written itself is no news, whatever other programs do with the file.</summary>
public sealed class OwnWriteTests : IDisposable
{
	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	/// <summary>As a virus scanner does it, which opens a file as soon as it is there.</summary>
	[Fact]
	public void AFileThatIsHeldRightAfterItWasSaved_IsNotForeign()
	{
		var path = Path.Combine(_Folder, "test.sharpsticks.json");
		var json = Json(AxisRoute());
		File.WriteAllText(path, json);
		var store = new ProfileStore(new ProfileCatalog(_Folder), static () => null);
		store.Refresh();
		for (var round = 1; round <= 5; round++)
		{
			var text = json + new string('\n', round);
			using var isWatching = new ManualResetEventSlim();
			var scanner = new Thread(() => Hold(path, text.Length, isWatching));
			scanner.Start();
			isWatching.Wait();
			store.Save("test", text);
			scanner.Join();

			var changes = store.Refresh();
			Assert.Empty(changes.Changed);
			Assert.False(changes.IsListChanged);
		}
	}

	[Fact]
	public void ADeviceFileThatIsHeld_IsNotGone()
	{
		var path = Path.Combine(_Folder, "desk.devices.json");
		File.WriteAllText(path, $$"""{ "fileKind": "{{DeviceFileDocument.DevicesFileKind}}" }""");
		var store = new ProfileStore(new ProfileCatalog(_Folder), static () => null);
		store.Refresh();
		using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
		{
			Assert.Empty(store.Refresh().DeviceFiles);
		}

		Assert.Empty(store.Refresh().DeviceFiles);
	}

	private static void Hold(string path, int length, ManualResetEventSlim isWatching)
	{
		isWatching.Set();
		var file = new FileInfo(path);
		while (true)
		{
			file.Refresh();
			if (!file.Exists || file.Length < length)
			{
				continue;
			}

			try
			{
				using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete);
				// Longer than SafeRead tries.
				Thread.Sleep(500);
				return;
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// Being read just now.
			}
		}
	}
}
