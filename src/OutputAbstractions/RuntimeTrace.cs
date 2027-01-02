using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.OutputAbstractions;

public enum RuntimeRouteKind
{
	Axis,
	Mouse,
	Scroll,
	Button,
	Zone,
	Macro,
}

/// <summary>A route of a built runtime. Its place in <see cref="ITraceableRuntime.Routes"/> is its number in a trace.</summary>
/// <param name="Kind">What the route drives.</param>
/// <param name="Layer">The name of the layer it belongs to.</param>
/// <param name="Route">The route as it runs. Combined routes are expanded, equal ones merged.</param>
public readonly record struct RuntimeRoute(RuntimeRouteKind Kind, string Layer, IRoute Route);

public enum HeldControlKind
{
	OutputButton,
	Key,
	MouseButton,

	/// <summary>An output that was written outside of the library. In a trace, it is an <see cref="OutputButton"/> like all targets that a macro names.</summary>
	ExtensionOutput,

	/// <summary>A direction of a hat of an output device. In a trace, it is an <see cref="OutputButton"/> too.</summary>
	OutputHat,
}

/// <summary>Something that a macro holds down.</summary>
/// <param name="Route">The number of the macro.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Number">
/// Its place in <see cref="ITraceableRuntime.OutputButtons"/>, the <see cref="Key.Code"/> of a key, or the number of an
/// <see cref="OutputMouseButton"/>.
/// </param>
public readonly record struct HeldControl(int Route, HeldControlKind Kind, int Number);

/// <summary>A runtime that can be watched while it runs.</summary>
public interface ITraceableRuntime
{
	ImmutableArray<RuntimeRoute> Routes { get; }

	/// <summary>The layers' names by the number that a trace gives them.</summary>
	ImmutableArray<string> LayerNames { get; }

	/// <summary>
	/// The layer that stays without a button being held, or null if the runtime doesn't say it. From any thread, also while
	/// a frame hangs.
	/// </summary>
	string? ChosenLayer => null;

	/// <summary>Everything that can be read from the runtime's inputs. See <see cref="RuntimeControl"/>.</summary>
	ImmutableArray<RuntimeControl> Controls { get; }

	/// <summary>
	/// The computed sources in use, as they were given to the runtime. An entry is null where a route has
	/// settings of its own for one of the others.
	/// </summary>
	ImmutableArray<object?> ComputedSources { get; }

	/// <summary>The programs that are watched.</summary>
	ImmutableArray<IConditionSource> Conditions { get; }

	/// <summary>The buttons that the runtime can press, by the number that a <see cref="HeldControl"/> has.</summary>
	ImmutableArray<ButtonTarget> OutputButtons { get; }

	/// <summary>
	/// The control of a button, a key, a program or a computed source. A button or a key can be one that the runtime
	/// doesn't read, and then it isn't among the <see cref="Controls"/>. Null for any other source that it doesn't have.
	/// </summary>
	RuntimeControl? FindControl(object source);

	/// <summary>
	/// Adds what the parts of the setup say at the moment. From any thread, also while a frame runs. After the end nothing says
	/// anything.
	/// </summary>
	void ReadProblems(ICollection<PartProblem> problems);

	/// <summary>Whether there is any part that can say something.</summary>
	bool HasProblemReporters { get; }

	ITimeSource TimeSource { get; }

	/// <summary>Whether it has a modifier that asks for frames for as long as it is on its way. See <see cref="FrameRequest"/>.</summary>
	bool RequestsFrames => false;

	/// <summary>
	/// Makes the runtime observable. Nothing is recorded before <see cref="RuntimeTrace.Watch"/>.
	/// Only before the runtime runs, because its loop then also waits for a watcher's requests.
	/// </summary>
	RuntimeTrace EnableTrace();

	/// <summary>
	/// Starts in the layer that another runtime is in, if this one has it too. Only before this runtime runs, and
	/// after the other one has ended.
	/// </summary>
	/// <param name="previous">The runtime that this one replaces. It has the same types of devices.</param>
	void ContinueFrom(ITraceableRuntime previous);
}

