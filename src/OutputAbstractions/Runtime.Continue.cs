namespace SharpSticks.OutputAbstractions;

// A runtime that takes the place of another one, such as the next state of a profile that is edited while it is watched.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	void ITraceableRuntime.ContinueFrom(ITraceableRuntime previous)
	{
		var old = (Runtime<TInputDevice, TOutputDevice>)previous;
		if (_HasActivatedInitialLayer || !old._HasActivatedInitialLayer)
		{
			return;
		}

		// The layers were entered long ago, so their hooks don't run again. One of them could choose another layer.
		_HasActivatedInitialLayer = true;
		_CycledLayerId = Find(old._CycledLayerId) ?? 0;
		_CycledLayerCause = old._CycledLayerCause;
		var active = Find(old._ActiveLayerId) ?? _CycledLayerId;
		if (active != _ActiveLayerId)
		{
			SwitchTo(active);
		}

		ContinueStates(old);
		IgnoreHeldButtons();

		if (old._Macros is { } oldMacros)
		{
			_Macros?.TakeTriggers(oldMacros);
		}

		int? Find(int oldLayerId)
		{
			var name = old._LayerTable.LayerIds.First(layer => layer.Value == oldLayerId).Key;
			return _LayerTable.LayerIds.TryGetValue(name, out var layerId) ? layerId : null;
		}
	}
}
