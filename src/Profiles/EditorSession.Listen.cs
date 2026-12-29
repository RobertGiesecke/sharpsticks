using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>
/// Finds the controls that somebody presses or moves, on every connected device, whether a profile knows it
/// or not, but not on one that it ignores. What it sends are whole protocol messages (<see cref="ListenMessages"/>), so the host passes them
/// on without reading them.
/// </summary>
public interface IInputListener
{
	/// <summary>
	/// Listens for <paramref name="receiver"/>, in place of what it listened to before. The first message is
	/// <c>listen.listening</c>, when the devices are open; then one <c>listen.candidate</c> for each control that
	/// reacts and for each change of it; <c>listen.ended</c> only if the devices can't be read anymore.
	/// </summary>
	/// <param name="receiver">Who listens.</param>
	/// <param name="accept">The kinds of controls that are wanted.</param>
	/// <param name="send">Called on any thread. It must not block.</param>
	/// <param name="ignored">Devices that aren't opened, also when they are plugged in later. Null for none.</param>
	void Start(object receiver, ImmutableArray<RuntimeControlKind> accept, Action<string> send, IgnoredHardware? ignored = null);

	/// <summary>Forgets what was found and begins a new round, which <c>listen.listening</c> announces.</summary>
	/// <returns>False if the receiver doesn't listen.</returns>
	bool Restart(object receiver);

	/// <returns>False if the receiver doesn't listen.</returns>
	bool Stop(object receiver);
}

// Listening: listen.start, listen.restart, listen.stop (library design, section 7 and "Listen rules").
public sealed partial class EditorSession
{
	private bool _HasListened;

	private string? Listen(string type, JsonElement root, long? id)
	{
		if (type is not ("listen.start" or "listen.restart" or "listen.stop"))
		{
			return null;
		}

		if (Services.Listener is not { } listener || Push is not { } push)
		{
			return Error(id, "listen.unavailable", "This copy of SharpSticks doesn’t look at the devices, so it can’t listen.");
		}

		switch (type)
		{
			case "listen.start":
				var accept = ListenMessages.Usual;
				if (root.TryGetProperty("accept", out var list))
				{
					if (list.ValueKind != JsonValueKind.Array || list.EnumerateArray().Any(static name => name.ValueKind != JsonValueKind.String)
					    || ListenMessages.Kinds(list.EnumerateArray().Select(static name => name.GetString())) is not { } kinds)
					{
						return Error(id, "request.invalid", "listen.start accepts button, hat, axis, key, mouseButton and mouseAxis, as a list.");
					}

					accept = kinds;
				}

				if (!_HasListened)
				{
					_HasListened = true;
					// There is no timeout: it listens until the page says stop, or is gone.
					OnClose(() => listener.Stop(this));
				}

				listener.Start(this, accept, push, IgnoredBy(Text(root, "profile") ?? Shown?.ProfileId));
				return Reply(id, static _ => { });
			case "listen.restart":
				return listener.Restart(this) ? Reply(id, static _ => { }) : Error(id, "listen.stopped", "Nothing is listening.");
			default:
				if (listener.Stop(this))
				{
					push(ListenMessages.Ended(ListenMessages.Stopped));
				}

				return Reply(id, static _ => { });
		}
	}

	private IgnoredHardware? IgnoredBy(string? profileId) =>
		profileId is not null && Edited(profileId) is { } profile ? IgnoredHardware.Of(profile, DeviceMatching.CurrentPlatform) : null;

	/// <summary>The branch that this page shows, with its edits. Null if it can't be read.</summary>
	private LoadedProfile? Edited(string profileId)
	{
		try
		{
			lock (Sessions.Gate)
			{
				return LoadedProfile.FromDocument(Current(profileId, BranchShown(profileId)).Document, store.ReadDeviceFile);
			}
		}
		catch (Exception exception) when (exception is ProfileException or IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}
}
