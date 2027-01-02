using SharpSticks.InputSynthesis.Calls;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.InputAbstractions;

// Chains, the time a key is held, output axes, and what somebody else than the frame loop does.
public static partial class Macros
{
	/// <summary>
	/// Splits the steps of a press into a chain: the first press runs those before it, the next press those after it, and after the last part it
	/// starts over. Only in <see cref="ButtonMacroRoute.OnPress"/>. The steps of the release run after every press.
	/// </summary>
	/// <param name="startOverAfter">
	/// A press that comes later than this after the end of the part before it starts with the first part. Null: it never gives up.
	/// </param>
	/// <remarks>The place in the chain stays when the mode changes, in a pause and when the setup is changed while it runs.</remarks>
	public static IMacroAction WaitForNextPress(TimeSpan? startOverAfter = null) => new NextPressAction(startOverAfter);

	/// <summary>
	/// Waits until the button that started the macro is let go, for a macro that holds something as long as its button is held. Goes on at once
	/// if it is up already. Only in <see cref="ButtonMacroRoute.OnPress"/>.
	/// </summary>
	/// <remarks>With <see cref="MacroReentry.CancelAndRestart"/>, letting go then doesn't end the macro, only the next press does.</remarks>
	public static IMacroAction WaitForRelease() => new ReleaseWaitAction();

	/// <summary>Waits as long as a key is usually held, between a step that presses and one that lets go.</summary>
	/// <param name="follows">Named times that count here. Null: those of the mode, the profile or this PC.</param>
	public static IMacroAction WaitWhileHolding(MacroTimes? follows = null) => new HoldAction { Follows = follows };

	/// <summary>Presses a key and lets it go after <see cref="MacroTimes.HeldMs"/>.</summary>
	public static ImmutableArray<IMacroAction> PressKeyShortly(Key key) => [PressKey(key), WaitWhileHolding(), ReleaseKey(key)];

	/// <summary>Presses a mouse button and lets it go after <see cref="MacroTimes.HeldMs"/>.</summary>
	public static ImmutableArray<IMacroAction> PressMouseButtonShortly(OutputMouseButton button) =>
		[PressMouseButton(button), WaitWhileHolding(), ReleaseMouseButton(button)];

	/// <summary>Moves an output axis. The next step doesn't wait for it, so several axes can move together.</summary>
	/// <param name="axis">Which one.</param>
	/// <param name="position">Where to, from -1 to 1.</param>
	/// <param name="duration">How long it takes. Nothing: at once.</param>
	/// <remarks>
	/// It goes on when the macro ends, and the axis stays there until something else moves it. What changed last counts, so a route to the same axis takes over as soon as its input
	/// moves noticeably.
	/// </remarks>
	public static IMacroAction MoveTo(this OutputAxisBinding axis, double position, TimeSpan duration = default) => new MoveAxisAction(axis, position, duration);

	/// <summary>Plays a sound file: WAV, and whatever else the system can play. It doesn't hold up the profile.</summary>
	/// <param name="file">Its path.</param>
	/// <param name="volume">From 0 to 1.</param>
	/// <param name="waitForEnd">The next step only comes when the sound is over.</param>
	public static IMacroAction PlaySound(string file, double volume = 1.0, bool waitForEnd = false) =>
		new CallAction(new PlaySoundCall { File = file, Volume = volume }, waitForEnd);

	/// <summary>Says a text with the speech of the system. Without one the profile runs all the same, and the problem says why.</summary>
	/// <param name="text">What to say.</param>
	/// <param name="voice">A voice of this PC, or a part of its name. Null: the usual one.</param>
	/// <param name="speed">1 is the usual speed of the voice.</param>
	/// <param name="volume">From 0 to 1.</param>
	/// <param name="waitForEnd">The next step only comes when the text is over.</param>
	public static IMacroAction Say(string text, string? voice = null, double speed = 1.0, double volume = 1.0, bool waitForEnd = false) =>
		new CallAction(new SpeakCall { Text = text, Voice = voice, Speed = speed, Volume = volume }, waitForEnd);

