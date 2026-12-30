namespace SharpSticks.DirectInput;

/// <summary>
/// Says why a device can't be read. A dead one fails in every frame, so the text is only made when the reason changes.
/// </summary>
/// <param name="device">What the text calls it.</param>
internal sealed class ReadFailureText(string device)
{
	private string? _Call;
	private int _Result;
	private string? _Text;

	/// <param name="call">What failed.</param>
	/// <param name="result">Its HRESULT.</param>
	public string Of(string call, int result)
	{
		if (_Text is null || result != _Result || call != _Call)
		{
			(_Call, _Result) = (call, result);
			_Text = $"DirectInput {call} failed for {device} with HRESULT 0x{result:X8}.";
		}

		return _Text;
	}
}
