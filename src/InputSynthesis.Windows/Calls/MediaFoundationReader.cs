using System.Runtime.InteropServices;
using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.InputSynthesis.Windows.Calls;

/// <summary>Reads what Windows can play, such as MP3, into samples. Plays nothing.</summary>
internal static unsafe class MediaFoundationReader
{
	private const uint Version = 0x00020070;
	private const uint LightStart = 1;
	private const uint FirstAudioStream = 0xFFFFFFFD;
	private const uint EndOfStream = 2;
	private const uint ReadError = 1;

	// By their places in the headers of Windows.
	private const int SetUInt32 = 21;
	private const int SetGuid = 24;
	private const int GetUInt32 = 7;
	private const int GetCurrentMediaType = 6;
	private const int SetCurrentMediaType = 7;
	private const int ReadSample = 9;
	private const int ConvertToContiguousBuffer = 41;
	private const int Lock = 3;
	private const int Unlock = 4;

	private static readonly Guid _MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
	private static readonly Guid _Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
	private static readonly Guid _Audio = new("73647561-0000-0010-8000-00aa00389b71");
	private static readonly Guid _Pcm = new("00000001-0000-0010-8000-00aa00389b71");
	private static readonly Guid _ChannelCount = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
	private static readonly Guid _SamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
	private static readonly Guid _BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");

	[DllImport("mfplat.dll", ExactSpelling = true)]
	private static extern int MFStartup(uint version, uint flags);

	[DllImport("mfplat.dll", ExactSpelling = true)]
	private static extern int MFShutdown();

	[DllImport("mfplat.dll", ExactSpelling = true)]
	private static extern int MFCreateMediaType(out nint type);

	[DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
	private static extern int MFCreateSourceReaderFromURL(string url, nint attributes, out nint reader);

	/// <exception cref="InvalidOperationException">Windows can't read it. The text is for the user.</exception>
	public static SoundData Read(string path)
	{
		var problem = $"Windows can't play '{Path.GetFileName(path)}'.";
		using var use = ComObject.Use();
		try
		{
			Check(MFStartup(Version, LightStart));
		}
		// The N editions of Windows come without it.
		catch (DllNotFoundException exception)
		{
			throw new InvalidOperationException($"{problem} This Windows has no Media Foundation, so only WAV files work.", exception);
		}

		try
		{
			Check(MFCreateSourceReaderFromURL(path, 0, out var readerPointer));
			using var reader = new ComObject(readerPointer);
			Check(MFCreateMediaType(out var wantedPointer));
			using (var wanted = new ComObject(wantedPointer))
			{
				Set(wanted, _MajorType, _Audio);
				Set(wanted, _Subtype, _Pcm);
				SetNumber(wanted, _BitsPerSample, 16);
				Check(((delegate* unmanaged[Stdcall]<nint, uint, uint*, nint, int>)reader[SetCurrentMediaType])(reader.Pointer, FirstAudioStream, null, wanted.Pointer));
			}

			nint typePointer;
			Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)reader[GetCurrentMediaType])(reader.Pointer, FirstAudioStream, &typePointer));
			using var type = new ComObject(typePointer);
			var channels = Get(type, _ChannelCount);
			var rate = Get(type, _SamplesPerSecond);
			return new(rate, channels, ReadSamples(reader, (long)(rate * (long)channels * SoundData.LongestSound.TotalSeconds)));
		}
		finally
		{
			MFShutdown();
		}

		void Check(int result)
		{
			if (result < 0)
			{
				throw new InvalidOperationException(problem);
			}
		}

		void Set(ComObject type, Guid key, Guid value) =>
			Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)type[SetGuid])(type.Pointer, &key, &value));

		void SetNumber(ComObject type, Guid key, uint value) =>
			Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)type[SetUInt32])(type.Pointer, &key, value));

		int Get(ComObject type, Guid key)
		{
			uint value;
			Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)type[GetUInt32])(type.Pointer, &key, &value));
			return (int)value;
		}

		short[] ReadSamples(ComObject reader, long most)
		{
			using var all = new MemoryStream();
			while (all.Length / sizeof(short) < most)
			{
				uint stream, flags;
				long time;
				nint samplePointer;
				Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)reader[ReadSample])(
					reader.Pointer, FirstAudioStream, 0, &stream, &flags, &time, &samplePointer));
				using var sample = new ComObject(samplePointer);
				if ((flags & ReadError) != 0)
				{
					throw new InvalidOperationException(problem);
				}

				if (samplePointer != 0)
				{
					nint bufferPointer;
					Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)sample[ConvertToContiguousBuffer])(sample.Pointer, &bufferPointer));
					using var buffer = new ComObject(bufferPointer);
					byte* data;
					uint length;
					Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)buffer[Lock])(buffer.Pointer, &data, null, &length));
					all.Write(new(data, (int)length));
					((delegate* unmanaged[Stdcall]<nint, int>)buffer[Unlock])(buffer.Pointer);
				}

				if ((flags & EndOfStream) != 0)
				{
					break;
				}
			}

			return MemoryMarshal.Cast<byte, short>(all.GetBuffer().AsSpan(0, (int)all.Length & ~1)).ToArray();
		}
	}
}