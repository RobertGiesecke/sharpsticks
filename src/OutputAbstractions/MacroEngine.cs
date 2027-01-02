using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

/// <summary>
/// Drives every <see cref="ButtonMacroRoute"/> across frames: edge-detects the
/// source button, queues OnPress/OnRelease runs per the route's
/// <see cref="MacroReentry"/> policy, steps the active session each frame, and
/// pumps Press/Release events through the <see cref="Runtime{TInputDevice, TOutputDevice}"/>-supplied
/// pressers / suppressors callbacks. The engine itself owns no held-state — the
/// counts live on <see cref="Runtime{TInputDevice, TOutputDevice}"/>'s <c>OutputButtonWithBindings</c>.
/// </summary>
internal sealed class MacroEngine : IDisposable
{
	private readonly ImmutableArray<MacroRouteState> _Routes;
	/// <summary>By layer. Null for one that does nothing when it begins or ends.</summary>
	private readonly ImmutableArray<MacroRouteState?> _LayerHooks;

	/// <summary>The layers that have a hook.</summary>
	private readonly int[] _HookedLayers;

	private readonly int[] _ScheduledLayerHooks;
	private readonly bool[] _LayerHookScheduled;
	private int _ScheduledLayerHookCount;

	/// <summary>A layer has begun or ended since the last step.</summary>
	private bool _HasLayerChanged;

	private readonly ITimeSource _Time;
	internal long Now => _Time.GetTimestamp();

	/// <summary>The macro that runs while all others wait. Null if none of that kind runs.</summary>
	internal MacroRouteState? Exclusive { get; set; }

	/// <summary>A press has waited for <see cref="Exclusive"/> in the last frame.</summary>
	private bool _HasWaiting;

	public IRuntimeContext RuntimeContext { get; }

	/// <summary>Where the macros press keys and mouse buttons. Null if nothing can be pressed.</summary>
	internal MacroInputs? Inputs { get; }

	private readonly HandleOutputButtonBinding _IncPress;
	private readonly HandleOutputButtonBinding _DecPress;
	private readonly HandleOutputButtonBinding _IncSuppress;
	private readonly HandleOutputButtonBinding _DecSuppress;
	private readonly PooledStack<MacroSession> _SessionPool;

	/// <summary>
	/// How long the next frame may take to come for a step that returned
	/// <see cref="MacroStatus.RunAgainNextFrame"/>. Without a limit it would only come with the next input.
	/// </summary>
	internal long NextFrameTicks { get; }

	public delegate void HandleOutputButtonBinding(OutputButtonStateIndex button);
	
	public MacroEngine(
		ImmutableArray<ButtonMacroRoute> routes,
		ImmutableArray<LayerLifecycleActions> layerHooks,
		IRuntimeContext runtimeContext,
		MacroInputs? inputs,
		long nextFrameTicks,
		HandleOutputButtonBinding incrementPressers,
		HandleOutputButtonBinding decrementPressers,
		HandleOutputButtonBinding incrementSuppressors,
		HandleOutputButtonBinding decrementSuppressors)
	{
		NextFrameTicks = nextFrameTicks;
		_Time = runtimeContext.TimeSource;
		RuntimeContext = runtimeContext;
		Inputs = inputs;
		_IncPress = incrementPressers;
		_DecPress = decrementPressers;
		_IncSuppress = incrementSuppressors;
		_DecSuppress = decrementSuppressors;
		_Routes =
		[
			..routes.Select(r => new MacroRouteState(
				this,
				r,
				runtimeContext.RegisterButtonSource(r.Binding),
				_Time.Frequency)),
		];
		_LayerHooks =
		[
			..layerHooks.Select(actions => actions.OnActivated.IsDefaultOrEmpty && actions.OnDeactivated.IsDefaultOrEmpty
				? null
				: new MacroRouteState(this, actions, _Time.Frequency)),
		];
		_HookedLayers = [..Enumerable.Range(0, layerHooks.Length).Where(layer => _LayerHooks[layer] is not null)];
		_ScheduledLayerHooks = new int[_HookedLayers.Length];
		_LayerHookScheduled = new bool[layerHooks.Length];

		// Each route runs at most one session at a time (its single Running field;
		// the reentry policies queue/drop/cancel rather than parallelize), so the
		// pool can drain to at most one borrow per route. Pre-seeding exactly that
		// many makes RentSession exhaustion-proof — it never allocates in the hot
		// path — without over-allocating.
		var poolSize = _Routes.Length + _HookedLayers.Length;
		_SessionPool = new(poolSize);
		for (var i = 0; i < poolSize; i++)
		{
			_SessionPool.Push(new(this, _Time.Frequency));
		}
	}