/// <summary>What a part of a setup says keeps it from working, see <see cref="IReportsProblem"/>.</summary>
/// <param name="Part">The part as it was given to the runtime, such as a computed source.</param>
/// <param name="Text">For the user.</param>
/// <param name="IsFault">See <see cref="IReportsProblem.IsFault"/>.</param>
public readonly record struct PartProblem(object Part, string Text, bool IsFault = true);

public enum LayerChangeCause
{
	/// <summary>A hold began or ended.</summary>
	Hold,

	/// <summary>A button chose it: the next one, or the one before.</summary>
	Cycle,
	Macro,
}

public readonly record struct LayerChange(int Layer, int Previous, LayerChangeCause Cause);

/// <summary>What a route did in one frame. A value that doesn't exist is null.</summary>
public readonly record struct RouteSample
{
	/// <summary>Selected in the current layer.</summary>
	public bool Active { get; init; }

	/// <summary>The input could be read.</summary>
	public bool Available { get; init; }

	/// <summary>The device's own value. Only for joystick axes.</summary>
	public int? Raw { get; init; }

	public int? RawMin { get; init; }
	public int? RawMax { get; init; }

	/// <summary>The input; 1 or 0 for a button.</summary>
	public double? Normalized { get; init; }

	/// <summary>After scale and offset.</summary>
	public double? Scaled { get; init; }

	/// <summary>After the modifier.</summary>
	public double? Modified { get; init; }

	/// <summary>
	/// What reaches the output, from −1 to 1: an axis position, the share of the full mouse or scroll
	/// speed, or 1 and 0 for a pressed and a released button.
	/// </summary>
	public double? Output { get; init; }

	/// <summary>
	/// Where the output axis is, if that is smoothed: it is on its way to <see cref="Output"/>, or there. Null if it isn't smoothed.
	/// </summary>
	public double? Position { get; init; }

	/// <summary>The share of the precision curve in <see cref="Modified"/>, or the center of a trim if that is the whole modifier. Null without either.</summary>
	public double? Blend { get; init; }
}

/// <summary>A copy of the values of one frame, for the watching thread. Reused for every read.</summary>
public sealed class RuntimeTraceFrame
{
	internal RuntimeTraceFrame(int routeCount, int controlCount, int maxHeld, int[] stepStarts)
	{
		_StepStarts = stepStarts;
		Steps = new StepSample[stepStarts[^1]];
		Samples = new RouteSample[routeCount];
		Controls = new ControlSample[controlCount];
		Presses = new int[2 * routeCount + controlCount];
		HeldControls = new HeldControl[maxHeld];
	}

	/// <summary>By route number. Only watched routes have current values.</summary>
	public RouteSample[] Samples { get; }

	/// <summary>
	/// What each modifier of a route does, if it has several that apply one after the other. Empty for all others. Only
	/// current for a watched route that is active, and as they run: a list inside of the list has no step of its own.
	/// </summary>
	/// <param name="route">Its number.</param>
	public ReadOnlySpan<StepSample> StepsOf(int route) => Steps.AsSpan(_StepStarts[route].._StepStarts[route + 1]);

	private readonly int[] _StepStarts;
	internal readonly StepSample[] Steps;

	/// <summary>By control number. Only current if controls are watched.</summary>
	public ControlSample[] Controls { get; }

	/// <summary>
	/// By route number: how often its button went down, so that a reader also learns of a press that was
	/// over before it looked. Counts from any number; only a difference means something.
	/// </summary>
	public ReadOnlySpan<int> InputPresses => Presses.AsSpan(0, Samples.Length);

	/// <summary>Like <see cref="InputPresses"/>, for the button that a route presses.</summary>
	public ReadOnlySpan<int> OutputPresses => Presses.AsSpan(Samples.Length, Samples.Length);

