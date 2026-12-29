using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SharpSticks.App.Windows;

/// <summary>
/// Reads where a shortcut (.lnk) leads, as [MS-SHLLINK] describes the file. The shell could tell it too, but only through COM,
/// and it may look for a program that has moved, which takes long.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ShortcutFile
{
	private const int HeaderSize = 0x4C;
	private const int HasIdList = 0x1;
	private const int HasLinkInfo = 0x2;
	private const int HasLocalPath = 0x1;
	private const uint EnvironmentBlock = 0xA0000001;

	/// <summary>In characters. The same text comes before it in the code page of the system.</summary>
	private const int EnvironmentText = 260;

	/// <summary>Null if it leads to no file on this PC, and for a file that isn't a shortcut.</summary>
	public static string? TargetOf(ReadOnlySpan<byte> file)
	{
		try
		{
			if (Number(file, 0) != HeaderSize)
			{
				return null;
			}

			var flags = Number(file, 0x14);
			var at = HeaderSize;
			if ((flags & HasIdList) != 0)
			{
				at += 2 + BinaryPrimitives.ReadUInt16LittleEndian(file[at..]);
			}

			return ((flags & HasLinkInfo) != 0 ? FromLinkInfo(file.Slice(at, Number(file, at))) : null) ?? FromEnvironment(file);
		}
		catch (ArgumentOutOfRangeException)
		{
			// Cut off, or not what it says it is.
			return null;
		}
	}

	private static string? FromLinkInfo(ReadOnlySpan<byte> info)
	{
		if ((Number(info, 8) & HasLocalPath) == 0)
		{
			return null;
		}

		// The Unicode texts are only there if the code page of the system can't write the path.
		var path = Number(info, 4) >= 0x24
			? Unicode(info[Number(info, 0x1C)..]) + Unicode(info[Number(info, 0x20)..])
			: Ansi(info[Number(info, 0x10)..]) + Ansi(info[Number(info, 0x18)..]);
		return path.Length > 0 ? path : null;
	}

	/// <summary>Shortcuts with a variable in their path, such as %ProgramFiles%.</summary>
	private static string? FromEnvironment(ReadOnlySpan<byte> file)
	{
		Span<byte> signature = stackalloc byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(signature, EnvironmentBlock);
		var at = file.IndexOf(signature);
		return at >= 0 && Unicode(file.Slice(at + 4 + EnvironmentText, EnvironmentText * 2)) is { Length: > 0 } path ? Environment.ExpandEnvironmentVariables(path) : null;
	}

	private static int Number(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]);

	private static string Unicode(ReadOnlySpan<byte> bytes)
	{
		var text = Encoding.Unicode.GetString(bytes[..(bytes.Length & ~1)]);
		var end = text.IndexOf('\0');
		return end < 0 ? text : text[..end];
	}

	/// <summary>In the code page of the system.</summary>
	private static string Ansi(ReadOnlySpan<byte> bytes)
	{
		var end = bytes.IndexOf((byte)0);
		if (end <= 0)
		{
			return string.Empty;
		}

		var copy = Marshal.AllocHGlobal(end);
		try
		{
			Marshal.Copy(bytes[..end].ToArray(), 0, copy, end);
			return Marshal.PtrToStringAnsi(copy, end);
		}
		finally
		{
			Marshal.FreeHGlobal(copy);
		}
	}
}
