namespace SharpSticks.InputSynthesis.Calls;

/// <summary>
/// How long a sound or a text may take. The system may never say that it is through, for example without a device for the sound, and a macro
/// that waits for the end would wait for good.
/// </summary>
public static class CallLimits
{
	public const string SoundNotThrough = "The sound doesn't finish. Is a sound device connected?";
	public const string VoiceNotThrough = "The voice doesn't finish. Is a sound device connected?";

	private static readonly TimeSpan _Spare = TimeSpan.FromSeconds(5);

	/// <summary>Far more than any voice needs for a letter.</summary>
	private const double LongestPerLetter = 0.15;

	private const double UsualPerLetter = 0.07;
	private const double UsualBegin = 0.3;

	public static TimeSpan OfSound(SoundData sound) => TimeSpan.FromSeconds((double)sound.Samples.Length / sound.Channels / sound.Rate) + _Spare;

	public static TimeSpan OfSpeech(SpeakCall call) => TimeSpan.FromSeconds(call.Text.Length * LongestPerLetter / SpeedOf(call)) + _Spare;

	/// <summary>About how long a text takes, where the system says too early that it is through.</summary>
	public static TimeSpan UsualOfSpeech(SpeakCall call) => TimeSpan.FromSeconds(UsualBegin + call.Text.Length * UsualPerLetter / SpeedOf(call));

	/// <summary>No voice goes further than that, whatever it is told.</summary>
	private static double SpeedOf(SpeakCall call) => call.Speed > 0 ? Math.Clamp(call.Speed, 0.25, 3) : 1;
}

/// <summary>Counts the time of the texts that are said at once. They take turns, so each has the time of those before it as well.</summary>
/// <param name="time">The clock.</param>
public sealed class SpeechTurns(TimeProvider time)
{
	public static readonly SpeechTurns OfThisProcess = new(TimeProvider.System);

	private readonly Lock _Gate = new();
	private int _Speaking;
	private long _FreeAt;

	/// <summary>Call it when the text goes to the voice, and dispose what it returns when the text is over.</summary>
	public Turn Begin(SpeakCall call)
	{
		lock (_Gate)
		{
			var now = time.GetTimestamp();
			_FreeAt = (_Speaking++ > 0 ? Math.Max(now, _FreeAt) : now) + (long)(CallLimits.OfSpeech(call).TotalSeconds * time.TimestampFrequency);
			return new(this, now, _FreeAt);
		}
	}

	/// <summary>The time of one text.</summary>
	public sealed class Turn : IDisposable
	{
		private readonly SpeechTurns _Turns;
		private readonly long _Began;
		private readonly long _Until;

		internal Turn(SpeechTurns turns, long began, long until) => (_Turns, _Began, _Until) = (turns, began, until);

		public TimeSpan Elapsed => _Turns.Time.GetElapsedTime(_Began);

		/// <summary>Nobody has to wait for it any longer.</summary>
		public bool IsTooLong => _Turns.Time.GetTimestamp() > _Until;

		public void Dispose()
		{
			lock (_Turns._Gate)
			{
				_Turns._Speaking--;
			}
		}
	}

	private TimeProvider Time => time;
}
