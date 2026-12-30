using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Sends a page live values that a test makes up, as the process of a profile does.</summary>
internal static class LiveSender
{
	/// <summary>What the values are about, and then all of them.</summary>
	/// <param name="send">Gets the messages.</param>
	/// <param name="layout">With the routes. The first mode is on.</param>
	/// <param name="routes">For each route its values and, for a macro, what it holds down.</param>
	public static void SendRoutes(this TelemetrySink send, LiveLayout layout, params (RouteSample Sample, LiveHeldControl[] Held)[] routes)
	{
		var writer = new LiveMessageWriter();
		writer.WriteLayout(layout);
		send(writer.Written);
		writer.BeginRoutes(layout, true, 1.0, 0);
		for (var place = 0; place < routes.Length; place++)
		{
			writer.AddRoute(place, routes[place].Sample);
			if (layout.Routes[place].IsMacro)
			{
				writer.BeginHeld();
				foreach (var held in routes[place].Held)
				{
					writer.AddHeld(held);
				}
			}
		}

		send(writer.Written);
	}

	/// <inheritdoc cref="SendRoutes"/>
	/// <param name="send">Gets the messages.</param>
	/// <param name="layout">With the controls.</param>
	/// <param name="isFull">Whether these are the first values.</param>
	/// <param name="valueOf">The value of each control.</param>
	/// <param name="isAvailable">Whether the devices can be read.</param>
	public static void SendControls(this TelemetrySink send, LiveLayout layout, bool isFull, Func<LiveEntry, ControlSample> valueOf, bool isAvailable = true)
	{
		var writer = new LiveMessageWriter();
		writer.WriteLayout(layout);
		send(writer.Written);
		writer.BeginControls(layout, isFull, 1.0);
		if (isAvailable)
		{
			for (var group = 0; group < layout.GroupCount; group++)
			{
				writer.AddGroup(group);
			}

			for (var place = 0; place < layout.Entries.Length; place++)
			{
				writer.AddControl(layout, place, valueOf(layout.Entries[place]));
			}
		}

		send(writer.Written);
	}
}
