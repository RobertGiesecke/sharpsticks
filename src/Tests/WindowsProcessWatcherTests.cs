using System.Diagnostics;
using SharpSticks.DirectInput;

namespace SharpSticks.Tests;

/// <summary>With real processes: copies of a small program of Windows under a name that nothing else has.</summary>
public sealed class WindowsProcessWatcherTests : IDisposable
{
	private static readonly TimeSpan _Patience = TimeSpan.FromSeconds(20);

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _Name = $"sharpsticks-test-{Guid.NewGuid():N}.exe";
	private readonly List<Process> _Started = [];
	private readonly WindowsProcessWatcher _Watcher = new();

	public void Dispose()
	{
		foreach (var process in _Started)
		{
			End(process);
			process.Dispose();
		}

		TestFolder.Delete(_Folder, _Patience);
	}

	private Process Start()
	{
		var path = Path.Combine(_Folder, _Name);
		if (!File.Exists(path))
		{
			File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), path);
		}

		var process = Process.Start(new ProcessStartInfo(path, "-n 120 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
		_Started.Add(process);
		return process;
	}

	private static void End(Process process)
	{
		if (!process.HasExited)
		{
			process.Kill();
			process.WaitForExit();
		}
	}

	private IRuntimeCondition Open()
	{
		var condition = _Watcher.Open(ProcessEvents.For(_Name).Running);
		// That it was opened while the program runs is a change too.
		Assert.Equal(condition.IsActive, condition.Changed!.WaitOne(0));
		return condition;
	}

	[Fact]
	public void AProgram_IsSeenWhenItStarts_AndAtOnceWhenItEnds()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Processes of Windows");
		using var condition = Open();
		Assert.False(condition.IsActive);
		var process = Start();
		Assert.True(condition.Changed!.WaitOne(_Patience));
		Assert.True(condition.IsActive);

		var begin = Stopwatch.GetTimestamp();
		End(process);
		Assert.True(condition.Changed.WaitOne(_Patience));
		Assert.False(condition.IsActive);
		// It is waited for. Looking from time to time would take longer on average.
		Assert.True(Stopwatch.GetElapsedTime(begin) < TimeSpan.FromMilliseconds(700));
	}

	[Fact]
	public void TheSecondOne_KeepsItRunning()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Processes of Windows");
		var (first, second) = (Start(), Start());
		using var condition = Open();
		using var other = Open();
		Assert.True(condition.IsActive && other.IsActive);
		End(first);
		Assert.False(condition.Changed!.WaitOne(300));
		Assert.True(condition.IsActive && other.IsActive);
		End(second);
		Assert.True(condition.Changed!.WaitOne(_Patience) && other.Changed!.WaitOne(_Patience));
		Assert.False(condition.IsActive || other.IsActive);
	}

	[Fact]
	public void OnesThatAreGone_AreNotWaitedFor()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Processes of Windows");
		Start();
		for (var turn = 0; turn < 100; turn++)
		{
			using var condition = Open();
			Assert.True(condition.IsActive);
		}

		using var last = Open();
		End(_Started[0]);
		Assert.True(last.Changed!.WaitOne(_Patience));
	}
}