	internal MacroSession RentSession() =>
		_SessionPool.Count > 0
			? _SessionPool.Pop()
			: new(this, _Time.Frequency);

	internal void ReturnSession(MacroSession session)
	{
		session.Recycle();
		_SessionPool.Push(session);
	}

	/// <summary>
	/// Earliest deadline at which the next running macro must be revisited.
	/// Null if none is running. Used by <see cref="Runtime{TInputDevice, TOutputDevice}.Run"/> to set
	/// the timeout on <see cref="WaitHandle.WaitAny(WaitHandle[], int)"/>.
	/// </summary>
	public long? NextDeadlineTicks { get; private set; }

	[MethodImpl(MethodImplOptions.AggressiveOptimization)]
	public void Step(InputFrame frame, ImmutableArray<bool> activeRoutes)
	{
		var now = _Time.GetTimestamp();
		long? earliest = null;
		_HasWaiting = false;
		for (var index = 0; index < _Routes.Length; index++)
		{
			if (!activeRoutes[index]) continue;
			var route = _Routes[index];
			route.Step(frame, now);
			if (route.NextDeadlineTicks is { } d && (earliest is null || d < earliest))
			{
				earliest = d;
			}
		}
		for (var index = 0; index < _ScheduledLayerHookCount; index++)
		{
			var layerId = _ScheduledLayerHooks[index];
			var hook = _LayerHooks[layerId]!;
			hook.Step(null, now);
			if (hook.NextDeadlineTicks is { } deadline && (earliest is null || deadline < earliest))
				earliest = deadline;
		}
		_ScheduledLayerHookCount = 0;
		_HasLayerChanged = false;
		foreach (var layerId in _HookedLayers)
		{
			if (_LayerHookScheduled[layerId])
			{
				_LayerHookScheduled[layerId] = false;
				continue;
			}
			var hook = _LayerHooks[layerId]!;
			hook.Step(null, now);
			if (hook.NextDeadlineTicks is { } deadline && (earliest is null || deadline < earliest))
				earliest = deadline;
		}

		// Those before it have had their turn in this frame already, and nothing else may ask for the next one.
		NextDeadlineTicks = _HasWaiting && Exclusive is null ? now : earliest;
	}

	/// <summary>Whether a press of this one has to wait for another macro.</summary>
	internal bool MustWait(MacroRouteState route)
	{
		if (Exclusive is null || ReferenceEquals(Exclusive, route))
		{
			return false;
		}

		_HasWaiting = true;
		return true;
	}

	internal void LetOthersGo(MacroRouteState route)
	{
		if (ReferenceEquals(Exclusive, route))
		{
			Exclusive = null;
		}
	}

	public void ActivateLayer(int layerId) => TriggerLayerHook(layerId, TriggerKind.OnPress);

	public void DeactivateLayer(int layerId) => TriggerLayerHook(layerId, TriggerKind.OnRelease);

	private void TriggerLayerHook(int layerId, TriggerKind kind)
	{
		_HasLayerChanged = true;
		if (_LayerHooks[layerId] is not { } hook) return;
		hook.Trigger(kind);
		if (_LayerHookScheduled[layerId]) return;
		_LayerHookScheduled[layerId] = true;
		_ScheduledLayerHooks[_ScheduledLayerHookCount++] = layerId;
	}

