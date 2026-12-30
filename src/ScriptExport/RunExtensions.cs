namespace SharpSticks.Console;

public static class ConsoleExtensions
{
	extension<TInputDevice, TOutputDevice>(IOutputRuntimeContext<TInputDevice, TOutputDevice> runtime)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice
	{
		/// <exception cref="NotSupportedException">Always: this library runs nothing.</exception>
		public void RunAsConsole(
			DebugLogger? debugLogger = null,
			IReadOnlyCollection<IRuntimeEventInstance>? runtimeEventInstances = null) => throw FactoryExtensions.RunsNothing();
	}
}