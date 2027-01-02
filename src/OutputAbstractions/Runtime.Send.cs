namespace SharpSticks.OutputAbstractions;

/// <summary>A button, a direction of a hat or an axis of an output device.</summary>
public union SentControl(OutputButtonBinding, OutputHatBinding, OutputAxisBinding);

/// <summary>
/// One control of an output device that is to be used in a while as if somebody pressed it, so that a game that has the focus by then can
/// be told what it is for.
/// </summary>
public sealed record SentOutput
{
	/// <summary>How long a button or a hat is pressed, and how long it is at rest before the next time. An axis is at each of its ends for half of it.</summary>
	public static readonly TimeSpan Duration = TimeSpan.FromSeconds(1);

	/// <summary>On a device that the setup uses.</summary>
	public required SentControl Control { get; init; }

	/// <summary>The time to bring the game to the front. Everything works as always until then.</summary>
	public TimeSpan After { get; init; } = TimeSpan.FromSeconds(3);

	/// <summary>Some games want to see it more than once.</summary>
	public int Times { get; init; } = 1;
}

/// <summary>A runtime that can use one of its outputs by itself, to bind it in a game.</summary>
public interface ISendingRuntime
{
	/// <summary>
	/// Presses a button or a direction of a hat in a while, or moves an axis to both of its ends. All other outputs stand still from its
	/// first press to its last, so that the game sees nothing else move, and the routes go on afterwards with what is held then. A macro
	/// that is running waits that long. Only one is sent at a time: a new one takes the place of the one before. From any thread.
	/// </summary>
	/// <param name="order">Null ends it.</param>
	/// <returns>False if the runtime has ended, or if it doesn't have the output device, or not now.</returns>
	/// <remarks>While the runtime is paused, it waits. If the pause is still there ten seconds after its time, it isn't sent anymore.</remarks>
	bool Send(SentOutput? order);
}

// The order comes in the same way as a new device. While there is none, a frame looks once whether there is one.
public sealed partial class Runtime<TInputDevice, TOutputDevice> : ISendingRuntime
{
	private enum SendStep
	{
		/// <summary>The routes still work.</summary>
		CountsDown,

		/// <summary>Let go, until the next press.</summary>
		IsUp,

		IsDown,

		/// <summary>An axis at its second end.</summary>
		IsAtOtherEnd,
	}

	private sealed class SendState
	{
		public required SentControl Control { get; init; }
		public required TOutputDevice Device { get; init; }

		/// <summary>When the next step is.</summary>
		public required long NextTicks { get; set; }

		public required int TimesLeft { get; set; }
		public SendStep Step { get; set; }

		/// <summary>No frame has run since.</summary>
		public long HeldSince { get; set; }

		public bool IsHolding => Step != SendStep.CountsDown;
	}

	private const int SendExpiresSeconds = 10;

	/// <summary>Only changed on the frame loop, or while that doesn't run.</summary>
	private SendState? _Send;

	private SendState? _NextSend;
	private bool _HasNextSend;

	/// <inheritdoc/>
	public bool Send(SentOutput? order)
	{
		// The same gate as for a test, because both end together.
		lock (_TestGate)
		{
			if (_TakesNoTest)
			{
				return false;
			}

			SendState? next = null;
			if (order is not null)
			{
				var deviceId = order.Control switch
				{
					OutputButtonBinding button => button.OutputDeviceId,
					OutputHatBinding hat => hat.OutputDeviceId,
					OutputAxisBinding axis => axis.OutputDeviceId,
				};
				if (!_OutputDevicesById.TryGetValue(deviceId, out var device) || device.IsReleased)
				{
					return false;
				}

				next = new()
				{
					Control = order.Control, Device = device, TimesLeft = Math.Max(1, order.Times), NextTicks = _Time.GetTimestamp() + Ticks(order.After),
				};
			}

			_NextSend = next;
			Volatile.Write(ref _HasNextSend, true);
			lock (_PendingDevicesGate)
			{
				Volatile.Write(ref _HasPendingDevices, true);
			}

			_DevicesChanged.Set();
			return true;
		}
	}

	private long Ticks(TimeSpan time) => (long)(time.TotalSeconds * _Time.Frequency);

	/// <summary>On the frame loop.</summary>
	private void ApplyNextSend()
	{
		var heldSince = InterruptSend();
		lock (_TestGate)
		{
			(_Send, _NextSend, _HasNextSend) = (_NextSend, null, false);
		}

		if (heldSince is { } since)
		{
			GoOnSince(since);
		}
	}