	/// <summary>
	/// Buttons that were down in the engine that this one replaces are no new presses. A chain stays at its place, and what repeats goes on.
	/// </summary>
	/// <param name="previous">The other one.</param>
	/// <param name="before">Which of its macros work.</param>
	/// <param name="active">Which ones of this one work.</param>
	public void TakeTriggers(MacroEngine previous, ImmutableArray<bool> before, ImmutableArray<bool> active)
	{
		for (var index = 0; index < _Routes.Length; index++)
		{
			var route = _Routes[index];
			route.WasPressedLastFrame = previous._Routes.Any(old => old.WasPressedLastFrame && Equals(old.Route!.Binding, route.Route!.Binding));
			// The one at the same place first: a button can have a macro in several modes.
			for (var step = 0; step <= previous._Routes.Length; step++)
			{
				var same = step == 0 ? index : step - 1;
				if (same < previous._Routes.Length && previous._Routes[same].IsLike(route))
				{
					route.ContinueFrom(previous._Routes[same], before[same] && active[index]);
					break;
				}
			}
		}
	}

	/// <summary>Buttons that are down now are no new presses, and one that went up in the meantime is no release.</summary>
	public void TakeTriggers(InputFrame frame)
	{
		foreach (var route in _Routes)
		{
			if (frame.IsButtonAvailable(route.Source))
			{
				route.WasPressedLastFrame = frame.IsButtonPressed(route.Source);
			}
		}
	}

	/// <summary>Ends every macro where it is, without its release part, and lets go of what it holds.</summary>
	public void CancelAll()
	{
		foreach (var route in _Routes)
		{
			route.Cancel();
		}

		foreach (var hook in _LayerHooks)
		{
			hook?.Cancel();
		}

		Inputs?.Clear();
		Array.Clear(_LayerHookScheduled);
		_ScheduledLayerHookCount = 0;
		_HasLayerChanged = false;
		NextDeadlineTicks = null;
	}

	public void CancelInactive(ImmutableArray<bool> previous, ImmutableArray<bool> next)
	{
		for (var index = 0; index < _Routes.Length; index++)
			if (previous[index] && !next[index])
				_Routes[index].Cancel();
		NextDeadlineTicks = null;
		foreach (var route in _Routes)
			if (route.NextDeadlineTicks is { } routeDeadline
				&& (NextDeadlineTicks is not { } earliestRouteDeadline || routeDeadline < earliestRouteDeadline))
				NextDeadlineTicks = routeDeadline;
		foreach (var hook in _LayerHooks)
			if (hook?.NextDeadlineTicks is { } hookDeadline
				&& (NextDeadlineTicks is not { } earliestHookDeadline || hookDeadline < earliestHookDeadline))
				NextDeadlineTicks = hookDeadline;

		if (_HasWaiting && Exclusive is null)
			NextDeadlineTicks = _Time.GetTimestamp();

		// A macro has changed the layer in this frame, after the macros had their turn. Those of the new layer and the
		// hooks only run in the next one, and nothing else may ask for it.
		if (_HasLayerChanged)
			NextDeadlineTicks = _Time.GetTimestamp();
	}

	/// <summary>
	/// Called by <see cref="Runtime{TInputDevice, TOutputDevice}"/> when a route group starts or ends a
	/// direct press cycle: any macro that has the button latched as a
	/// "released-override" drops the override. Falling edges finish suppression
	/// of an assertion that the macro lifted; rising edges prevent a release made
	/// while the route was already up from consuming that future press.
	/// </summary>
	public void ClearSuppressionFor(OutputButtonStateIndex button)
	{
		foreach (var route in _Routes)
		{
			if (route.ReleasedButtons.Remove(button))
			{
				_DecSuppress(button);
			}
		}
	}

	/// <summary>How many buttons and keys all routes together can hold down.</summary>
	internal int MaxHeld => _Routes.Sum(static route => route.MaxButtons) + MacroInputs.Capacity;

