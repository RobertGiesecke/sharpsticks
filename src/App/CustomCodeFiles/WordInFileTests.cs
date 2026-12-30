using System.Diagnostics;

namespace Globals.Extensions.Tests;

public sealed class WordInFileTests
{
	[Fact]
	public void TheButtonFollowsTheFile()
	{
		var file = Path.GetTempFileName();
		using var fakes = new FakeDeviceManager();
		var output = fakes.AddOutputDevice().AddButtons(1).Build();
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "Test",
			ConnectedDevices = fakes.InputDevices,
			Routes = [new WordInFile { FileName = file, Word = "landed" }.RouteTo(output.BindButton(1))],
		});

		File.WriteAllText(file, "The ship has landed.");
		Assert.True(Becomes(true));
		File.WriteAllText(file, "The ship is flying.");
		Assert.True(Becomes(false));
		File.WriteAllText(file, "The ship has landed.");
		Assert.True(Becomes(true));

		// Without data, the button is released.
		File.Delete(file);
		Assert.True(Becomes(false));

		// The file is read on another thread, so the test gives it some time.
		bool Becomes(bool isPressed)
		{
			var time = Stopwatch.StartNew();
			while (time.Elapsed < TimeSpan.FromSeconds(10))
			{
				runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
				if (output.GetButtonState(1) == isPressed)
				{
					return true;
				}

				Thread.Sleep(10);
			}

			return false;
		}
	}
}
