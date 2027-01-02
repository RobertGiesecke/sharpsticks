using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.InputSynthesis.Windows.Calls;

/// <summary>Plays a sound with waveOut, which mixes it with everything else. Files other than WAV are read by Media Foundation.</summary>
internal sealed partial class WindowsSoundCall(PlaySoundCall call) : SoundCall(call)
{
	private const uint WaveMapper = 0xFFFFFFFF;
	private const uint CallbackEvent = 0x00050000;
	private const ushort PcmFormat = 1;
	private const uint HeaderDone = 1;

	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	private struct WaveFormat
	{
		public ushort Format;
		public ushort Channels;
		public uint Rate;
		public uint BytesPerSecond;
		public ushort BytesPerFrame;
		public ushort Bits;
		public ushort ExtraSize;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct WaveHeader
	{
		public nint Data;
		public uint Length;
		public uint Recorded;
		public nint User;
		public uint Flags;
		public uint Loops;
		public nint Next;
		public nint Reserved;
	}

	[LibraryImport("winmm.dll")]
	private static partial uint waveOutOpen(out nint device, uint deviceId, in WaveFormat format, nint callback, nint instance, uint flags);

	[LibraryImport("winmm.dll")]
	private static unsafe partial uint waveOutPrepareHeader(nint device, WaveHeader* header, uint size);

	[LibraryImport("winmm.dll")]
	private static unsafe partial uint waveOutUnprepareHeader(nint device, WaveHeader* header, uint size);

	[LibraryImport("winmm.dll")]
	private static unsafe partial uint waveOutWrite(nint device, WaveHeader* header, uint size);

	[LibraryImport("winmm.dll")]
	private static partial uint waveOutReset(nint device);

	[LibraryImport("winmm.dll")]
	private static partial uint waveOutClose(nint device);

	protected override SoundData ReadOther(string path) => MediaFoundationReader.Read(path);

	protected override unsafe void Play(SoundData sound, int number)
	{
		var bytesPerFrame = sound.Channels * sizeof(short);
		var format = new WaveFormat
		{
			Format = PcmFormat,
			Channels = (ushort)sound.Channels,
			Rate = (uint)sound.Rate,
			BytesPerSecond = (uint)(sound.Rate * bytesPerFrame),
			BytesPerFrame = (ushort)bytesPerFrame,
			Bits = 16,
		};
		// Windows sets it when the sound is through, and whoever wants it to end sets it too.
		if (waveOutOpen(out var device, WaveMapper, format, Changed.SafeWaitHandle.DangerousGetHandle(), 0, CallbackEvent) != 0)
		{
			throw new InvalidOperationException("No sound can be played. Is there a device for it on this PC?");
		}

		try
		{
			fixed (short* samples = sound.Samples)
			{
				var header = new WaveHeader { Data = (nint)samples, Length = (uint)(sound.Samples.Length * sizeof(short)) };
				var size = (uint)sizeof(WaveHeader);
				if (waveOutPrepareHeader(device, &header, size) != 0 || waveOutWrite(device, &header, size) != 0)
				{
					throw new InvalidOperationException("The sound could not be played.");
				}

				var (began, longest) = (Stopwatch.GetTimestamp(), LongestTime(sound));
				var left = longest;
				while ((Volatile.Read(ref header.Flags) & HeaderDone) == 0 && !IsOver(number) && left > TimeSpan.Zero)
				{
					Changed.WaitOne(left);
					left = longest - Stopwatch.GetElapsedTime(began);
				}

				var isTooLong = (Volatile.Read(ref header.Flags) & HeaderDone) == 0 && !IsOver(number);
				// Without it, the header can't be given back before the end.
				waveOutReset(device);
				waveOutUnprepareHeader(device, &header, size);
				if (isTooLong)
				{
					throw new InvalidOperationException(CallLimits.SoundNotThrough);
				}
			}
		}
		finally
		{
			waveOutClose(device);
		}
	}
}