	/// <summary>Reports what a route holds down right now. Only for a watched frame.</summary>
	/// <param name="trace">Where to.</param>
	/// <param name="number">The number of the route in the trace.</param>
	/// <param name="route">Its place among the routes that the engine was made with.</param>
	internal void RecordHeld(RuntimeTrace trace, int number, int route)
	{
		var macro = _Routes[route];
		foreach (var button in macro.PressedButtons)
		{
			trace.RecordHeld(new(number, HeldControlKind.OutputButton, button.Value));
		}

		Inputs?.Record(trace, number, macro);
	}

	internal void OnPress(MacroRouteState route, OutputButtonStateIndex button)
	{
		if (route.ReleasedButtons.Remove(button))
		{
			_DecSuppress(button);
		}

		if (route.PressedButtons.Add(button))
		{
			_IncPress(button);
		}
	}

	internal void OnRelease(MacroRouteState route, OutputButtonStateIndex button)
	{
		if (route.PressedButtons.Remove(button))
		{
			_DecPress(button);
		}

		if (route.ReleasedButtons.Add(button))
		{
			_IncSuppress(button);
		}
	}

	/// <summary>A macro was stopped: nothing that it pressed stays down.</summary>
	internal void LetGo(MacroRouteState route)
	{
		ReleaseAllForRoute(route);
		Inputs?.ReleaseAllOf(route);
	}

	internal void ReleaseAllForRoute(MacroRouteState route)
	{
		foreach (var button in route.PressedButtons)
		{
			_DecPress(button);
		}

		route.PressedButtons.Clear();

		foreach (var button in route.ReleasedButtons)
		{
			_DecSuppress(button);
		}

		route.ReleasedButtons.Clear();
	}

	public void Dispose()
	{
		foreach (var route in _Routes)
		{
			route.Dispose();
		}
		foreach (var hook in _LayerHooks)
		{
			hook?.Dispose();
		}

		while (_SessionPool.Count > 0)
		{
			_SessionPool.Pop().Dispose();
		}

		_SessionPool.Dispose();
	}
}

internal enum TriggerKind
{
	OnPress,
	OnRelease,
}

internal enum SessionStepResult
{
	Finished,
	Waiting,
}

internal sealed partial class MacroRouteState : IDisposable
{
	private readonly MacroEngine _Engine;
	private readonly long _Frequency;
	private readonly ImmutableArray<IRuntimeMacroAction> _OnRelease;

	public MacroRouteState(
		MacroEngine engine,
		ButtonMacroRoute route,
		ButtonSourceSlot source,
		long frequency)
		: this(engine, route, route.OnPress, route.OnRelease, source, frequency)
	{
	}

	public MacroRouteState(MacroEngine engine, LayerLifecycleActions actions, long frequency)
		: this(engine, null, actions.OnActivated, actions.OnDeactivated, default, frequency)
	{
	}

	private MacroRouteState(
		MacroEngine engine,
		ButtonMacroRoute? route,
		ImmutableArray<IMacroAction> onPress,
		ImmutableArray<IMacroAction> onRelease,
		ButtonSourceSlot source,
		long frequency)
	{
		_Engine = engine;
		Route = route;
		Source = source;
		_Frequency = frequency;

		_Repeat = route?.Repeat ?? MacroRepeat.Once;
		if (_Repeat is { Kind: MacroRepeatKind.Times, Count: < 1 })
		{
			throw new InvalidOperationException($"A macro can't run {_Repeat.Count} times. Once is the least.");
		}

		_Times = engine.RuntimeContext.Follow(_Repeat.Follows);
		_Parts = CreateParts(onPress, out _StartOverTicks);
		_OnRelease = CreateRuntimeActions(onRelease);

		// A route can press/release at most the distinct output buttons its
		// actions can ever touch. Pre-size both sets to that bound so their
		// backing is allocated here at build time, never lazily on the first
		// macro fire inside the per-frame hot path. A step of the user's own that
		// presses more than it names allocates once, when they grow.
		MaxButtons = Math.Max(1, CountDistinctOutputs(onPress, onRelease));
		PressedButtons = new(MaxButtons);
		ReleasedButtons = new(MaxButtons);
	}

