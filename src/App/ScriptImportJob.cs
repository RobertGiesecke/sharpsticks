using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace SharpSticks.App;

/// <summary>
/// A Windows job object. Killing a process tree misses children whose parent has already ended; a job
/// doesn't, and Windows closes it if this program crashes.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class ScriptJob : IScriptJob
{
	private const int ExtendedLimitInformation = 9;
	private const uint KillOnJobClose = 0x2000;

	private readonly SafeFileHandle _Handle;

	private ScriptJob(SafeFileHandle handle) => _Handle = handle;

	/// <summary>Null on other systems, or if Windows refuses. Killing the process tree has to do then.</summary>
	public static IScriptJob? Create()
	{
		if (!OperatingSystem.IsWindows())
		{
			return null;
		}

		var handle = CreateJobObjectW(null, null);
		var limits = new ExtendedLimits { Basic = { LimitFlags = KillOnJobClose } };
		if (!handle.IsInvalid && SetInformationJobObject(handle, ExtendedLimitInformation, &limits, (uint)sizeof(ExtendedLimits)))
		{
			return new ScriptJob(handle);
		}

		handle.Dispose();
		return null;
	}

	public void Add(Process process)
	{
		try
		{
			AssignProcessToJobObject(_Handle, process.SafeHandle);
		}
		catch (InvalidOperationException)
		{
			// It has ended already.
		}
	}

	public void Dispose() => _Handle.Dispose();

	[StructLayout(LayoutKind.Sequential)]
	private struct BasicLimits
	{
		public long PerProcessUserTimeLimit;
		public long PerJobUserTimeLimit;
		public uint LimitFlags;
		public nuint MinimumWorkingSetSize;
		public nuint MaximumWorkingSetSize;
		public uint ActiveProcessLimit;
		public nuint Affinity;
		public uint PriorityClass;
		public uint SchedulingClass;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ExtendedLimits
	{
		public BasicLimits Basic;
		public fixed ulong IoCounters[6];
		public nuint ProcessMemoryLimit;
		public nuint JobMemoryLimit;
		public nuint PeakProcessMemoryUsed;
		public nuint PeakJobMemoryUsed;
	}

	[LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
	private static partial SafeFileHandle CreateJobObjectW(void* attributes, string? name);

	[LibraryImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool SetInformationJobObject(SafeFileHandle job, int kind, void* information, uint length);

	[LibraryImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
