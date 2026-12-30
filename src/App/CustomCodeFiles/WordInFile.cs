using System.ComponentModel;

namespace Globals.Extensions;

/// <summary>A button that is pressed while a text file has a word in it. Any other program can write the file, for example one that knows a game.</summary>
[DeriveConfig("globals.wordInFile")]
[Description("Pressed while a text file has this word in it. Another program writes the file.")]
public sealed record WordInFile : IComputedButtonSource
{
	[Description("With its folder, such as C:\\Games\\state.txt.")]
	public required string FileName { get; init; }

	public required string Word { get; init; }

	// It reads no axis and no button.
	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice => new Runtime(this, context.OutsideSignal);

	private sealed class Runtime : IRuntimeButtonSource, IOutsideRuntimeSource
	{
		/// <param name="HasWord">Whether the word was there.</param>
		/// <param name="Problem">Why the file couldn't be read, or null.</param>
		private sealed record Content(bool HasWord, string? Problem);

		private readonly WordInFile _Settings;
		private readonly OutsideSignal? _Signal;
		private readonly ManualResetEvent _End = new(false);
		private readonly Thread? _Thread;

		// The thread puts a whole new object here, so a frame never sees half of a change.
		private volatile Content _Content = new(false, null);
		private volatile bool _HasRead;

		public Runtime(WordInFile settings, OutsideSignal? signal)
		{
			(_Settings, _Signal) = (settings, signal);
			// Without a signal, somebody only tries out the settings: open nothing then.
			if (signal is not null)
			{
				_Thread = new(ReadAgainAndAgain) { IsBackground = true, Name = "Word in a file" };
				_Thread.Start();
			}
		}

		public bool IsAvailable => _HasRead && _Content.Problem is null;
		public string? Problem => _Content.Problem;
		public bool IsPressed(InputFrame frame) => _Content.HasWord;

		private void ReadAgainAndAgain()
		{
			do
			{
				var content = Read();
				if (!_HasRead || content != _Content)
				{
					(_Content, _HasRead) = (content, true);
					// The next frame comes at once, also if nothing moves on a device.
					_Signal!.Set();
				}
			} while (!_End.WaitOne(TimeSpan.FromMilliseconds(100)));
		}

		private Content Read()
		{
			try
			{
				// The other program can still write or delete the file meanwhile.
				using var file = new FileStream(_Settings.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				using var reader = new StreamReader(file);
				return new(reader.ReadToEnd().Contains(_Settings.Word, StringComparison.OrdinalIgnoreCase), null);
			}
			catch (Exception exception)
			{
				return new(false, $"{_Settings.FileName} can't be read: {exception.Message}");
			}
		}

		public void Dispose()
		{
			_End.Set();
			_Thread?.Join();
			_End.Dispose();
		}
	}
}
