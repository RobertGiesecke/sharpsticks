namespace Globals.Extensions.Tests;

public sealed class NowRunningTests
{
	[Fact]
	public void TheFileHasTheNameWhileTheProfileRuns()
	{
		var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.txt");
		try
		{
			var answer = new NowRunning { FilePath = path }.Start(new() { ProfileName = "Flying" });

			Assert.Null(answer.Problem);
			Assert.Equal("Flying", File.ReadAllText(path));
			answer.Running!.Dispose();
			Assert.Empty(File.ReadAllText(path));
		}
		finally
		{
			File.Delete(path);
		}
	}

	[Fact]
	public void AFolderThatIsNotThere_IsAnsweredWithASentence()
	{
		var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}", "name.txt");

		Assert.Contains(path, new NowRunning { FilePath = path }.Start(new()).Problem);
	}
}
