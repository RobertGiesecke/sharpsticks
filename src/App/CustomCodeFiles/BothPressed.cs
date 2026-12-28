namespace Globals.Extensions;

/// <summary>A button that is pressed while two others are held together.</summary>
[DeriveConfig("globals.bothPressed")]
public sealed record BothPressed : IComputedButtonSource
{
	public required IButtonSource First { get; init; }
	public required IButtonSource Second { get; init; }

	public void FillDevices(ICollection<int> deviceIds)
	{
		First.FillDevices(deviceIds);
		Second.FillDevices(deviceIds);
	}

	public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		new Runtime(context.RegisterButtonSource(First), context.RegisterButtonSource(Second));

	private sealed class Runtime(ButtonSourceSlot first, ButtonSourceSlot second) : IRuntimeButtonSource
	{
		public bool IsPressed(InputFrame frame) => frame.IsButtonPressed(first) && frame.IsButtonPressed(second);
	}
}
