namespace SharpSticks.App;

/// <summary>
/// <c>sharpsticks listen &lt;kinds&gt;</c>: opens every connected device for itself, and prints a line for each
/// control that somebody presses or moves, until its input ends (library design, "Listen rules"). A process of
/// its own, as <c>sharpsticks devices</c> is: the devices of a running profile belong to that profile, and
/// two readers of one handle would take each other's wake-ups. A device that is plugged in while it listens is
/// listened to as well, and one that is pulled out drops out (<see cref="ListenPlugs{T}"/>).
/// </summary>
internal static class ListenCommand
{
	public const string Verb = ListenProcess.Verb;

	/// <param name="accept">The names that <c>listen.start</c> accepts, with commas between them.</param>
	/// <param name="without">The devices that aren't opened, see <see cref="IgnoredHardware"/>. Null for none.</param>
	public static int Run(string accept, string? without = null)
	{
		// Only the messages may reach stdout. The library writes some of its own to the console.
		var output = Console.Out;
		Console.SetOut(Console.Error);
		var opened = new List<IDisposable>();
		try
		{
			var kinds = ListenMessages.Kinds(accept.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			            ?? throw new ArgumentException($"'{accept}' has a kind of control that is unknown.");
			var system = DeviceMatching.CurrentPlatform ?? throw new PlatformNotSupportedException("Devices can be read on Windows and Linux only.");
			var factory = PlatformDefaultInputDevice.Factory;
			var plugs = new ListenPlugs<PlatformDefaultInputDevice>(factory) { Ignored = without is null ? null : IgnoredHardware.Parse(without) };
			opened.Add(plugs);
			var devices = plugs.Open();
			var mouse = kinds.Contains(RuntimeControlKind.MouseButton) || kinds.Contains(RuntimeControlKind.MouseAxis) ? factory.HostInput?.OpenMouse() : null;
			var keyboard = kinds.Contains(RuntimeControlKind.Key) ? factory.HostInput?.OpenKeyboard() : null;
			opened.AddRange(new IDisposable?[] { mouse, keyboard }.OfType<IDisposable>());
			var pump = new ListenPump(line =>
			{
				output.WriteLine(line);
				output.Flush();
			});
			pump.Follow(Console.In);
			var loop = new ListenLoop(system, [..devices], mouse, keyboard, kinds);
			loop.Plugs = now => plugs.Update(loop, now);
			pump.Run(loop);
			return 0;
		}
		// Everything ends up here on purpose: the message is all that the parent gets to see.
		catch (Exception exception)
		{
			Console.Error.WriteLine(exception.Message);
			return 1;
		}
		finally
		{
			foreach (var device in opened)
			{
				device.Dispose();
			}
		}
	}
}
