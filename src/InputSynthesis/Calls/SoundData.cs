using System.Buffers.Binary;
using System.Diagnostics;

namespace SharpSticks.InputSynthesis.Calls;

/// <summary>A sound as the system plays it: 16 bits for each sample, the channels one after the other.</summary>
public sealed record SoundData(int Rate, int Channels, short[] Samples)
{
	/// <summary>A longer one isn't meant to be played by a macro.</summary>
	public static readonly TimeSpan LongestSound = TimeSpan.FromMinutes(10);

	private const int MaxChannels = 8;
	private const int PcmFormat = 1;
	private const int FloatFormat = 3;
	private const int ExtensibleFormat = 0xFFFE;

	/// <returns>Null if it isn't a WAV file with plain samples. Something else may still be able to read it.</returns>
	public static SoundData? TryReadWav(ReadOnlySpan<byte> file)
	{
		if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file[8..12].SequenceEqual("WAVE"u8))
		{
			return null;
		}

		var (format, channels, rate, bits) = (0, 0, 0, 0);
		var rest = file[12..];
		while (rest.Length >= 8)
		{
			var id = rest[..4];
			// A file that was cut off, or whose program never wrote the length, ends where it ends.
			var length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]), (uint)(rest.Length - 8));
			var chunk = rest.Slice(8, length);
			if (id.SequenceEqual("fmt "u8) && length >= 16)
			{
				format = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
				channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
				rate = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
				bits = BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]);
				if (format == ExtensibleFormat && length >= 26)
				{
					format = BinaryPrimitives.ReadUInt16LittleEndian(chunk[24..]);
				}
			}
			else if (id.SequenceEqual("data"u8))
			{
				return channels is < 1 or > MaxChannels || rate is < 1000 or > 384_000 ? null
					: Samples16(chunk, format, bits) is { } samples ? new(rate, channels, samples) : null;
			}

			rest = rest[Math.Min(rest.Length, 8 + length + (length & 1))..];
		}

		return null;
	}

	private static short[]? Samples16(ReadOnlySpan<byte> data, int format, int bits)
	{
		if ((format, bits) is not ((PcmFormat, 8 or 16 or 24 or 32) or (FloatFormat, 32)))
		{
			return null;
		}

		var size = bits / 8;
		var samples = new short[data.Length / size];
		for (var index = 0; index < samples.Length; index++)
		{
			var sample = data.Slice(index * size, size);
			samples[index] = (format, bits) switch
			{
				(FloatFormat, _) => (short)(Math.Clamp(BinaryPrimitives.ReadSingleLittleEndian(sample), -1f, 1f) * short.MaxValue),
				(_, 8) => (short)((sample[0] - 128) << 8),
				// The upper two bytes are the sample, the rest is finer than 16 bits.
				_ => BinaryPrimitives.ReadInt16LittleEndian(sample[^2..]),
			};
		}

		return samples;
	}

	/// <summary>The same sound at another volume, from 0 to 1.</summary>
	public SoundData At(double volume)
	{
		volume = Math.Clamp(volume, 0.0, 1.0);
		return volume == 1.0 ? this : this with { Samples = Array.ConvertAll(Samples, sample => (short)Math.Round(sample * volume)) };
	}

	/// <summary>Reads a WAV file by itself, and leaves every other one to the system.</summary>
	/// <param name="path">The file.</param>
	/// <param name="readOther">Gets the path. Throws an exception with a text for the user if it can't be read.</param>
	public static SoundData Load(string path, Func<string, SoundData> readOther)
	{
		if (!File.Exists(path))
		{
			throw new FileNotFoundException($"The sound '{Path.GetFileName(path)}' isn't there.");
		}

		return TryReadWav(File.ReadAllBytes(path)) ?? readOther(path);
	}
}

/// <summary>Plays one file. It is read once, before the first time it is played.</summary>
/// <param name="call">What to play.</param>
public abstract class SoundCall(PlaySoundCall call) : BackgroundCall
{
	private SoundData? _Sound;

	/// <summary>What <see cref="PlayAside"/> has started last.</summary>
	private Task _Aside = Task.CompletedTask;

	private SoundData Load() => SoundData.Load(call.File, ReadOther).At(call.Volume);

	protected sealed override void GetReady() => _Sound = Load();

	protected sealed override void Work(int number)
	{
		// The file may be there by now.
		_Sound ??= Load();
		if (_Sound.Samples.Length > 0)
		{
			Play(_Sound, number);
		}
	}

	/// <summary>Reads a file that isn't a simple WAV file.</summary>
	protected abstract SoundData ReadOther(string path);

	/// <summary>Returns when it is through, or soon after <see cref="BackgroundCall.IsOver"/>. Never later than after <see cref="LongestTime"/>.</summary>
	protected abstract void Play(SoundData sound, int number);

	/// <summary>After that nobody waits for the end any longer.</summary>
	protected virtual TimeSpan LongestTime(SoundData sound) => CallLimits.OfSound(sound);

	/// <summary>
	/// For a system whose calls only come back when they want to. They get a thread of their own, which is left alone if they don't. The next
	/// sound waits until it has come back after all, and isn't played if it never does.
	/// </summary>
	/// <param name="sound">The sound, for its length.</param>
	/// <param name="number">See <see cref="BackgroundCall.Work"/>.</param>
	/// <param name="play">Plays it. Gets whether it has to end.</param>
	protected void PlayAside(SoundData sound, int number, Action<Func<bool>> play)
	{
		var longest = LongestTime(sound);
		if (!WaitFor(_Aside, number, longest))
		{
			return;
		}

		var hasToEnd = false;
		var aside = _Aside = Task.Factory.StartNew(() => play(() => Volatile.Read(ref hasToEnd)), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		try
		{
			if (WaitFor(aside, number, longest))
			{
				aside.GetAwaiter().GetResult();
			}
		}
		finally
		{
			Volatile.Write(ref hasToEnd, true);
		}
	}

	/// <returns>False if the work was over before.</returns>
	private bool WaitFor(Task task, int number, TimeSpan longest)
	{
		if (task.IsCompleted)
		{
			return true;
		}

		task.ContinueWith(_ => Changed.Set(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
		var began = Stopwatch.GetTimestamp();
		while (!task.IsCompleted)
		{
			if (IsOver(number))
			{
				return false;
			}

			var left = longest - Stopwatch.GetElapsedTime(began);
			if (left <= TimeSpan.Zero)
			{
				throw new InvalidOperationException(CallLimits.SoundNotThrough);
			}

			Changed.WaitOne(left);
		}

		return true;
	}
}