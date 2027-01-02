namespace SharpSticks.OutputAbstractions;

// The hats of output devices. A runtime without one pays one check in each frame.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>Every hat that a route or a macro pushes. Null without any.</summary>
	private OutputHat[]? _Hats;

	IButtonStateSink IButtonSinkContext.CreateOutputHatSink(OutputHatBinding binding)
	{
		var hat = FindHat(binding.OutputDeviceId, binding.HatNumber);
		if (hat is null)
		{
			hat = new(_OutputDevicesById[binding.OutputDeviceId], binding.HatNumber);
			_Hats = [.._Hats ?? [], hat];
		}

		return new OutputHatSink(hat, binding.Direction);
	}

	private OutputHat? FindHat(uint deviceId, int number)
	{
		foreach (var hat in _Hats ?? [])
		{
			if (hat.Device.DeviceId == deviceId && hat.Number == number)
			{
				return hat;
			}
		}

		return null;
	}

	private static void WriteHats(OutputHat[] hats)
	{
		foreach (var hat in hats)
		{
			hat.Write();
		}
	}

	/// <summary>Outside of a frame: what the sinks were told just now.</summary>
	private void WriteHats()
	{
		if (_Hats is { } hats)
		{
			WriteHats(hats);
		}
	}

	/// <summary>Somebody else had the devices. Whatever is held is said again by the next frame.</summary>
	private void ClearHats()
	{
		foreach (var hat in _Hats ?? [])
		{
			hat.Clear();
		}
	}

	/// <summary>Puts the hats at rest that the old runtime pushed and that this one doesn't have. Its own ones are written by its first frame.</summary>
	private void LetGoOfHatsOf(Runtime<TInputDevice, TOutputDevice> old)
	{
		foreach (var hat in old._Hats ?? [])
		{
			if (FindHat(hat.Device.DeviceId, hat.Number) is null)
			{
				hat.Clear();
				hat.Write();
			}
		}
	}

	private ImmutableArray<HeldOutputHat> HeldHats =>
	[
		..from hat in _Hats ?? []
		where hat.Direction is not null
		select new HeldOutputHat(hat.Device.DeviceId, hat.Number),
	];

	/// <summary>Puts the hats at rest that a runtime of another process pushed.</summary>
	/// <param name="held">Which ones. Those that this one has too are written by its first frame, or by its pause.</param>
	private void LetGoOfHats(ImmutableArray<HeldOutputHat> held)
	{
		foreach (var hat in held.IsDefault ? [] : held)
		{
			if (_OutputDevicesById.TryGetValue(hat.Device, out var device) && FindHat(hat.Device, hat.Hat) is null)
			{
				device.SetHatState(hat.Hat, null);
			}
		}
	}
}