	private static int CountDistinctOutputs(ImmutableArray<IMacroAction> onPress, ImmutableArray<IMacroAction> onRelease)
	{
		using var outputs = new PooledSet<OutputButtonBinding>();
		FillOutputs(onPress, outputs);
		FillOutputs(onRelease, outputs);
		using var targets = new PooledSet<ButtonTarget>();
		foreach (var action in (onPress.IsDefault ? [] : onPress).Concat(onRelease.IsDefault ? [] : onRelease))
		{
			action.FillTargets(targets);
		}

		// One that is named in both ways counts twice, which only makes room for one more.
		return outputs.Count + targets.Count;

		static void FillOutputs(ImmutableArray<IMacroAction> actions, ICollection<OutputButtonBinding> sink)
		{
			if (actions.IsDefaultOrEmpty)
			{
				return;
			}

			foreach (var action in actions)
			{
				action.FillOutputs(sink);
			}
		}
	}

	private ImmutableArray<IRuntimeMacroAction> CreateRuntimeActions(ImmutableArray<IMacroAction> actions, bool isPress = false)
	{
		if (actions.IsDefaultOrEmpty)
		{
			return [];
		}
		using var list = new PooledList<IRuntimeMacroAction>(actions.Length);
		foreach (var macroAction in actions)
		{
			list.Add(isPress && macroAction is Macros.ReleaseWaitAction ? new ReleaseWait(this) : macroAction.CreateRuntimeAction(_Engine.RuntimeContext));
		}

		return [..list.Span];
	}

	public ButtonMacroRoute? Route { get; }
	/// <summary>Trigger button of <see cref="Route"/>; unused by layer hooks.</summary>
	public ButtonSourceSlot Source { get; }
	public bool WasPressedLastFrame;

	/// <summary>
	/// Presses and releases that wait for the steps to be through. Rented for as many as can wait, so it never grows
	/// inside a frame: each press with its release, and the release of the press that runs.
	/// </summary>
	public PooledQueue<TriggerKind> Pending { get; } = new(2 * ButtonMacroRoute.MaxWaitingPresses + 1);

	/// <summary>How many of <see cref="Pending"/> are presses.</summary>
	private int _WaitingPresses;

	/// <summary>The last press was dropped, so its release is none either.</summary>
	private bool _DropsRelease;

	/// <summary>How many output buttons its actions name.</summary>
	public int MaxButtons { get; }

	/// <summary>Buttons this route currently asserts via <c>Press</c>.</summary>
	public PooledSet<OutputButtonStateIndex> PressedButtons { get; }

	/// <summary>Buttons this route currently force-releases via <c>Release</c>.</summary>
	public PooledSet<OutputButtonStateIndex> ReleasedButtons { get; }

	public MacroSession? Running { get; private set; }
	public long? NextDeadlineTicks { get; private set; }

	[MethodImpl(MethodImplOptions.AggressiveOptimization)]
	public void Step(InputFrame? frame, long now)
	{
		// While the trigger's device is unavailable the edge state is held, not released.
		if (Route is not null && frame is not null && frame.IsButtonAvailable(Source))
		{
			var isPressed = frame.IsButtonPressed(Source);
			if (isPressed && !WasPressedLastFrame)
			{
				HandleTrigger(TriggerKind.OnPress);
			}
			else if (!isPressed && WasPressedLastFrame)
			{
				HandleTrigger(TriggerKind.OnRelease);
			}

			WasPressedLastFrame = isPressed;
		}

		while (true)
		{
			if (Running is null && !StartNext(now))
			{
				break;
			}

			if (Running!.Step(now) is SessionStepResult.Waiting)
			{
				break;
			}

			FinishSession();
			if (_IsPressing)
			{
				FinishPass(now);
			}
		}

		if (!IsBusy && KeepsOthersWaiting)
		{
			_Engine.LetOthersGo(this);
		}

		NextDeadlineTicks = Running is { RunsAgainNextFrame: true } ? now + _Engine.NextFrameTicks : Running?.NextStepDeadline ?? _RepeatsAt;
	}

