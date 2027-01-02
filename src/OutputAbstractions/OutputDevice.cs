using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

public abstract class OutputDevice : IDisposable, IOutputDevice
{
	protected OutputDevice(uint deviceId)
	{
		DeviceId = deviceId;
	}

	/// <summary>
	/// Creates an <see cref="IOutputDevice"/> using the specified <c>DeviceId</c>. This method returns an instance of a lightweight
	/// <see cref="OutputDeviceWithId"/> that is not a fully-functional <see cref="OutputDevice"/>.
	/// </summary>
	/// <param name="deviceId">The device identifier for which an <see cref="OutputDeviceWithId"/> instance is created.</param>
	/// <returns>An instance of <see cref="OutputDeviceWithId"/> with the specified <c>DeviceId</c>.</returns>
	public static OutputDeviceWithId WithId(uint deviceId)
	{
		return new() { DeviceId = deviceId };
	}

	protected bool Frozen { get; private set; }
	protected bool Disposed { get; private set; }
	public uint DeviceId { get; }

	/// <summary>
	/// <c>DeviceId</c> of the input-side device this output also surfaces as, when one
	/// exists on this platform (vJoy device → DirectInput entry on Windows; uinput
	/// device → evdev event node on Linux). <c>null</c> when the output has no input
	/// counterpart or the backend couldn't determine the mapping. Set once at construction
	/// by the concrete output device, from the mapping its factory resolves at
	/// <see cref="IOutputDeviceFactory.EnumerateConnectedOutputDevices"/> time.
	/// </summary>
	public int? InputDeviceId { get; protected init; }

	public void Freeze()
	{
		Frozen = true;
	}

	public abstract void SetAxisValue(Axis axis, double normalizedValue);
	public abstract void SetButtonState(int buttonNumber, bool pressed);

	/// <summary>Pushes a hat, or lets it go.</summary>
	/// <param name="hatNumber">From 1.</param>
	/// <param name="direction">Null for at rest.</param>
	/// <exception cref="NotSupportedException">This kind of output has no hats.</exception>
	public virtual void SetHatState(int hatNumber, HatDirection? direction) =>
		throw new NotSupportedException($"Output device {DeviceId} can't have hats.");

	/// <summary>Given up with <see cref="Release"/>, for somebody else. Nothing can be written until <see cref="Reclaim"/>.</summary>
	public bool IsReleased { get; private set; }

	/// <summary>
	/// Gives the device up without closing it here, so that another process can take it, where the platform has
	/// such a thing (a vJoy slot has one owner at a time).
	/// </summary>
	public void Release()
	{
		if (Disposed || IsReleased)
		{
			return;
		}

		OnRelease();
		IsReleased = true;
	}

	/// <summary>Takes the device back after <see cref="Release"/>, as it is: nothing on it is reset.</summary>
	/// <exception cref="InvalidOperationException">Somebody else has it.</exception>
	public void Reclaim()
	{
		ThrowIfDisposed();
		if (!IsReleased)
		{
			return;
		}

		OnReclaim();
		IsReleased = false;
	}

	/// <summary>
	/// Somebody else had the device, and may have left anything there: writes everything that wasn't written since it was opened or
	/// taken back with <see cref="Reclaim"/>. That is what was written last before <see cref="Release"/>, and for whatever was never
	/// written here, a released button, a hat at rest or a centered axis. A kind of device that nobody else can have does nothing.
	/// </summary>
	public virtual void RestoreValues()
	{
	}

	/// <summary>
	/// Lets every button and hat go that is pressed, because nobody follows who would do it. Axes stay where they are. Does nothing on a
	/// device that was given up, and for a kind of device that is gone when it is closed.
	/// </summary>
	public virtual void ReleaseButtons()
	{
	}

	protected virtual void OnRelease()
	{
	}

	protected virtual void OnReclaim()
	{
	}

	public void Dispose()
	{
		if (Disposed)
		{
			return;
		}

		OnDispose();
		Disposed = true;
	}

	protected abstract void OnDispose();

	protected void ThrowIfDisposed()
	{
		ObjectDisposedException.ThrowIf(Disposed, this);
	}

	protected void ThrowIfFrozen([CallerMemberName] string? memberName = null)
	{
		if (!Frozen)
		{
			return;
		}

		throw new InvalidOperationException($"Cannot modify {memberName} of vJoy device after it has been frozen.");
	}
}