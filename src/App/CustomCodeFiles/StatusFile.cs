namespace Globals.Extensions;

/// <summary>Writes a text into a file while it is on, and another one when it is off. A streaming program can show it.</summary>
[DeriveConfig("globals.statusFile")]
public sealed record StatusFile : ButtonTarget
{
	/// <summary>The file with its whole path. Its text is replaced each time.</summary>
	public required string FilePath { get; init; }

	public string WhenOn { get; init; } = "on";
	public string WhenOff { get; init; } = "off";

	public override IButtonStateSink CreateRuntimeSink(IButtonSinkContext context) => new Sink(FilePath, WhenOn, WhenOff);

	private sealed class Sink : IButtonStateSink, IDisposable
	{
		private const int Nothing = -1;

		private readonly AutoResetEvent _Changed = new(false);
		private readonly Thread _Writer;
		private volatile int _Wanted = Nothing;
		private volatile bool _IsClosing;

		public Sink(string path, string whenOn, string whenOff)
		{
			_Writer = new(() => Write(path, whenOn, whenOff)) { IsBackground = true, Name = "Status file" };
			_Writer.Start();
		}

		// The profile stands still while this runs. So it only says what to write.
		public void SetButtonState(bool pressed)
		{
			_Wanted = pressed ? 1 : 0;
			_Changed.Set();
		}

		// It has been switched off before this is called. That still has to get into the file.
		public void Dispose()
		{
			_IsClosing = true;
			_Changed.Set();
			_Writer.Join();
			_Changed.Dispose();
		}

		private void Write(string path, string whenOn, string whenOff)
		{
			var written = Nothing;
			var hasFailed = false;
			while (true)
			{
				_Changed.WaitOne(hasFailed ? 100 : Timeout.Infinite);
				var isClosing = _IsClosing;
				var wanted = _Wanted;
				if (wanted != written)
				{
					try
					{
						File.WriteAllText(path, wanted == 1 ? whenOn : whenOff);
						(written, hasFailed) = (wanted, false);
					}
					catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
					{
						// Another program has the file open. An exception here would end the whole profile.
						hasFailed = true;
					}
				}

				if (isClosing)
				{
					return;
				}
			}
		}
	}
}