	/// <returns>Whether steps run now.</returns>
	private bool StartNext(long now)
	{
		if (_RepeatsAt is not { } at)
		{
			return Pending.Count > 0 && StartFromQueue(now);
		}

		if (!GoesOn())
		{
			EndPress(now);
			return StartFromQueue(now);
		}

		if (now < at)
		{
			return false;
		}

		_RepeatsAt = null;
		_TimesLeft--;
		Start(_Pressing);
		return true;
	}

	private void Start(ImmutableArray<IRuntimeMacroAction> actions)
	{
		Running = _Engine.RentSession();
		Running.Reset(this, actions);
	}

	public void Trigger(TriggerKind kind) => HandleTrigger(kind);

	private void HandleTrigger(TriggerKind kind)
	{
		// The first one after the press is its own. Before the press has its turn, the release waits behind it.
		_IsLetGo |= kind is TriggerKind.OnRelease && _IsPressing;
		if (_Repeat.Kind == MacroRepeatKind.UntilPressedAgain)
		{
			if (kind is TriggerKind.OnPress)
			{
				SwitchOnOrOff();
			}

			return;
		}

		switch (Route?.Reentry ?? ButtonMacroRoute.DefaultReentry)
		{
			case MacroReentry.QueueUntilDone:
				if (kind is TriggerKind.OnPress)
				{
					_DropsRelease = _WaitingPresses == ButtonMacroRoute.MaxWaitingPresses;
					if (_DropsRelease)
					{
						return;
					}

					_WaitingPresses++;
				}
				else if (_DropsRelease)
				{
					_DropsRelease = false;
					return;
				}

				Pending.Enqueue(kind);
				return;
			case MacroReentry.DropIfBusy:
				DropIfBusy(kind);
				return;
			case MacroReentry.CancelAndRestart:
				CancelAndRestart(kind);
				return;
		}
	}

	/// <returns>Whether something in it had steps, which run now.</returns>
	private bool StartFromQueue(long now)
	{
		while (Pending.TryPeek(out var kind))
		{
			if (kind is TriggerKind.OnPress && Route is not null && _Engine.MustWait(this))
			{
				return false;
			}

			Pending.Dequeue();
			if (kind is TriggerKind.OnRelease)
			{
				if (_OnRelease.IsEmpty)
				{
					continue;
				}

				Start(_OnRelease);
				return true;
			}

			if (_WaitingPresses > 0)
			{
				_WaitingPresses--;
			}

			if (BeginPress(now))
			{
				Start(_Pressing);
				return true;
			}
		}

		return false;
	}

	private void FinishSession()
	{
		if (Running is null)
		{
			return;
		}

		// Normal completion leaves the route's outstanding presses + suppressions
		// in place so a macro like [Press(X)] holds X across its end. Cancellation
		// paths (CancelAndRestart, engine dispose) DO release — see those call sites.
		_Engine.ReturnSession(Running);
		Running = null;
	}

	/// <summary>Ends it where it is. The place in a chain stays.</summary>
	public void Cancel()
	{
		StopSteps();
		_IsOn = false;
		if (KeepsOthersWaiting)
		{
			_Engine.LetOthersGo(this);
		}

		Pending.Clear();
		_WaitingPresses = 0;
		_DropsRelease = false;
		_Engine.LetGo(this);
		WasPressedLastFrame = false;
		NextDeadlineTicks = null;
	}

	public void Dispose()
	{
		if (Running is not null)
		{
			_Engine.ReturnSession(Running);
			Running = null;
		}

		_Engine.ReleaseAllForRoute(this);
		PressedButtons.Dispose();
		ReleasedButtons.Dispose();
		Pending.Dispose();
	}
}

internal sealed class MacroSession : IDisposable, IMacroOutputSink
{
	private readonly MacroEngine _Engine;
	private readonly PooledStack<MacroFrame> _CallStack = new(4);
	private readonly PooledStack<MacroFrame> _FrameFreePool = new(4);
	private readonly MacroContext _Ctx;
	private MacroRouteState? _Route;

