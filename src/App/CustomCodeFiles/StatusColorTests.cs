namespace Globals.Extensions.Tests;

public sealed class StatusColorTests
{
	private static readonly StatusColorValue _Amber = new(StatusColorLevel.Full, StatusColorLevel.Half, StatusColorLevel.Off);
	private static readonly StatusColorValue _Green = new(StatusColorLevel.Off, StatusColorLevel.Full, StatusColorLevel.Off);

	[Fact]
	public void TheFileHasTheColorOfTheFirstRuleThatHolds()
	{
		var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.txt");
		try
		{
			using var fakes = new FakeDeviceManager();
			var stick = fakes.AddInputDevice("Stick").AddButtons(2).Build();
			using (var runtime = fakes.BuildRuntime(new()
			{
				Name = "Test",
				ConnectedDevices = fakes.InputDevices,
				Routes = [],
				Outputs = [new StatusColor { FilePath = path }.Show(new(stick.BindButton(1), _Amber), new(stick.BindButton(2), _Green))],
			}))
			{
				stick.PressButton(2);
				Becomes("#00FF00");
				stick.PressButton(1);
				Becomes("#FF8000");

				void Becomes(string text)
				{
					runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
					// It is written on a thread of its own.
					Assert.True(SpinWait.SpinUntil(() => TextOf(path) == text, TimeSpan.FromSeconds(10)));
				}
			}

			// The end of the profile releases it.
			Assert.Equal("", TextOf(path));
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
