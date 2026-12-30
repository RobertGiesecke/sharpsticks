using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SharpSticks.Profiles;

/// <summary>
/// Makes a text unreadable for other accounts and other PCs. Windows does that with the account of the user. Elsewhere, only the rights of the
/// file protect it.
/// </summary>
internal static class SecretProtection
{
	private const string OfWindows = "windows:";
	private const string Plain = "plain:";

	/// <summary>Never ask the user anything.</summary>
	private const int NoUi = 1;

	public static string Protect(string secret)
	{
		var bytes = Encoding.UTF8.GetBytes(secret);
		return OperatingSystem.IsWindows() ? OfWindows + System.Convert.ToBase64String(Convert(bytes, isOpening: false)) : Plain + System.Convert.ToBase64String(bytes);
	}

	/// <returns>Null if it was protected for another account or PC, or isn't a secret.</returns>
	public static string? TryOpen(string stored)
	{
		try
		{
			return stored.StartsWith(Plain, StringComparison.Ordinal) ? Encoding.UTF8.GetString(System.Convert.FromBase64String(stored[Plain.Length..]))
				: OperatingSystem.IsWindows() && stored.StartsWith(OfWindows, StringComparison.Ordinal)
					? Encoding.UTF8.GetString(Convert(System.Convert.FromBase64String(stored[OfWindows.Length..]), isOpening: true))
				: null;
		}
		catch (Exception exception) when (exception is FormatException or Win32Exception)
		{
			return null;
		}
	}

	[SupportedOSPlatform("windows")]
	private static byte[] Convert(byte[] bytes, bool isOpening)
	{
		var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
		try
		{
			var source = new Blob { Size = bytes.Length, Data = pinned.AddrOfPinnedObject() };
			Blob result;
			var isDone = isOpening
				? CryptUnprotectData(in source, 0, 0, 0, 0, NoUi, out result)
				: CryptProtectData(in source, 0, 0, 0, 0, NoUi, out result);
			if (!isDone)
			{
				throw new Win32Exception(Marshal.GetLastPInvokeError());
			}

			try
			{
				var converted = new byte[result.Size];
				Marshal.Copy(result.Data, converted, 0, result.Size);
				return converted;
			}
			finally
			{
				LocalFree(result.Data);
			}
		}
		finally
		{
			pinned.Free();
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct Blob
	{
		public int Size;
		public nint Data;
	}

	[DllImport("crypt32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CryptProtectData(in Blob source, nint description, nint entropy, nint reserved, nint prompt, int flags, out Blob result);

	[DllImport("crypt32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CryptUnprotectData(in Blob source, nint description, nint entropy, nint reserved, nint prompt, int flags, out Blob result);

	[DllImport("kernel32.dll")]
	private static extern nint LocalFree(nint memory);
}
