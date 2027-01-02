using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.Profiles;

/// <summary>
/// What the steps of a profile may ask for. Unlike a script, which its user has written or read, a profile can come from anybody. So a program
/// only starts if the user of this PC has allowed this very command, and whoever runs a profile can't leave that out.
/// </summary>
/// <param name="profile">The id of the profile.</param>
/// <param name="system">Plays, speaks and starts. Only asked for once a step needs it.</param>
/// <param name="options">How to end this profile and to start another one.</param>
internal sealed class ProfileMacroHost(string profile, Func<IMacroHost?> system, ProfileRunOptions? options) : IMacroHost
{
	private readonly Lazy<IMacroHost?> _System = new(system);

	public IPreparedCall? Prepare(MacroCall call) => call switch
	{
		StartProgramCall program => _System.Value?.Prepare(program) is { } start
			? new AllowedCall(start, ProgramPermission.Of(profile, program), options?.Permissions ?? new ProgramPermissionFile(ProgramPermissionFile.DefaultPath))
			: null,
		StartProfileCall other when options?.StartProfile is { } start => new HostCall(() => start(other.Profile)),
		StopProfileCall when options?.Stop is { } stop => new HostCall(stop),
		StartProfileCall or StopProfileCall => null,
		_ => _System.Value?.Prepare(call),
	};

	/// <summary>Whoever runs the profile may have to wait for the app, so that isn't done on the frame loop.</summary>
	private sealed class HostCall(Action action) : BackgroundCall
	{
		protected override void Work(int number) => action();
	}

	private sealed class AllowedCall(IPreparedCall start, ProgramPermission command, IProgramPermissions permissions) : IPreparedCall
	{
		// So that the editor can say it before the step has run for the first time.
		private readonly Gate _Gate = Ready(new(start, command, permissions));

		private static Gate Ready(Gate gate)
		{
			gate.BeginReady();
			return gate;
		}

		public bool IsRunning => _Gate.IsRunning || start.IsRunning;

		public string? Problem
		{
			get
			{
				_Gate.LookAgain();
				return _Gate.Problem ?? start.Problem;
			}
		}

		public void Start() => _Gate.Start();
		public void Cancel() => _Gate.Cancel();

		public void Dispose()
		{
			_Gate.Dispose();
			start.Dispose();
		}
	}

	/// <summary>Looks at the permission each time, so that it counts at once when it is given, and no longer when it is taken back.</summary>
	private sealed class Gate(IPreparedCall start, ProgramPermission command, IProgramPermissions permissions) : BackgroundCall
	{
		private const long LooksEveryMs = 1000;
		private volatile bool _IsDenied;
		private long _LookedAt;

		/// <summary>While it isn't allowed: whether the user has changed that, so that the editor doesn't show it for longer than it is true.</summary>
		public void LookAgain()
		{
			var now = Environment.TickCount64;
			if (!_IsDenied || now - _LookedAt < LooksEveryMs)
			{
				return;
			}

			_LookedAt = now;
			ThreadPool.UnsafeQueueUserWorkItem(static gate =>
			{
				try
				{
					gate.Check();
					gate.Problem = null;
				}
				catch (Exception exception) when (exception is InvalidOperationException or ProfileException)
				{
					gate.Problem = exception.Message;
				}
			}, this, preferLocal: false);
		}

		protected override void GetReady() => Check();

		protected override void Work(int number)
		{
			Check();
			start.Start();
		}

		/// <summary>Anything but a clear yes is a no.</summary>
		private void Check()
		{
			_IsDenied = true;
			if (permissions.Find(command) is not { } isAllowed)
			{
				throw new InvalidOperationException($"{command.Command} doesn't start, because nobody has allowed it on this PC yet.");
			}

			if (!isAllowed)
			{
				throw new InvalidOperationException($"{command.Command} doesn't start, because it isn't allowed on this PC.");
			}

			_IsDenied = false;
		}
	}
}

/// <summary>What live values call a step that asks for something, see <see cref="SetupPartKind.Step"/>. Equal steps have the same problem.</summary>
public static class MacroCallKeys
{
	/// <param name="step">The step.</param>
	/// <param name="modeName">What a <see cref="SayDto"/> without a text says.</param>
	/// <returns>Null for a step that the frame loop does itself.</returns>
	public static string? Of(MacroActionDto step, string? modeName = null) => step switch
	{
		PlaySoundDto sound => $"sound\n{sound.File}",
		SayDto say => $"say\n{say.Voice}\n{say.Text ?? modeName}",
		StartProgramDto start => $"program\n{start.Program}\n{start.Arguments}\n{start.WorkingFolder}",
		StartProfileDto start => $"profile\n{start.Profile}",
		_ => null,
	};

	internal static string? Of(MacroCall call) => call switch
	{
		PlaySoundCall sound => $"sound\n{Path.GetFileName(sound.File)}",
		SpeakCall say => $"say\n{say.Voice}\n{say.Text}",
		StartProgramCall start => $"program\n{start.Program}\n{start.Arguments}\n{start.Folder}",
		StartProfileCall start => $"profile\n{start.Profile}",
		_ => null,
	};
}
