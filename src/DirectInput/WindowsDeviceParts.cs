using System.Collections.Immutable;
using System.Runtime.InteropServices;
using SharpSticks.InputAbstractions;

namespace SharpSticks.DirectInput;

/// <summary>
/// A device can be there as several parts, and the one that takes messages is often not the joystick. This finds them in what Windows has
/// stored about its devices.
/// </summary>
internal static unsafe partial class WindowsDeviceParts
{
	private const uint Success = 0;
	private const uint BufferTooSmall = 0x1A;
	private const uint Present = 0;
	private const int MaxIdLength = 200;

	/// <summary>The paths of all parts with this interface class.</summary>
	/// <param name="path">That of one part.</param>
	/// <param name="interfaceClass">Such as <see cref="ConnectedInputDevices.HidInterface"/>, or one that the driver of the maker has.</param>
	public static ImmutableArray<string> Find(string path, Guid interfaceClass)
	{
		try
		{
			if (Top(path) is not { } top)
			{
				return [];
			}

			var found = ImmutableArray.CreateBuilder<string>();
			AddWithParts(top, interfaceClass, found);
			return found.ToImmutable();
		}
		catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
		{
			return [];
		}
	}

	/// <summary>The paths of all devices that are connected.</summary>
	internal static ImmutableArray<string> All(Guid interfaceClass)
	{
		var found = ImmutableArray.CreateBuilder<string>();
		AddPaths(null, interfaceClass, found);
		return found.ToImmutable();
	}

	/// <summary>The whole device: the last one on the way up that still has its USB numbers. What comes above it is a hub.</summary>
	private static uint? Top(string path)
	{
		var buffer = stackalloc char[MaxIdLength + 1];
		var size = (uint)((MaxIdLength + 1) * sizeof(char));
		if (CM_Get_Device_Interface_Property(path, in _InstanceId, out _, buffer, ref size, 0) != Success || CM_Locate_DevNode(out var node, buffer, 0) != Success)
		{
			return null;
		}

		if (ProductIn(path) is { } product)
		{
			while (CM_Get_Parent(out var above, node, 0) == Success && IdOf(above) is { } id && id.Contains(product, StringComparison.OrdinalIgnoreCase))
			{
				node = above;
			}
		}

		return node;
	}

	private static void AddWithParts(uint node, Guid interfaceClass, ImmutableArray<string>.Builder found)
	{
		if (IdOf(node) is { } id)
		{
			AddPaths(id, interfaceClass, found);
		}

		if (CM_Get_Child(out var part, node, 0) != Success)
		{
			return;
		}

		do
		{
			AddWithParts(part, interfaceClass, found);
		} while (CM_Get_Sibling(out part, part, 0) == Success);
	}

	/// <param name="id">Null for those of all devices.</param>
	private static void AddPaths(string? id, Guid interfaceClass, ImmutableArray<string>.Builder found)
	{
		while (CM_Get_Device_Interface_List_Size(out var length, in interfaceClass, id, Present) == Success && length > 1)
		{
			var buffer = new char[length];
			uint result;
			fixed (char* start = buffer)
			{
				result = CM_Get_Device_Interface_List(in interfaceClass, id, start, length, Present);
			}

			if (result == BufferTooSmall)
			{
				// One more was plugged in between the two questions.
				continue;
			}

			if (result == Success)
			{
				// Each ends with a zero, and the whole list with one more.
				found.AddRange(new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries));
			}

			return;
		}
	}

	private static string? IdOf(uint node)
	{
		var buffer = stackalloc char[MaxIdLength + 1];
		return CM_Get_Device_ID(node, buffer, MaxIdLength + 1, 0) == Success ? new(buffer) : null;
	}

	/// <summary>Such as <c>vid_1234&amp;pid_5678</c>.</summary>
	private static string? ProductIn(string path)
	{
		const int length = 17;
		return path.IndexOf("vid_", StringComparison.OrdinalIgnoreCase) is >= 0 and var start && start + length <= path.Length ? path.Substring(start, length) : null;
	}

	/// <summary>DEVPKEY_Device_InstanceId.</summary>
	private static readonly PropertyKey _InstanceId = new() { Group = new("78c34fc8-104a-4aca-9ea4-524d52996e57"), Id = 256 };

	private struct PropertyKey
	{
		public Guid Group;
		public uint Id;
	}

	[LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_PropertyW", StringMarshalling = StringMarshalling.Utf16)]
	private static partial uint CM_Get_Device_Interface_Property(string path, in PropertyKey key, out uint type, char* buffer, ref uint size, uint flags);

	[LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW")]
	private static partial uint CM_Locate_DevNode(out uint node, char* id, uint flags);

	[LibraryImport("cfgmgr32.dll")]
	private static partial uint CM_Get_Parent(out uint parent, uint node, uint flags);

	[LibraryImport("cfgmgr32.dll")]
	private static partial uint CM_Get_Child(out uint child, uint node, uint flags);

	[LibraryImport("cfgmgr32.dll")]
	private static partial uint CM_Get_Sibling(out uint sibling, uint node, uint flags);

	[LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_IDW")]
	private static partial uint CM_Get_Device_ID(uint node, char* buffer, uint length, uint flags);

	[LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW", StringMarshalling = StringMarshalling.Utf16)]
	private static partial uint CM_Get_Device_Interface_List_Size(out uint length, in Guid interfaceClass, string? id, uint flags);

	[LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW", StringMarshalling = StringMarshalling.Utf16)]
	private static partial uint CM_Get_Device_Interface_List(in Guid interfaceClass, string? id, char* buffer, uint length, uint flags);
}
