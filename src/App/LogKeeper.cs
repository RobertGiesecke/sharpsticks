using System.Text;
using System.Text.Json;

namespace SharpSticks.App;

/// <summary>Writes into <see cref="AppLog"/> what the app and its profiles say: nobody else has to know that there is one.</summary>
/// <param name="log">Gets it.</param>
internal sealed class LogKeeper(AppLog log) : IDisposable
{
	private readonly List<Action> _Ends = [];

	/// <summary>Everything that goes to the error output also goes to the log, line by line.</summary>
	public LogKeeper WithErrorOutput()
	{
		var before = Console.Error;
		Console.SetError(new Copy(before, text => log.Add(null, text)));
		_Ends.Add(() => Console.SetError(before));
		return this;
	}

	/// <summary>Which profile runs, and what goes wrong with one.</summary>
	public LogKeeper With(IProfileRuns runs)
	{
		var gate = new Lock();
		var known = new Dictionary<string, (string Name, bool IsPaused)>();
		runs.Changed += Look;
		runs.Failed += Say;
		runs.ApplyFailed += Say;
		runs.StateLost += Say;
		_Ends.Add(() =>
		{
			runs.Changed -= Look;
			runs.Failed -= Say;
			runs.ApplyFailed -= Say;
			runs.StateLost -= Say;
		});
		return this;

		void Say(ProfileEntry entry, string text) => log.Add(entry.Name, text);

		void Look()
		{
			var now = new Dictionary<string, (string Name, bool IsPaused)>(StringComparer.OrdinalIgnoreCase);
			var said = new List<(string Name, string Text)>();
			lock (gate)
			{
				foreach (var paused in runs.Paused)
				{
					now[paused.Path] = (paused.Name, true);
				}

				if (runs.Running is { } running)
				{
					now[running.Path] = (running.Name, runs.Steering.IsPaused || runs.IsPausedByButton);
				}

				said.AddRange(known.Where(before => !now.ContainsKey(before.Key)).Select(static before => (before.Value.Name, "Stopped.")));
				foreach (var (path, (name, isPaused)) in now)
				{
					var wasThere = known.TryGetValue(path, out var before);
					if (!wasThere || before.IsPaused != isPaused)
					{
						said.Add((name, isPaused ? "Paused." : wasThere ? "Goes on." : "Started."));
					}
				}

				known = now;
			}

			foreach (var (name, text) in said)
			{
				log.Add(name, text);
			}
		}
	}

	/// <summary>What a profile's own process says: its error output, and its devices.</summary>
	public LogKeeper With(ProfileSupervisor supervisor)
	{
		supervisor.Wrote += Say;
		supervisor.Reported += SayOfDevice;
		_Ends.Add(() =>
		{
			supervisor.Wrote -= Say;
			supervisor.Reported -= SayOfDevice;
		});
		return With((IProfileRuns)supervisor);

		void Say(ProfileEntry entry, string line) => log.Add(entry.Name, line);

		void SayOfDevice(string profileId, string message)
		{
			if (TextOf(message) is { } text)
			{
				log.Add(supervisor.Running is { Id: { } id } running && ProfileIds.Comparer.Equals(id, profileId) ? running.Name : null, text);
			}
		}
	}

	/// <param name="message">What a profile says of its devices, for the editor, see <see cref="RunnerMessage.DeviceEvent"/>.</param>
	/// <returns>Null for what is said in another way too.</returns>
	internal static string? TextOf(string message)
	{
		using var document = JsonDocument.Parse(message);
		var root = document.RootElement;
		var name = root.TryGetProperty("alias", out var alias) ? $"The device “{alias.GetString()}”" : "A device";
		return root.GetProperty("type").GetString() switch
		{
			RunnerMessage.DeviceDisconnected => $"{name} is not connected anymore.",
			RunnerMessage.DeviceReconnected => $"{name} is connected again.",
			RunnerMessage.DeviceNeedsChoice => "A device could be one of several in the profile. Choose which one in the editor.",
			_ => null,
		};
	}

	public void Dispose()
	{
		foreach (var end in _Ends)
		{
			end();
		}

		_Ends.Clear();
	}

	/// <summary>Writes to another one too, whole lines at a time.</summary>
	private sealed class Copy(TextWriter inner, Action<string> add) : TextWriter
	{
		private readonly Lock _Gate = new();
		private readonly StringBuilder _Line = new();

		public override Encoding Encoding => inner.Encoding;

		public override void Write(char value) => Write([value]);
		public override void Write(string? value) => Write(value.AsSpan());
		public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));
		public override void WriteLine(string? value) => Write($"{value}{Environment.NewLine}".AsSpan());

		public override void Write(ReadOnlySpan<char> buffer)
		{
			inner.Write(buffer);
			List<string>? lines = null;
			lock (_Gate)
			{
				while (buffer.IndexOf('\n') is >= 0 and var end)
				{
					_Line.Append(buffer[..end]);
					(lines ??= []).Add(_Line.ToString());
					_Line.Clear();
					buffer = buffer[(end + 1)..];
				}

				if (_Line.Length < AppLog.LongestText)
				{
					_Line.Append(buffer);
				}
			}

			foreach (var line in lines ?? [])
			{
				add(line);
			}
		}

		public override void Flush() => inner.Flush();
	}
}

/// <summary>
/// The key of the editor and the passphrases of connections, for <see cref="AppLog.Secrets"/>. Also those that there were before: what
/// was said with an old one may still come.
/// </summary>
/// <param name="address">Has the key. Null without an editor.</param>
/// <param name="connections">The file with the passphrases.</param>
internal sealed class LogSecrets(EditorAddress? address, string connections)
{
	private readonly Lock _Gate = new();
	private readonly HashSet<string> _Seen = new(StringComparer.Ordinal);
	private DateTime _ReadAt;

	public IEnumerable<string> All()
	{
		lock (_Gate)
		{
			if (address is not null)
			{
				_Seen.Add(address.Current);
			}

			// Only the time of the file is asked for with each entry.
			var changedAt = File.GetLastWriteTimeUtc(connections);
			if (changedAt != _ReadAt)
			{
				try
				{
					_Seen.UnionWith(ConnectionFile.SecretsIn(ConnectionFile.Read(connections)));
					_ReadAt = changedAt;
				}
				catch (Exception exception) when (exception is ProfileException or IOException or UnauthorizedAccessException)
				{
					// Tried again with the next entry.
				}
			}

			return [.._Seen];
		}
	}
}