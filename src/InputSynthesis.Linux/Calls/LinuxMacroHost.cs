using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.InputSynthesis.Linux.Calls;

/// <summary>Sounds through PulseAudio or PipeWire, speech with speech-dispatcher, and programs. Another profile is for the app.</summary>
public sealed class LinuxMacroHost : IMacroHost
{
	public static readonly LinuxMacroHost Instance = new();

	public IPreparedCall? Prepare(MacroCall call) => call switch
	{
		PlaySoundCall sound => new LinuxSoundCall(sound).BeginReady(),
		SpeakCall speech => new LinuxSpeechCall(speech).BeginReady(),
		StartProgramCall program => new ProgramCall(program),
		_ => null,
	};
}

/// <summary>Plays with libpulse-simple, which PipeWire has too. Files other than WAV are read by libsndfile.</summary>
internal sealed partial class LinuxSoundCall(PlaySoundCall call) : SoundCall(call)
{
	private const string Pulse = "libpulse-simple.so.0";
	private const string SoundFile = "libsndfile.so.1";
	private const int Playback = 1;
	private const int Signed16Bits = 3;
	private const int ForReading = 0x10;

	/// <summary>A sound goes out in parts of this length, so it ends this soon when it has to.</summary>
	private const int PartsPerSecond = 20;

	[StructLayout(LayoutKind.Sequential)]
	private struct PulseFormat
	{
		public int Format;
		public uint Rate;
		public byte Channels;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct SoundFileInfo
	{
		public long Frames;
		public int Rate;
		public int Channels;
		public int Format;
		public int Sections;
		public int CanSeek;
	}

	[LibraryImport(Pulse, StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint pa_simple_new(string? server, string name, int direction, string? device, string stream, in PulseFormat format, nint map, nint attributes,
		out int error);

	[LibraryImport(Pulse)]
	private static partial int pa_simple_write(nint connection, ReadOnlySpan<short> data, nuint bytes, out int error);

	[LibraryImport(Pulse)]
	private static partial int pa_simple_drain(nint connection, out int error);

	[LibraryImport(Pulse)]
	private static partial int pa_simple_flush(nint connection, out int error);

	[LibraryImport(Pulse)]
	private static partial void pa_simple_free(nint connection);

	[LibraryImport(SoundFile, StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint sf_open(string path, int mode, ref SoundFileInfo info);

	[LibraryImport(SoundFile)]
	private static partial long sf_readf_short(nint file, Span<short> samples, long frames);

	[LibraryImport(SoundFile)]
	private static partial int sf_close(nint file);

	protected override SoundData ReadOther(string path)
	{
		var info = new SoundFileInfo();
		nint file;
		try
		{
			file = sf_open(path, ForReading, ref info);
		}
		catch (DllNotFoundException exception)
		{
			throw new InvalidOperationException("Only WAV files can be played here. For others, install libsndfile.", exception);
		}

		if (file == 0 || info.Channels < 1 || info.Rate < 1)
		{
			throw new InvalidOperationException($"'{Path.GetFileName(path)}' can't be played.");
		}

		try
		{
			var frames = Math.Clamp(info.Frames, 0, (long)(info.Rate * SoundData.LongestSound.TotalSeconds));
			var samples = new short[frames * info.Channels];
			var read = sf_readf_short(file, samples, frames);
			return new(info.Rate, info.Channels, read == frames ? samples : samples[..(int)(Math.Max(0, read) * info.Channels)]);
		}
		finally
		{
			sf_close(file);
		}
	}

	protected override void Play(SoundData sound, int number)
	{
		var format = new PulseFormat { Format = Signed16Bits, Rate = (uint)sound.Rate, Channels = (byte)sound.Channels };
		nint connection;
		try
		{
			connection = pa_simple_new(null, "SharpSticks", Playback, null, "Macro", format, 0, 0, out _);
		}
		catch (DllNotFoundException exception)
		{
			throw new InvalidOperationException("No sound can be played: libpulse is not installed.", exception);
		}

		if (connection == 0)
		{
			throw new InvalidOperationException("No sound can be played: neither PulseAudio nor PipeWire answers.");
		}

		try
		{
			var part = Math.Max(1, sound.Rate / PartsPerSecond) * sound.Channels;
			for (var start = 0; start < sound.Samples.Length; start += part)
			{
				if (IsOver(number))
				{
					pa_simple_flush(connection, out _);
					return;
				}

				var samples = sound.Samples.AsSpan(start, Math.Min(part, sound.Samples.Length - start));
				if (pa_simple_write(connection, samples, (nuint)(samples.Length * sizeof(short)), out _) < 0)
				{
					throw new InvalidOperationException("The sound could not be played.");
				}
			}

			pa_simple_drain(connection, out _);
		}
		finally
		{
			pa_simple_free(connection);
		}
	}
}

/// <summary>Says a text with spd-say, the program of speech-dispatcher, which most desktops have.</summary>
internal sealed class LinuxSpeechCall(SpeakCall call) : BackgroundCall
{
	private const string Program = "spd-say";
	private const string Missing = "This PC can't speak: speech-dispatcher (spd-say) is not installed.";

	internal static ProcessStartInfo CommandFor(SpeakCall call)
	{
		var info = new ProcessStartInfo(Program) { UseShellExecute = false };
		info.ArgumentList.Add("--wait");
		info.ArgumentList.Add("--rate");
		// From -100 to 100. Each doubling is half of the way.
		info.ArgumentList.Add(Percent(call.Speed > 0 ? Math.Log2(call.Speed) * 50 : 0));
		info.ArgumentList.Add("--volume");
		info.ArgumentList.Add(Percent(Math.Clamp(call.Volume, 0, 1) * 200 - 100));
		if (call.Voice is { Length: > 0 } voice)
		{
			info.ArgumentList.Add("--synthesis-voice");
			info.ArgumentList.Add(voice);
		}

		// So that a text that starts with a line is no option.
		info.ArgumentList.Add("--");
		info.ArgumentList.Add(call.Text);
		return info;

		static string Percent(double value) => ((int)Math.Round(Math.Clamp(value, -100, 100))).ToString(CultureInfo.InvariantCulture);
	}

	protected override void GetReady()
	{
		if ((Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(':').All(static folder => !File.Exists(Path.Combine(folder, Program))))
		{
			throw new InvalidOperationException(Missing);
		}
	}

	protected override void Work(int number)
	{
		Process process;
		try
		{
			process = Process.Start(CommandFor(call))!;
		}
		catch (Win32Exception exception)
		{
			throw new InvalidOperationException(Missing, exception);
		}

		using (process)
		{
			while (!process.WaitForExit(30))
			{
				if (IsOver(number))
				{
					process.Kill();
					return;
				}
			}

			if (process.ExitCode != 0)
			{
				throw new InvalidOperationException("This PC can't speak: speech-dispatcher doesn't answer.");
			}
		}
	}
}