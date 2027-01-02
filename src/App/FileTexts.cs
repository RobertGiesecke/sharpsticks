using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// The texts of the files in the profile folder, each as it was read last. Every request looks at all of them, so a file that is
/// still the same is always the same string, and nothing is kept a second time. It is read each time, because neither its time nor its
/// size says for sure that it is still the same.
/// </summary>
internal sealed class FileTexts
{
	private readonly ConcurrentDictionary<string, Known> _Known = new(StringComparer.OrdinalIgnoreCase);
	private readonly ConditionalWeakTable<string, DeviceFileFacts> _Facts = [];

	private sealed record Known(string Text, byte[] Hash);

	/// <inheritdoc cref="SafeRead.Text(string)"/>
	public string Read(string path) => SafeRead.Text(path, Thread.Sleep, ReadAtOnce);

	/// <inheritdoc cref="SafeRead.TextOrNull(string)"/>
	public string? ReadOrNull(string path) => SafeRead.TextOrNull(path, Thread.Sleep, ReadAtOnce);

	/// <inheritdoc cref="SafeRead.TextAtOnce"/>
	public string ReadAtOnce(string path)
	{
		using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
		// One byte more, to see whether it has grown.
		var buffer = ArrayPool<byte>.Shared.Rent(checked((int)RandomAccess.GetLength(file) + 1));
		try
		{
			var count = 0;
			while (RandomAccess.Read(file, buffer.AsSpan(count), count) is > 0 and var more)
			{
				count += more;
				if (count == buffer.Length)
				{
					var larger = ArrayPool<byte>.Shared.Rent(count * 2);
					buffer.AsSpan(0, count).CopyTo(larger);
					ArrayPool<byte>.Shared.Return(buffer);
					buffer = larger;
				}
			}

			var bytes = buffer.AsSpan(0, count);
			Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
			SHA256.HashData(bytes, hash);
			if (_Known.GetValueOrDefault(path) is { } known && hash.SequenceEqual(known.Hash))
			{
				return known.Text;
			}

			var text = Decode(buffer, count);
			_Known[path] = new(text, hash.ToArray());
			return text;
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}
	}

	// As a StreamReader does it: an editor can have written the file with another encoding.
	private static string Decode(byte[] buffer, int count)
	{
		var bytes = buffer.AsSpan(0, count);
		if (bytes.StartsWith(Encoding.UTF8.Preamble))
		{
			return Encoding.UTF8.GetString(bytes[Encoding.UTF8.Preamble.Length..]);
		}

		if (bytes is not ([0xFE, 0xFF, ..] or [0xFF, 0xFE, ..] or [0, 0, 0xFE, 0xFF, ..]))
		{
			return Encoding.UTF8.GetString(bytes);
		}

		using var reader = new StreamReader(new MemoryStream(buffer, 0, count));
		return reader.ReadToEnd();
	}

	/// <summary>The file is gone.</summary>
	public void Forget(string path) => _Known.TryRemove(path, out _);

	/// <summary>What a text says as a device file. Worked out once for each.</summary>
	public DeviceFileFacts FactsOf(string text) => _Facts.GetValue(text, static text => new(text));
}

/// <summary>What the text of a file says as a device file.</summary>
internal sealed class DeviceFileFacts(string text)
{
	private bool? _IsReadable;
	private int? _Size;

	/// <summary>Whether it has devices and no profile. Null if nobody can tell, because it is half written or broken.</summary>
	public bool? IsDevices { get; } = KindOf(text);

	/// <summary>Whether the library can be taken from it.</summary>
	public bool IsReadable => _IsReadable ??= Read() is not null;

	/// <summary>How much is in it, however it is written. 0 if it can't be read.</summary>
	public int Size => _Size ??= Read() is { } devices ? ProfileJson.Write(devices).Length : 0;

	private DeviceFileDocument? Read()
	{
		try
		{
			return ProfileJson.ParseDevices(text);
		}
		catch (ProfileException)
		{
			return null;
		}
	}

	private static bool? KindOf(string text)
	{
		try
		{
			using var document = JsonDocument.Parse(text);
			return document.RootElement.ValueKind == JsonValueKind.Object
			       && document.RootElement.TryGetProperty("fileKind", out var kind) && kind.ValueKind == JsonValueKind.String
			       && kind.GetString() == DeviceFileDocument.DevicesFileKind;
		}
		catch (JsonException)
		{
			return null;
		}
	}
}
