using System.Globalization;
using System.Runtime.InteropServices;

namespace SharpSticks.LinuxOutput;

/// <summary>
/// The user who has started this with sudo, doas or pkexec. Root may always write, so what is asked for is whether this user may. It only
/// reads what the system knows about them, and runs nothing of theirs.
/// </summary>
internal static partial class UserBehindRoot
{
	/// <summary>Who it is, as one of the two. Both come from variables that anybody can set, so the system has to know them too.</summary>
	internal readonly record struct Claim(uint? Id, string? Name);

	/// <param name="variable">Gives an environment variable.</param>
	/// <returns>Null if there is no such user, or if it isn't clear who it is.</returns>
	public static Claim? Find(Func<string, string?> variable)
	{
		var (sudo, doas, window) = (Value("SUDO_UID"), Value("DOAS_USER"), Value("PKEXEC_UID"));
		return (sudo, doas, window) switch
		{
			(not null, null, null) => OfId(sudo),
			(null, not null, null) => doas is "root" || doas.Any(char.IsControl) ? null : new(null, doas),
			(null, null, not null) => OfId(window),
			// None, or one that was started with another.
			_ => null,
		};

		string? Value(string name) => variable(name) is { Length: > 0 } value ? value : null;

		// Root with sudo is still only root. The largest number means "nobody" to the kernel.
		static Claim? OfId(string text) => uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id is not (0 or uint.MaxValue) ? new(id, null) : null;
	}

	/// <returns>Null if that can't be told.</returns>
	public static unsafe bool? CanWrite(string path)
	{
		if (Find(Environment.GetEnvironmentVariable) is not { } claim)
		{
			return null;
		}

		try
		{
			var entry = claim.Id is { } id ? GetUser(id) : GetUser(claim.Name!);
			if (entry is null || entry->Id == 0 || RightsOf(path) is not { } rights)
			{
				return null;
			}

			// The entry is only lent, so its number is read before the next question. 65536 groups are all that the kernel takes for one user.
			var user = entry->Id;
			var (groups, count) = (new uint[65536], 65536);
			return GetGroups(entry->Name, entry->Group, groups, ref count) < 0 ? null : rights.MayWrite(user, groups.AsSpan(0, count));
		}
		catch (Exception exception) when (exception is EntryPointNotFoundException or DllNotFoundException)
		{
			// A C library without one of them.
			return null;
		}
	}

	private static DeviceRights? RightsOf(string path)
	{
		// The struct is the same on all processors, unlike that of "stat".
		var status = new byte[256];
		if (GetStatus(CurrentFolder, path, 0, OwnerAndMode, status) != 0)
		{
			return null;
		}

		var acl = new byte[4096];
		var length = GetAttribute(path, "system.posix_acl_access", acl, (nuint)acl.Length);
		if (length < 0 && Marshal.GetLastPInvokeError() is not (NoData or NotSupported))
		{
			return null;
		}

		return new()
		{
			Owner = BitConverter.ToUInt32(status, 20), Group = BitConverter.ToUInt32(status, 24), Mode = BitConverter.ToUInt16(status, 28),
			Acl = length > 0 ? acl[..(int)length] : [],
		};
	}

	private const int CurrentFolder = -100;

	/// <summary>STATX_MODE, STATX_UID and STATX_GID.</summary>
	private const uint OwnerAndMode = 0x02 | 0x08 | 0x10;

	private const int NoData = 61;
	private const int NotSupported = 95;

	/// <summary>The first fields of <c>struct passwd</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	private struct UserEntry
	{
		public nint Name;
		public nint Password;
		public uint Id;
		public uint Group;
	}

	[LibraryImport("libc", EntryPoint = "getpwuid")]
	private static unsafe partial UserEntry* GetUser(uint id);

	[LibraryImport("libc", EntryPoint = "getpwnam", StringMarshalling = StringMarshalling.Utf8)]
	private static unsafe partial UserEntry* GetUser(string name);

	[LibraryImport("libc", EntryPoint = "getgrouplist")]
	private static partial int GetGroups(nint user, uint group, [Out] uint[] groups, ref int count);

	[LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
	private static partial int GetStatus(int folder, string path, int flags, uint mask, [Out] byte[] status);

	[LibraryImport("libc", EntryPoint = "getxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
	private static partial nint GetAttribute(string path, string name, [Out] byte[] value, nuint size);
}
