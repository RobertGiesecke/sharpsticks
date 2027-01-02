using System.Runtime.InteropServices;

namespace SharpSticks.InputSynthesis.Windows.Calls;

/// <summary>A COM object that is called by the numbers of its methods, so that it needs no reflection and no generated wrapper.</summary>
/// <param name="pointer">Belongs to this from here on.</param>
internal readonly unsafe struct ComObject(nint pointer) : IDisposable
{
	private const uint InProcess = 1;
	private const uint Multithreaded = 0;

	public nint Pointer => pointer;

	/// <summary>The address of a method. The first three are those of IUnknown.</summary>
	public void* this[int method] => (*(void***)pointer)[method];

	[DllImport("ole32.dll", ExactSpelling = true)]
	private static extern int CoCreateInstance(in Guid type, nint outer, uint context, in Guid contract, out nint made);

	[DllImport("ole32.dll", ExactSpelling = true)]
	private static extern int CoInitializeEx(nint reserved, uint kind);

	[DllImport("ole32.dll", ExactSpelling = true)]
	private static extern void CoUninitialize();

	/// <returns>Null if this PC doesn't have it.</returns>
	public static ComObject? Create(in Guid type, in Guid contract) =>
		CoCreateInstance(type, 0, InProcess, contract, out var made) >= 0 && made != 0 ? new ComObject(made) : null;

	/// <summary>COM for the thread that calls it, until it is disposed there.</summary>
	public static ThreadUse Use() => new(CoInitializeEx(0, Multithreaded) >= 0);

	public readonly struct ThreadUse(bool isMine) : IDisposable
	{
		public void Dispose()
		{
			if (isMine)
			{
				CoUninitialize();
			}
		}
	}

	public void Dispose()
	{
		if (pointer != 0)
		{
			((delegate* unmanaged[Stdcall]<nint, uint>)this[2])(pointer);
		}
	}
}