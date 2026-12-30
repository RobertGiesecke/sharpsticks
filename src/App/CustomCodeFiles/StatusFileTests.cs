namespace Globals.Extensions.Tests;

public sealed class StatusFileTests
{
	[Fact]
	public void TheFileSaysWhetherTheButtonIsHeld()
	{
		var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.txt");
		try
		{
			using var fakes = new FakeDeviceManager();
			var stick = fakes.AddInputDevice("Stick").AddButtons(1).Build();
			using (var runtime = fakes.BuildRuntime(new()
			{
				Name = "Test",
				ConnectedDevices = fakes.InputDevices,
				Routes = [stick.BindButton(1).RouteTo(new StatusFile { FilePath = path, WhenOn = "armed", WhenOff = "safe" })],
			}))
			{
				stick.PressButton(1);
				runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));

				// It is written on a thread of its own.
				Assert.True(SpinWait.SpinUntil(() => TextOf(path) == "armed", TimeSpan.FromSeconds(10)));
			}

			// The end of the profile lets go of everything that is held.
			Assert.Equal("safe", TextOf(path));
		}
		finally
		{
			File.Delete(path);
		}
	}

	private static string? TextOf(string path)
	{
		if (!File.Exists(path))
		{
			return null;
		}

		// The writer may have it open at the same time.
		using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
		return reader.ReadToEnd();
	}
}