	/// <summary>Before a frame, only while something is sent.</summary>
	/// <returns>Whether the outputs stand still, so that there is no frame.</returns>
	private bool HoldForSend(SendState send)
	{
		if (send.IsHolding && Volatile.Read(ref _HasNextSend))
		{
			ApplyNextSend();
			return false;
		}

		var now = _Time.GetTimestamp();
		if (now < send.NextTicks)
		{
			return send.IsHolding;
		}

		try
		{
			return StepSend(send, now);
		}
		// The device refuses it. That is no reason to end everything else.
		catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException)
		{
			Console.Error.WriteLine($"{Describe(send.Control)} can't be sent: {exception.Message}");
			_Send = null;
			if (send.IsHolding)
			{
				GoOnSince(send.HeldSince);
			}

			return false;
		}
	}

	private bool StepSend(SendState send, long now)
	{
		var duration = Ticks(SentOutput.Duration);
		switch (send.Step)
		{
			case SendStep.CountsDown when send.Device.IsReleased || now - send.NextTicks > SendExpiresSeconds * _Time.Frequency:
				_Send = null;
				return false;
			case SendStep.CountsDown:
				send.HeldSince = now;
				if (IsHeldByRoutes(send))
				{
					// The game only sees it go down if it is up before.
					LetGo(send);
					send.Step = SendStep.IsUp;
					break;
				}

				goto case SendStep.IsUp;
			case SendStep.IsUp:
				send.Step = SendStep.IsDown;
				switch (send.Control)
				{
					case OutputButtonBinding button:
						send.Device.SetButtonState(button.ButtonNumber, true);
						break;
					case OutputHatBinding hat:
						send.Device.SetHatState(hat.HatNumber, hat.Direction);
						break;
					case OutputAxisBinding axis:
						send.Device.SetAxisValue(axis.Axis, 1);
						duration /= 2;
						break;
				}

				break;
			case SendStep.IsDown when send.Control is OutputAxisBinding axis:
				send.Step = SendStep.IsAtOtherEnd;
				send.Device.SetAxisValue(axis.Axis, -1);
				duration /= 2;
				break;
			default:
				if (--send.TimesLeft == 0)
				{
					InterruptSend();
					GoOnSince(send.HeldSince);
					return false;
				}

				LetGo(send);
				send.Step = SendStep.IsUp;
				break;
		}

		send.NextTicks = now + duration;
		return true;
	}

	private bool IsHeldByRoutes(SendState send) => send.Control switch
	{
		OutputButtonBinding button => TryGetTargetStateIndex(button) is { } index && _OutputButtonStates[index.Value].LastApplied,
		OutputHatBinding hat => FindHat(hat.OutputDeviceId, hat.HatNumber)?.Direction is not null,
		_ => false,
	};

	private static void LetGo(SendState send)
	{
		switch (send.Control)
		{
			case OutputButtonBinding button:
				send.Device.SetButtonState(button.ButtonNumber, false);
				break;
			case OutputHatBinding hat:
				send.Device.SetHatState(hat.HatNumber, null);
				break;
			case OutputAxisBinding axis:
				send.Device.SetAxisValue(axis.Axis, 0);
				break;
		}
	}

	/// <summary>Gives the output back to the routes, if something is being sent right now. One that still counts down goes on with that.</summary>
	/// <returns>Since when no frame has run because of it. Null if nothing was being sent.</returns>
	private long? InterruptSend()
	{
		if (_Send is not { IsHolding: true } send)
		{
			return null;
		}

		_Send = null;
		if (send.Device.IsReleased)
		{
			return send.HeldSince;
		}

		switch (send.Control)
		{
			case OutputButtonBinding button:
				send.Device.SetButtonState(button.ButtonNumber, IsHeldByRoutes(send));
				break;
			case OutputHatBinding binding when FindHat(binding.OutputDeviceId, binding.HatNumber) is { } hat:
				hat.Forget();
				hat.Write();
				break;
			case OutputAxisBinding axis when RestOf(axis) is { } position:
				send.Device.SetAxisValue(axis.Axis, position);
				break;
			case OutputHatBinding:
				LetGo(send);
				break;
		}

		return send.HeldSince;
	}

	/// <returns>Where the axis is without a route. Null if the next frame writes it.</returns>
	private double? RestOf(OutputAxisBinding axis)
	{
		var outputs = _LayerTable.AxisOutputs;
		for (var place = 0; place < outputs.Length; place++)
		{
			var route = _AxisRoutes[outputs[place]];
			if (route.OutputDevice.DeviceId != axis.OutputDeviceId || route.OutputAxis != axis.Axis)
			{
				continue;
			}

			var state = _ActiveSelection.Outputs[place];
			if (state.Route >= 0)
			{
				return _AxisAvailable[_AxisRoutes[state.Route].SourceSlot.Index] ? null : 0;
			}

			// Where an axis was that a layer keeps in its place isn't known here, so that one ends up in the middle too.
			return state.Rest.IsKept ? 0 : state.Rest.Position;
		}

		return 0;
	}

	/// <summary>While no frame runs: nothing is sent, and nothing waits to be.</summary>
	private void EndSend()
	{
		lock (_TestGate)
		{
			(_NextSend, _HasNextSend) = (null, false);
		}

		try
		{
			InterruptSend();
		}
		catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException)
		{
			Console.Error.WriteLine($"An output that was being sent can't be let go: {exception.Message}");
		}

		_Send = null;
	}

	private static string Describe(SentControl control) => control switch
	{
		OutputButtonBinding button => $"Button {button.ButtonNumber} of output device {button.OutputDeviceId}",
		OutputHatBinding hat => $"Hat {hat.HatNumber} of output device {hat.OutputDeviceId}",
		OutputAxisBinding axis => $"{axis.Axis.ToStringFast()} of output device {axis.OutputDeviceId}",
	};

	/// <summary>Rounded up, because the loop would spin for the rest of a millisecond otherwise.</summary>
	private int MillisecondsUntil(long ticks)
	{
		var remaining = ticks - _Time.GetTimestamp();
		return remaining <= 0 ? 0 : (int)Math.Min(int.MaxValue, (remaining * 1000 + _Time.Frequency - 1) / _Time.Frequency);
	}
}
