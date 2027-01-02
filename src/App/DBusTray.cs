using Tmds.DBus.Protocol;

namespace SharpSticks.App;

/// <summary>
/// The tray icon on a Linux desktop: a StatusNotifierItem on the session bus, with its menu as com.canonical.dbusmenu. KDE, Cinnamon, and
/// most others show those. GNOME needs an extension for it. Where nothing shows it, it waits for something that does.
/// </summary>
/// <remarks>The desktop draws the icon and the menu. It asks for what is in them, and says which line was chosen.</remarks>
internal sealed class DBusTray : IDisposable
{
	internal const string WatcherName = "org.kde.StatusNotifierWatcher";
	internal const string WatcherPath = "/StatusNotifierWatcher";
	internal const string NotificationsName = "org.freedesktop.Notifications";
	internal const string NotificationsPath = "/org/freedesktop/Notifications";

	/// <summary>The bus is on this PC. If it doesn't answer, the app starts without an icon.</summary>
	private static readonly TimeSpan _Patience = TimeSpan.FromSeconds(5);

	private readonly DBusConnection _Connection;
	private readonly DBusTrayMenu _Lines;
	private readonly DBusTrayItem _Item;
	private readonly TrayMenu _Menu;
	private readonly CancellationTokenSource _Ended = new();
	private int _IsRefreshing;
	private string _Tip;

	/// <summary>Whether a notification may make a sound.</summary>
	public Func<bool> PlaysSound { get; init; } = static () => true;

	/// <summary>A tray has taken the icon. Whether it can be seen is up to the tray.</summary>
	public bool IsShown { get; private set; }

	private DBusTray(DBusConnection connection, TrayMenu menu, ImmutableArray<IconImage> icon)
	{
		_Connection = connection;
		_Menu = menu;
		_Tip = menu.Tip;
		_Lines = new(connection, menu, message => _ = NotifyAsync("SharpSticks", message));
		_Item = new(icon, () => _Menu.Tip, () => _Lines.Run(TrayCommand.OpenEditor));
	}

	/// <param name="address">The session bus. Null if there is none, as in a session without a desktop.</param>
	/// <param name="menu">What is in the menu.</param>
	/// <param name="playsSound">See <see cref="PlaysSound"/>.</param>
	/// <returns>Null if there is no bus.</returns>
	public static async Task<DBusTray?> ConnectAsync(string? address, TrayMenu menu, Func<bool> playsSound)
	{
		if (address is not { Length: > 0 })
		{
			return null;
		}

		DBusConnection? connection = null;
		try
		{
			connection = new(address);
			await connection.ConnectAsync().AsTask().WaitAsync(_Patience).ConfigureAwait(false);
			var tray = new DBusTray(connection, menu, IconImages.OfThisProgram(largest: 64)) { PlaysSound = playsSound };
			connection.AddMethodHandlers([tray._Item, tray._Lines]);
			_ = tray.StayAsync();
			return tray;
		}
		// An icon is nothing that the profiles need.
		catch (Exception exception) when (exception is DBusExceptionBase or TimeoutException or IOException or ArgumentException or NotSupportedException or System.Net.Sockets.SocketException)
		{
			connection?.Dispose();
			return null;
		}
	}

	/// <summary>Gives the icon to each tray that comes: the desktop can start after the app, and its panel can be started again.</summary>
	private async Task StayAsync()
	{
		try
		{
			// The specification wants a name like this one.
			var name = $"org.kde.StatusNotifierItem-{Environment.ProcessId}-1";
			if (!await _Connection.TryRequestNameAsync(name).ConfigureAwait(false))
			{
				name = _Connection.UniqueName!;
			}

			using var watcher = await _Connection.WatchNameOwnerAsync(WatcherName).ConfigureAwait(false);
			while (true)
			{
				var owner = await watcher.WaitForOwnerAsync(_Ended.Token).ConfigureAwait(false);
				try
				{
					await _Connection.CallMethodAsync(Register(name)).ConfigureAwait(false);
					IsShown = true;
				}
				catch (DBusErrorReplyException)
				{
					// This one doesn't take it. Perhaps the next one does.
				}

				var isGone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
				await using (watcher.GetOwnerChangedCancellationToken(owner).Register(isGone.SetResult))
				{
					await isGone.Task.WaitAsync(_Ended.Token).ConfigureAwait(false);
				}

				IsShown = false;
			}
		}
		catch (Exception exception) when (exception is OperationCanceledException or DBusExceptionBase or ObjectDisposedException)
		{
			// The app or the session ends.
			IsShown = false;
		}
	}