	/// <summary>Starts a program, without a shell in between. In the app, the user has to allow each command on each PC first.</summary>
	/// <param name="program">Its whole path.</param>
	/// <param name="arguments">What comes after it, with quotes around what contains spaces.</param>
	/// <param name="folder">Where it starts. Null: its own folder.</param>
	public static IMacroAction StartProgram(string program, string arguments = "", string? folder = null) =>
		new CallAction(new StartProgramCall { Program = program, Arguments = arguments, Folder = folder }, WaitsForEnd: false);

	/// <summary>Starts another profile in place of this one. Only the app can do that.</summary>
	public static IMacroAction StartProfile(string profile) => new CallAction(new StartProfileCall { Profile = profile }, WaitsForEnd: false);

	/// <summary>Ends this profile or script.</summary>
	public static IMacroAction StopProfile() => new CallAction(new StopProfileCall(), WaitsForEnd: false);

	internal sealed record NextPressAction(TimeSpan? StartOverAfter) : IMacroAction, IMergeableObject<NextPressAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		// The macro is split at it, so nobody asks for it where it is allowed.
		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) =>
			throw new InvalidOperationException("A macro can only wait for the next press among the steps of its press.");

		public NextPressAction Merge(MergeObjectContext context) => this;
	}

	internal sealed record ReleaseWaitAction : IMacroAction, IMergeableObject<ReleaseWaitAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		// The macro makes its own one, because only it knows its button, so nobody asks for it where it is allowed.
		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) =>
			throw new InvalidOperationException("A macro can only wait until its button is let go among the steps of its press.");

		public ReleaseWaitAction Merge(MergeObjectContext context) => this;
	}

	internal sealed record HoldAction : IMacroAction, IMergeableObject<HoldAction>
	{
		public MacroTimes? Follows { get; init; }

		/// <summary>Only for this step.</summary>
		public double? HeldMs { get; init; }

		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) => new RuntimeAction(runtimeContext.Follow(Follows), HeldMs);

		public HoldAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(FollowedSettings<MacroTimes> times, double? heldMs) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx) => MacroStatus.WaitUntil(ctx.DeadlineFromNow(TimeSpan.FromMilliseconds(heldMs ?? times.Current.HeldMs)));
		}
	}

	internal sealed record MoveAxisAction(OutputAxisBinding Axis, double Position, TimeSpan Duration) : IMacroAction, IMergeableObject<MoveAxisAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		public void FillAxes(ICollection<OutputAxisBinding> axes) => axes.Add(Axis);

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) => new RuntimeAction(
			runtimeContext.TryGetAxisMover(Axis), Math.Clamp(Position, -1.0, 1.0),
			(long)(Math.Max(0.0, Duration.TotalSeconds) * runtimeContext.TimeSource.Frequency));

		public MoveAxisAction Merge(MergeObjectContext context) => this;

		private sealed class RuntimeAction(IOutputAxisMover? mover, double position, long duration) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				mover?.MoveTo(position, duration);
				return MacroStatus.Done;
			}
		}
	}

	internal sealed record CallAction(MacroCall Call, bool WaitsForEnd) : IMacroAction, IMergeableObject<CallAction>
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		IRuntimeMacroAction IMacroAction.CreateRuntimeAction(IRuntimeContext runtimeContext) => new RuntimeAction(runtimeContext.Prepare(Call), WaitsForEnd);

		public CallAction Merge(MergeObjectContext context) => this;

		/// <param name="call">Null where nothing may happen, as in a preview.</param>
		/// <param name="waitsForEnd">For the next step.</param>
		private sealed class RuntimeAction(IPreparedCall? call, bool waitsForEnd) : ICancellableRuntimeMacroAction
		{
			private bool _IsStarted;

			public MacroStatus Step(MacroContext ctx)
			{
				if (!_IsStarted)
				{
					call?.Start();
				}

				_IsStarted = waitsForEnd && call is { IsRunning: true };
				return _IsStarted ? MacroStatus.RunAgainNextFrame : MacroStatus.Done;
			}

			public void Cancel()
			{
				_IsStarted = false;
				call?.Cancel();
			}
		}
	}
}