	/// <summary>
	/// Like <see cref="InputPresses"/>, by control number. A hat counts each direction it is pushed in, and
	/// <see cref="LastPushOf"/> says which one was the last.
	/// </summary>
	public ReadOnlySpan<int> ControlPresses => Presses.AsSpan(2 * Samples.Length);

	/// <summary>What a hat had as its <see cref="ControlSample.Value"/> when it was last pushed.</summary>
	/// <param name="presses">The hat's number in <see cref="ControlPresses"/>.</param>
	public static long LastPushOf(int presses) => presses & RuntimeTrace.PushMask;

	internal readonly int[] Presses;

	/// <summary>What the watched macros hold down, in any order.</summary>
	public ReadOnlySpan<HeldControl> Held => HeldControls.AsSpan(0, HeldCount);

	internal readonly HeldControl[] HeldControls;
	internal int HeldCount;

	public int Layer { get; internal set; }

	/// <summary>In ticks of the runtime's clock.</summary>
	public long Timestamp { get; internal set; }

	/// <summary>Which call of <see cref="RuntimeTrace.Watch"/> the frame belongs to.</summary>
	public int Watch { get; internal set; }

	internal long Version;
}

/// <summary>
/// Carries values out of a running frame loop to one watching thread. The loop writes into buffers that
/// exist already and never waits: if the watcher reads at the same moment, the watcher tries again.
/// </summary>
/// <remarks>
/// <see cref="Watch"/> and <see cref="Interrupt"/> may be called on any thread, everything else on the
/// watching thread only.
/// </remarks>
public sealed class RuntimeTrace
{
	private const int MaxWaitingLayerChanges = 64;

	/// <summary>In the count of a hat, these bits are the last direction. It counts in the bits above.</summary>
	internal const int PushMask = 15;

	internal sealed record Request(int Number, bool[] Routes, bool Controls);

	private readonly Lock _WatchGate = new();
	private readonly ITimeSource _Time;
	private readonly Action<RuntimeTrace?> _Attach;
	private readonly AutoResetEvent _FrameRequested;
	private readonly AutoResetEvent _News = new(false);
	private readonly RouteSample[] _Samples;
	private readonly ControlSample[] _Controls;

	// The inputs of all routes, then their outputs, then the controls.
	private readonly int[] _Presses;
	private readonly bool[] _WasPressed;
	private readonly HeldControl[] _Held;
	private readonly StepSample[] _Steps;

	/// <summary>By route number: where its steps begin in <see cref="_Steps"/>. One more than there are routes.</summary>
	private readonly int[] _StepStarts;

	private int _HeldCount;
	private volatile Request _Request;

	// Odd while the loop writes a frame. The reader throws away what it copied if this has moved.
	private long _Version;
	private int _Layer;
	private long _Timestamp;
	private int _FrameRequest;
	private bool _HasControls;

	// The loop wakes the reader at the first frame that isn't earlier than this, once per wait. So the
	// loop keeps the pace with its exact clock; waiting in the reader is only as fine as the system timer.
	private long _WakeNotBefore;
	private int _WakeWanted;

	private readonly LayerChange[] _LayerChanges = new LayerChange[MaxWaitingLayerChanges];
	private long _LayerChangesWritten;
	private long _LayerChangesRead;

	internal RuntimeTrace(int routeCount, int controlCount, int maxHeld, int[] stepStarts, ITimeSource time, AutoResetEvent frameRequested, Action<RuntimeTrace?> attach)
	{
		_Samples = new RouteSample[routeCount];
		_Controls = new ControlSample[controlCount];
		_Presses = new int[2 * routeCount + controlCount];
		_WasPressed = new bool[_Presses.Length];
		_Held = new HeldControl[maxHeld];
		_StepStarts = stepStarts;
		_Steps = new StepSample[stepStarts[^1]];
		_Request = new(0, new bool[routeCount], false);
		_Time = time;
		_FrameRequested = frameRequested;
		_Attach = attach;
	}

