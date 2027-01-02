namespace SharpSticks.LinuxOutput;

/// <summary>What <see cref="LinuxOutputDevice"/> does with its open uinput device, so that tests can see it without the kernel.</summary>
internal interface IUinputDevice
{
	/// <summary>All of them at once.</summary>
	void Write(ReadOnlySpan<LinuxInputEvent> events);

	/// <summary>The device goes away for everybody, with all that is pressed on it.</summary>
	void Destroy();
}

internal sealed class UinputDevice(int fd) : IUinputDevice
{
	public void Write(ReadOnlySpan<LinuxInputEvent> events)
	{
		var bytes = MemoryMarshal.AsBytes(events);
		var written = LinuxLibc.Write(fd, ref MemoryMarshal.GetReference(bytes), (nuint)bytes.Length);
		if (written != bytes.Length)
		{
			throw new InvalidOperationException(
				$"uinput write returned {written}, expected {bytes.Length}, errno {LinuxLibc.LastError}.");
		}
	}

	public void Destroy()
	{
		LinuxLibc.IoctlNoArg(fd, LinuxUinput.UiDevDestroy);
		LinuxLibc.Close(fd);
	}
}