	private MessageBuffer Register(string name)
	{
		using var writer = _Connection.GetMessageWriter();
		writer.WriteMethodCallHeader(WatcherName, WatcherPath, WatcherName, "RegisterStatusNotifierItem", "s", MessageFlags.None);
		writer.WriteString(name);
		return writer.CreateMessage();
	}

	/// <summary>Something in the menu or the tip may be different now. Returns at once, and can be called as often as something changes.</summary>
	public void Refresh()
	{
		if (Interlocked.Exchange(ref _IsRefreshing, 1) == 0)
		{
			_ = Task.Run(() =>
			{
				// From here on, a change needs another look.
				Volatile.Write(ref _IsRefreshing, 0);
				_Lines.Update();
				var tip = _Menu.Tip;
				if (Interlocked.Exchange(ref _Tip, tip) != tip)
				{
					using var writer = _Connection.GetMessageWriter();
					writer.WriteSignalHeader(null, _Item.Path, DBusTrayItem.Interface, "NewToolTip", null);
					_Connection.TrySendMessage(writer.CreateMessage());
				}
			});
		}
	}

	/// <summary>Something the user has to know while no window of the app may be open.</summary>
	/// <returns>False if nothing on this desktop shows it.</returns>
	public async Task<bool> NotifyAsync(string title, string text)
	{
		try
		{
			var abilities = await _Connection.CallMethodAsync(Ask(), static (message, _) => message.GetBodyReader().ReadArrayOfString()).ConfigureAwait(false);
			await _Connection.CallMethodAsync(Show(abilities.Contains("body-markup") ? System.Security.SecurityElement.Escape(text) : text)).ConfigureAwait(false);
			return true;
		}
		catch (Exception exception) when (exception is DBusExceptionBase or ObjectDisposedException)
		{
			return false;
		}

		MessageBuffer Ask()
		{
			using var writer = _Connection.GetMessageWriter();
			writer.WriteMethodCallHeader(NotificationsName, NotificationsPath, NotificationsName, "GetCapabilities", null, MessageFlags.None);
			return writer.CreateMessage();
		}

		MessageBuffer Show(string body)
		{
			using var writer = _Connection.GetMessageWriter();
			writer.WriteMethodCallHeader(NotificationsName, NotificationsPath, NotificationsName, "Notify", "susssasa{sv}i", MessageFlags.None);
			writer.WriteString("SharpSticks");
			// It replaces no other one.
			writer.WriteUInt32(0);
			// The name of an icon. Ours is in the hints, as pixels.
			writer.WriteString(string.Empty);
			writer.WriteString(title);
			writer.WriteString(body);
			writer.WriteArray(Array.Empty<string>());
			writer.WriteDictionary(Hints());
			// The desktop decides how long it stays.
			writer.WriteInt32(-1);
			return writer.CreateMessage();
		}
	}

	private KeyValuePair<string, VariantValue>[] Hints()
	{
		// As the specification numbers it: normal.
		const byte urgency = 1;
		KeyValuePair<string, VariantValue>[] hints = [new("urgency", urgency), new("suppress-sound", !PlaysSound())];
		return _Item.Largest is { Rgba: { } pixels, Size: var size }
			? [..hints, new("image-data", Struct.Create(size, size, size * 4, true, 8, 4, new Array<byte>(pixels)).AsVariantValue())]
			: hints;
	}

	public void Dispose()
	{
		_Ended.Cancel();
		// The tray sees that the connection is gone, and takes the icon away.
		_Connection.Dispose();
		_Ended.Dispose();
	}
}
