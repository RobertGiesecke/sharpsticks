namespace SharpSticks.OutputAbstractions;

// What the output axes do when the layer changes.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>Moves the output axes that no route drives any more to where the new layer wants them.</summary>
	private void RestAxisOutputs(LayerSelection previous, LayerSelection next)
	{
		var outputs = _LayerTable.AxisOutputs;
		for (var i = 0; i < outputs.Length; i++)
		{
			var state = next.Outputs[i];
			if (state == previous.Outputs[i])
			{
				continue;
			}

			if (_MacroAxes is not null && KeepsMoved(i, state is { Route: < 0, Rest.IsKept: true }))
			{
				continue;
			}

			var position = state.Rest.Position;
			if (state.Route >= 0)
			{
				// Its value follows later in this frame. The devices send every write at once, so a write
				// here would show the game a jump to the center. Without its input there is no value to
				// wait for.
				if (_AxisAvailable[_AxisRoutes[state.Route].SourceSlot.Index])
				{
					continue;
				}

				position = 0.0;
			}
			else if (state.Rest.IsKept)
			{
				continue;
			}

			var route = _AxisRoutes[outputs[i]];
			if (route.OutputDevice.IsReleased)
			{
				// Somebody else has it while this runtime is paused. It gets its value when it is back.
				continue;
			}

			Write(route, position);
		}
	}

	/// <summary>The axes of these devices that no route drives go to where the layer wants them.</summary>
	/// <param name="devices">Which ones.</param>
	/// <param name="isPaused">Leaves out those that have a value for a pause.</param>
	private void RestAxisOutputs(PooledList<TOutputDevice> devices, bool isPaused)
	{
		ForgetSmoothed(devices);
		var outputs = _LayerTable.AxisOutputs;
		for (var i = 0; i < outputs.Length; i++)
		{
			if (isPaused && i < _WhilePaused.Length && _WhilePaused[i] is { IsKept: false })
			{
				continue;
			}

			if (HeldAt(i) is { } held)
			{
				// In a pause, PauseMacroAxes has the value for it, and otherwise the next frame.
				held.IsWritten = false;
				continue;
			}

			var route = _AxisRoutes[outputs[i]];
			if (_ActiveSelection.Outputs[i] is { Route: < 0, Rest.IsKept: false } state && devices.Contains(route.OutputDevice))
			{
				WriteAtOnce(route, state.Rest.Position);
			}
		}
	}
}
