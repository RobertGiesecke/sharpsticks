namespace Globals.Extensions;

public enum StatusColorLevel
{
	Off,
	Half,
	Full,
}

/// <summary>What a rule shows. The editor has a grid with all 27 colors to choose from.</summary>
[ChoiceGrid(Across = [nameof(Green), nameof(Blue)], Down = [nameof(Red)], Show = nameof(Preview))]
public readonly record struct StatusColorValue(StatusColorLevel Red, StatusColorLevel Green, StatusColorLevel Blue)
{
	[Preview(PreviewAs.Color)]
	public string Preview => $"#{Hex(Red)}{Hex(Green)}{Hex(Blue)}";

	/// <summary>What "Hold to test" shows as long as there is no rule.</summary>
	[TestValue]
	public static StatusColorValue White => new(StatusColorLevel.Full, StatusColorLevel.Full, StatusColorLevel.Full);

	private static string Hex(StatusColorLevel level) => level switch { StatusColorLevel.Off => "00", StatusColorLevel.Half => "80", _ => "FF" };
}

/// <summary>Writes a color into a file, such as #FF8000. A streaming program can show it.</summary>
[DeriveConfig("globals.statusColor")]
public sealed record StatusColor : OutputTarget<StatusColorValue>
{
	/// <summary>The file with its whole path. Its text is replaced each time.</summary>
	public required string FilePath { get; init; }

	public override IOutputSink<StatusColorValue> CreateRuntimeSink(IOutputSinkContext context) => new Sink(FilePath);

	private sealed class Sink : IOutputSink<StatusColorValue>, IDisposable
	{
		private readonly Lock _Gate = new();
		private readonly AutoResetEvent _Changed = new(false);
		private readonly Thread _Writer;
		private (bool IsSet, StatusColorValue Color) _Wanted;
		private volatile bool _IsClosing;

		public Sink(string path)
		{
			_Writer = new(() => Write(path)) { IsBackground = true, Name = "Status color" };
			_Writer.Start();
		}

		// The profile stands still while this runs. So it only says what to write.
		public void Set(StatusColorValue value) => Want((true, value));

		public void Release() => Want((false, default));

		private void Want((bool IsSet, StatusColorValue Color) wanted)
		{
			lock (_Gate)
			{
				_Wanted = wanted;
			}

			_Changed.Set();
		}

		// It has been released before this is called. That still has to get into the file.
		public void Dispose()
		{
			_IsClosing = true;
			_Changed.Set();
			_Writer.Join();
			_Changed.Dispose();
		}

		private void Write(string path)
		{
			string? written = null;
			var hasFailed = false;
			while (true)
			{
				_Changed.WaitOne(hasFailed ? 100 : Timeout.Infinite);
				var isClosing = _IsClosing;
				(bool IsSet, StatusColorValue Color) wanted;
				lock (_Gate)
				{
					wanted = _Wanted;
				}

				var text = wanted.IsSet ? wanted.Color.Preview : string.Empty;
				if (text != written)
				{
					try
					{
						File.WriteAllText(path, text);
						(written, hasFailed) = (text, false);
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