	/// <summary>The step that it waits for.</summary>
	private IRuntimeMacroAction? _WaitsFor;

	public long? NextStepDeadline { get; private set; }

	/// <summary>
	/// The current step wants every frame. Not a <see cref="NextStepDeadline"/>, because that would keep
	/// it from the frames that an input causes earlier.
	/// </summary>
	public bool RunsAgainNextFrame { get; private set; }

	public MacroSession(MacroEngine engine, long frequency)
	{
		_Engine = engine;
		_Ctx = new(this, frequency);
		// Pre-seed one MacroFrame so the very first Reset (which pushes one frame
		// per current macro semantics) never has to allocate. Nested macros that
		// push deeper would still allocate the extra frames on first nesting.
		_FrameFreePool.Push(new());
	}

	public void Reset(MacroRouteState route, ImmutableArray<IRuntimeMacroAction> actions)
	{
		_Route = route;
		NextStepDeadline = null;
		RunsAgainNextFrame = false;
		PushFrame(actions);
	}

	/// <summary>
	/// Returns the session to its idle state — frames go back to the per-session
	/// free pool, the route binding is cleared — so the next <see cref="Reset"/>
	/// reuses the same instance without allocating.
	/// </summary>
	public void Recycle()
	{
		// Only set if it was stopped in the middle.
		(_WaitsFor as ICancellableRuntimeMacroAction)?.Cancel();
		_WaitsFor = null;
		while (_CallStack.Count > 0)
		{
			_FrameFreePool.Push(_CallStack.Pop());
		}

		_Route = null;
		NextStepDeadline = null;
	}

	void IMacroOutputSink.Press(OutputButtonStateIndex button) => _Engine.OnPress(_Route!, button);
	void IMacroOutputSink.Release(OutputButtonStateIndex button) => _Engine.OnRelease(_Route!, button);

	public SessionStepResult Step(long now)
	{
		if (NextStepDeadline is { } deadline && now < deadline)
		{
			return SessionStepResult.Waiting;
		}

		NextStepDeadline = null;
		RunsAgainNextFrame = false;
		_WaitsFor = null;
		if (_Engine.Inputs is not { } inputs)
		{
			return StepActions(now);
		}

		inputs.Acting = _Route;
		try
		{
			return StepActions(now);
		}
		finally
		{
			// A simulated step goes on with the same runtime after an error in own code.
			inputs.Acting = null;
		}
	}

	private SessionStepResult StepActions(long now)
	{
		while (true)
		{
			if (_CallStack.Count == 0)
			{
				return SessionStepResult.Finished;
			}

			var frame = _CallStack.Peek();
			if (frame.Cursor >= frame.Actions.Length)
			{
				_FrameFreePool.Push(_CallStack.Pop());
				continue;
			}

			var action = frame.Actions[frame.Cursor];
			_Ctx.Refresh(now);
			var status = action.Step(_Ctx);

			switch (status.Kind)
			{
				case MacroStatusKind.Done:
					frame.Cursor++;
					continue;
				case MacroStatusKind.RunAgainNextFrame:
					RunsAgainNextFrame = action is not MacroRouteState.ReleaseWait;
					_WaitsFor = action;
					return SessionStepResult.Waiting;
				case MacroStatusKind.WaitUntil:
					frame.Cursor++;
					NextStepDeadline = status.DeadlineTicks;
					_WaitsFor = action;
					return SessionStepResult.Waiting;
			}
		}
	}

	private void PushFrame(ImmutableArray<IRuntimeMacroAction> actions)
	{
		MacroFrame frame;
		if (_FrameFreePool.Count > 0)
		{
			frame = _FrameFreePool.Pop();
		}
		else
		{
			frame = new();
		}

		frame.Actions = actions;
		frame.Cursor = 0;
		_CallStack.Push(frame);
	}

	public void Dispose()
	{
		_CallStack.Dispose();
		_FrameFreePool.Dispose();
	}
}

internal sealed class MacroFrame
{
	public ImmutableArray<IRuntimeMacroAction> Actions;
	public int Cursor;
}
