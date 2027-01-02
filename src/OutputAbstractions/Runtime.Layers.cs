namespace SharpSticks.OutputAbstractions;

// Which layer is chosen, apart from those that are only held, and which one was before.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>The layer that was chosen before the one that is now. -1 if there was none.</summary>
	private int _LayerBefore = -1;

	internal ILastLayer? LastLayer { get; init; }

	private void ChooseLayer(int layerId, LayerChangeCause cause)
	{
		if (layerId != _CycledLayerId)
		{
			_LayerBefore = _CycledLayerId;
		}

		_CycledLayerId = layerId;
		_CycledLayerCause = cause;
	}

	private void BackToPreviousLayer(LayerChangeCause cause)
	{
		if (_LayerBefore >= 0)
		{
			ChooseLayer(_LayerBefore, cause);
		}
	}

	private void KeepLastLayer()
	{
		// One that only shows what another one would do has chosen nothing, and neither has one that never got to its first frame.
		if (LastLayer is { } last && _HasActivatedInitialLayer && !_KeepsLayer)
		{
			last.Write(((ITraceableRuntime)this).LayerNames[_CycledLayerId]);
		}
	}
}