	/// <summary>
	/// Replaces the watched routes and asks for a frame, so that their values arrive even if no device
	/// moves. Without routes and controls the runtime records nothing.
	/// </summary>
	/// <param name="routes">Their numbers.</param>
	/// <param name="controls">Whether every control is watched too.</param>
	/// <returns>The number that frames with these routes carry.</returns>
	public int Watch(ReadOnlySpan<int> routes, bool controls = false)
	{
		var isWatched = controls || !routes.IsEmpty;
		var watched = new bool[_Samples.Length];
		foreach (var route in routes)
		{
			watched[route] = true;
		}

		int number;
		lock (_WatchGate)
		{
			number = _Request.Number + 1;
			_Request = new(number, watched, controls);
			_Attach(isWatched ? this : null);
		}

		if (isWatched)
		{
			_FrameRequested.Set();
		}

		return number;
	}

	public RuntimeTraceFrame CreateFrame() => new(_Samples.Length, _Controls.Length, _Held.Length, _StepStarts);

	/// <summary>
	/// Waits for a layer change, for a frame newer than <paramref name="last"/> once the clock has reached
	/// <paramref name="notBefore"/>, or for <see cref="Interrupt"/>. Can return early for no reason.
	/// </summary>
	/// <param name="last">The frame that the watcher has.</param>
	/// <param name="notBefore">In ticks of the runtime's clock.</param>
	/// <param name="needsFrame">
	/// False if the watcher has something to do at <paramref name="notBefore"/> without a new frame. Then this
	/// doesn't wait any longer than that, also if the time is over already.
	/// </param>
	/// <param name="until">The watcher has something else to do then, whatever happens. In ticks as well.</param>
	public void Wait(RuntimeTraceFrame last, long notBefore, bool needsFrame = true, long until = long.MaxValue)
	{
		var now = _Time.GetTimestamp();
		// Compared first: "at once" is long.MinValue, and subtracting from that wraps around.
		var remaining = notBefore > now ? notBefore - now : 0;
		// Full fences: either this thread sees the loop's new frame below, or the loop sees this request.
		Interlocked.Exchange(ref _WakeNotBefore, remaining > 0 ? notBefore : long.MinValue);
		Interlocked.Exchange(ref _WakeWanted, 1);
		if (HasLayerChange || (remaining <= 0 && (!needsFrame || Volatile.Read(ref _Version) != last.Version)))
		{
			return;
		}

		if (until != long.MaxValue)
		{
			var left = until > now ? until - now : 0;
			remaining = remaining <= 0 ? left : Math.Min(remaining, left);
		}
		else if (remaining <= 0)
		{
			_News.WaitOne();
			return;
		}

		// The last value of a movement has to arrive too, although no later frame announces it.
		var milliseconds = remaining * 1000 / _Time.Frequency + 1;
		_News.WaitOne((int)Math.Min(milliseconds, int.MaxValue));
	}

	/// <summary>Ends a <see cref="Wait"/>, now or the next one.</summary>
	public void Interrupt() => _News.Set();

	/// <summary>Copies the newest frame.</summary>
	/// <returns>False if there is none since <paramref name="frame"/> was filled.</returns>
	public bool TryRead(RuntimeTraceFrame frame)
	{
		var spin = new SpinWait();
		while (true)
		{
			var version = Volatile.Read(ref _Version);
			if (version == frame.Version)
			{
				return false;
			}

			if ((version & 1) == 0)
			{
				_Samples.CopyTo(frame.Samples, 0);
				_Presses.CopyTo(frame.Presses, 0);
				_Steps.CopyTo(frame.Steps, 0);
				var heldCount = _HeldCount;
				_Held.AsSpan(0, heldCount).CopyTo(frame.HeldControls);
				if (_HasControls)
				{
					_Controls.CopyTo(frame.Controls, 0);
				}

				var layer = _Layer;
				var timestamp = _Timestamp;
				var request = _FrameRequest;
				Interlocked.MemoryBarrier();
				if (Volatile.Read(ref _Version) == version)
				{
					frame.Layer = layer;
					frame.HeldCount = heldCount;
					frame.Timestamp = timestamp;
					frame.Watch = request;
					frame.Version = version;
					return true;
				}
			}
			else if (spin.Count > 100)
			{
				// The loop was suspended in the middle of a frame, or ended there.
				return false;
			}

			spin.SpinOnce();
		}
	}

