using System.Collections.Immutable;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Which output devices the driver may be asked about. No process is started and no driver is asked.</summary>
public sealed class RunningOutputsTests : IAsyncDisposable
{
	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly ManualTimers _Clock = new();
	private readonly ProfileSupervisor _Supervisor = new(static _ => new Silent(), null);
	private readonly RunningOutputs _Outputs;

	public RunningOutputsTests() => _Outputs = new(_Supervisor, _Clock);

	public async ValueTask DisposeAsync()
	{
		await _Supervisor.DisposeAsync();
		_Outputs.Dispose();
		Directory.Delete(_Folder, recursive: true);
	}

	/// <summary>A process that says that it runs, and ends when it is told to.</summary>
	private sealed class Silent : IRunnerProcess
	{
		private readonly System.IO.Pipelines.Pipe _Said = new();
		private readonly TaskCompletionSource _End = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public Silent()
		{
			Output = new StreamReader(_Said.Reader.AsStream());
			Input = new Commands(this);
			Say(new(RunnerStatus.Running));
		}

		private void Say(RunnerMessage message) => new RunnerFrameWriter(_Said.Writer.AsStream(leaveOpen: true)).Write(RunnerFrameKind.Status, message.ToContent());

		private void End()
		{
			Say(new(RunnerStatus.Stopped));
			_Said.Writer.Complete();
			_End.TrySetResult();
		}

		private sealed class Commands(Silent process) : StringWriter
		{
			public override void WriteLine(string? value)
			{
				if (value == RunnerMessage.StopCommand)
				{
					process.End();
				}
			}
		}

		public TextWriter Input { get; }
		public TextReader Output { get; }
		public TextReader Errors { get; } = new StringReader(string.Empty);
		public Task WaitForExitAsync() => _End.Task;
		public void Kill() => End();

		public void Dispose()
		{
		}
	}

	private ProfileEntry Save(string text)
	{
		var path = Path.Combine(_Folder, "test.sharpsticks.json");
		File.WriteAllText(path, text);
		return new(path, "Test", IsReadable: true);
	}

	private string[] Asks() => DeviceArguments.Of(_Outputs.NotToAsk);

	[Fact]
	public async Task WhileAProfileRuns_ItsOwnDevicesAreLeftOut_AndNoneIsAskedAboutWhileItStartsOrStops()
	{
		Assert.Equal(["devices", "--output-status"], Asks());

		await _Supervisor.SwitchToAsync(Save(Json(AxisRoute()))).WaitAsync(Patience.Limit);
		Assert.Equal([1u], _Outputs.Slots);
		Assert.Equal(["devices"], Asks());
		_Clock.Pass(RunningOutputs.Pause);
		Assert.Equal(["devices"], Asks());
		_Clock.Pass(1.Milliseconds);
		Assert.Equal(["devices", "--output-status", "1"], Asks());

		await _Supervisor.StopAsync().WaitAsync(Patience.Limit);
		// The supervisor says so on another thread, right after the process has ended.
		Assert.True(SpinWait.SpinUntil(() => _Outputs.Slots.IsEmpty, Patience.Limit));
		Assert.Equal(["devices"], Asks());
		_Clock.Pass(RunningOutputs.Pause + 1.Milliseconds);
		Assert.Equal(["devices", "--output-status"], Asks());
	}

	[Fact]
	public async Task IfNobodyKnowsWhatTheProfileHolds_NothingIsAsked()
	{
		// Its file is broken by the time the start is heard of.
		var entry = Save(Json(AxisRoute()));
		_Supervisor.Changed += Break;
		using var late = new RunningOutputs(_Supervisor, _Clock);
		await _Supervisor.SwitchToAsync(entry).WaitAsync(Patience.Limit);
		_Supervisor.Changed -= Break;

		_Clock.Pass(RunningOutputs.Pause + 1.Milliseconds);
		Assert.Null(late.NotToAsk);
		Assert.Empty(late.Slots);

		void Break() => File.WriteAllText(entry.Path, "{");
	}

	[Fact]
	public void TheNumbers_AreReadAsTheyAreWritten()
	{
		ImmutableHashSet<uint> slots = [12, 3];
		Assert.Equal(["devices", "--output-status", "3,12"], DeviceArguments.Of(slots));
		Assert.True(slots.SetEquals(DeviceArguments.ReadNotToAsk("3,12")!));
		Assert.All(["", "x", "1,", "-1", "1 2", "1,x"], static text => Assert.Null(DeviceArguments.ReadNotToAsk(text)));
	}
}