	private bool HasLayerChange => Volatile.Read(ref _LayerChangesWritten) != _LayerChangesRead;

	public bool TryReadLayerChange(out LayerChange change)
	{
		if (!HasLayerChange)
		{
			change = default;
			return false;
		}

		change = _LayerChanges[_LayerChangesRead % MaxWaitingLayerChanges];
		Volatile.Write(ref _LayerChangesRead, _LayerChangesRead + 1);
		return true;
	}

	// From here on: the loop's side. No locks and no allocations.

	/// <returns>What is watched in this frame.</returns>
	internal Request BeginFrame(int layer, long timestamp)
	{
		var request = _Request;
		Interlocked.Increment(ref _Version);
		_Layer = layer;
		_Timestamp = timestamp;
		_FrameRequest = request.Number;
		_HasControls = request.Controls;
		_HeldCount = 0;
		return request;
	}

	internal void RecordAxis(int control, in ControlSample sample) => _Controls[control] = sample;

	internal void RecordButton(int control, in ControlSample sample)
	{
		_Controls[control] = sample;
		CountPress(2 * _Samples.Length + control, sample.Value != 0);
	}

	internal void RecordHat(int control, in ControlSample sample)
	{
		if (sample.Value != 0 && sample.Value != _Controls[control].Value)
		{
			ref var pushes = ref _Presses[2 * _Samples.Length + control];
			pushes = ((pushes & ~PushMask) + (PushMask + 1)) | (int)sample.Value;
		}

		_Controls[control] = sample;
	}

	/// <summary>In addition to <see cref="Record"/>, for routes with a button at either end.</summary>
	internal void RecordPresses(int route, bool input, bool output)
	{
		CountPress(route, input);
		CountPress(_Samples.Length + route, output);
	}

	private void CountPress(int index, bool isPressed)
	{
		if (isPressed && !_WasPressed[index])
		{
			_Presses[index]++;
		}

		_WasPressed[index] = isPressed;
	}

	internal void Record(int route, in RouteSample sample) => _Samples[route] = sample;

	/// <summary>In addition to <see cref="Record"/>, for an axis route whose output is smoothed. Nothing if the route isn't active.</summary>
	internal void RecordPosition(int route, double position)
	{
		ref var sample = ref _Samples[route];
		if (sample.Output is not null)
		{
			sample = sample with { Position = position };
		}
	}

	/// <summary>In addition to <see cref="Record"/>, for a route with several modifiers one after the other.</summary>
	internal void RecordSteps(int route, StepRecorder steps) => steps.CopyTo(_Steps.AsSpan(_StepStarts[route].._StepStarts[route + 1]));

	/// <summary>In addition to <see cref="Record"/>, for a macro: one of the things it holds down.</summary>
	internal void RecordHeld(in HeldControl held)
	{
		// Only a custom action can hold more than its macro says.
		if (_HeldCount < _Held.Length)
		{
			_Held[_HeldCount++] = held;
		}
	}

	internal void EndFrame()
	{
		Interlocked.Increment(ref _Version);
		if (Volatile.Read(ref _WakeWanted) != 0 && _Timestamp >= Volatile.Read(ref _WakeNotBefore))
		{
			Volatile.Write(ref _WakeWanted, 0);
			_News.Set();
		}
	}

	internal void RecordLayerChange(LayerChange change)
	{
		var written = _LayerChangesWritten;
		// A watcher that doesn't read any more must not stop the loop. Every frame carries its layer anyway.
		if (written - Volatile.Read(ref _LayerChangesRead) < MaxWaitingLayerChanges)
		{
			_LayerChanges[written % MaxWaitingLayerChanges] = change;
			Volatile.Write(ref _LayerChangesWritten, written + 1);
		}

		_News.Set();
	}
}
