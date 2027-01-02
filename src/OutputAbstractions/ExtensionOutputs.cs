using System.Runtime.ExceptionServices;

namespace SharpSticks.OutputAbstractions;

/// <summary>The outputs that were written outside of the library. A runtime without any has none of these.</summary>
/// <param name="opens">False for a runtime that only shows values: their devices must not be touched then.</param>
/// <param name="connections">Whoever has made them closes them, after this.</param>
/// <param name="settings">What they can follow, or null.</param>
internal sealed class ExtensionOutputs(bool opens, OpenConnections connections, SettingsSource? settings = null) : IDisposable, IOutputSinkContext
{
	private readonly List<ExtensionOutput> _Outputs = [];

	TClient IOutputSinkContext.Open<TClient>(Connection<TClient> connection) => connections.Open(connection);

	FollowedSettings<T> IOutputSinkContext.Follow<T>(T? chosen) where T : class
	{
		var followed = new FollowedSettings<T>(chosen);
		settings?.Add(followed);
		return followed;
	}

	public IButtonStateSink Open(ButtonTarget target, IButtonSinkContext context)
	{
		if (!opens)
		{
			return NoSink.Instance;
		}

		var sink = new ButtonOutput(target, target.CreateRuntimeSink(context));
		_Outputs.Add(sink);
		return sink;
	}

	/// <returns>Null if it must not be opened.</returns>
	public ValueOutput? Open(OutputRules rules)
	{
		if (!opens)
		{
			return null;
		}

		var output = new ValueOutput(rules.Of, rules.Open(this));
		_Outputs.Add(output);
		return output;
	}

	/// <summary>One that isn't part of the setup. Whoever opens it closes it, and its connections with it.</summary>
	public static ValueOutput OpenAlone(OutputRules rules)
	{
		var connections = new OpenConnections();
		try
		{
			return new(rules.Of, rules.Open(new ExtensionOutputs(opens: true, connections)), connections);
		}
		catch
		{
			connections.Dispose();
			throw;
		}
	}

	/// <summary>Those that can say why they don't work, with their targets.</summary>
	public IEnumerable<(object Part, IReportsProblem Reporter)> Reporters =>
		from output in _Outputs where output.Sink is IReportsProblem select (output.Target, (IReportsProblem)output.Sink);

	/// <summary>Until <see cref="Write"/>, only remembers what is wanted. So the runtime before this one can let go of the rest first.</summary>
	public void HoldBack()
	{
		foreach (var output in _Outputs)
		{
			output.IsHeldBack = true;
		}
	}

	public void Write()
	{
		foreach (var output in _Outputs)
		{
			output.IsHeldBack = false;
		}
	}

	/// <summary>Lets go of everything. The outputs stay open.</summary>
	public void ReleaseAll() => ForEach(static output => output.Release());

	/// <summary>The next runtime has taken over what is still on, so <see cref="Dispose"/> leaves it alone.</summary>
	public void HandOver()
	{
		foreach (var output in _Outputs)
		{
			output.HandOver();
		}
	}

	/// <summary>Lets go of everything, and closes the outputs.</summary>
	public void Dispose() => ForEach(static output => output.Dispose());

	/// <summary>One that fails must not keep the others from it.</summary>
	private void ForEach(Action<ExtensionOutput> action)
	{
		Exception? first = null;
		foreach (var output in _Outputs)
		{
			try
			{
				action(output);
			}
			catch (Exception exception)
			{
				first ??= exception;
			}
		}

		if (first is not null)
		{
			ExceptionDispatchInfo.Throw(first);
		}
	}

	/// <summary>Writes only what changes, and nothing while it is held back.</summary>
	/// <param name="target">What it is in the setup.</param>
	/// <param name="sink">What the class of somebody else has made.</param>
	/// <param name="own">Closed after it.</param>
	internal abstract class ExtensionOutput(object target, object sink, IDisposable? own = null) : IDisposable
	{
		/// <summary>Nothing is pressed or shown.</summary>
		protected const int Off = -1;

		/// <summary>Something else than what is wanted, so that it is written again.</summary>
		private const int Unknown = -2;

		private int _Wanted = Off;
		private int _Written = Off;
		private bool _IsClosed;

		public object Target => target;
		public object Sink => sink;

		public bool IsHeldBack
		{
			get;
			set
			{
				field = value;
				Write();
			}
		}

		protected void Want(int state)
		{
			_Wanted = state;
			Write();
		}

		/// <summary>For a state that stands for something else than before.</summary>
		protected void WantAnew(int state)
		{
			if (_Written == state)
			{
				_Written = Unknown;
			}

			Want(state);
		}

		public virtual void Release()
		{
			// Also what was never written: it isn't wanted anymore.
			_Wanted = Off;
			IsHeldBack = false;
		}

		public void HandOver() => _Wanted = _Written = Off;

		public void Dispose()
		{
			if (_IsClosed)
			{
				return;
			}

			_IsClosed = true;
			using (own)
			using (sink as IDisposable)
			{
				Release();
			}
		}

		private void Write()
		{
			if (!IsHeldBack && _Written != _Wanted)
			{
				_Written = _Wanted;
				Write(_Wanted);
			}
		}

		protected abstract void Write(int state);
	}

	private sealed class ButtonOutput(ButtonTarget target, IButtonStateSink sink) : ExtensionOutput(target, sink), IButtonStateSink
	{
		public void SetButtonState(bool pressed) => Want(pressed ? 1 : Off);

		protected override void Write(int state) => sink.SetButtonState(state != Off);
	}

	internal sealed class ValueOutput(OutputTarget target, RuntimeOutput output, IDisposable? own = null) : ExtensionOutput(target, output.Sink, own)
	{
		private const int Tested = int.MaxValue;

		private OutputRules? _Test;

		/// <summary>Where the axis of the rule is. Null for a rule without one.</summary>
		private AxisPlace? _At;

		/// <param name="rule">The one that counts now, or -1.</param>
		/// <param name="at">Where its axis is. Null if it has none.</param>
		public void Show(int rule, AxisPlace? at)
		{
			if (_Test is not null)
			{
				return;
			}

			_At = at;
			if (at is null)
			{
				Want(rule);
			}
			else
			{
				// It knows by itself whether that changes anything.
				WantAnew(rule);
			}
		}

		/// <summary>Shows a value instead of what the rules say.</summary>
		/// <param name="shown">Its first value.</param>
		public void Test(OutputRules shown)
		{
			_Test = shown;
			WantAnew(Tested);
		}

		/// <summary>The rules count again, from the next <see cref="Show"/> on. Until then it stays as it is, so that nothing goes off in between.</summary>
		public void EndTest() => _Test = null;

		public override void Release()
		{
			_Test = null;
			base.Release();
		}

		protected override void Write(int state)
		{
			if (state == Off)
			{
				output.Release();
			}
			else if (state == Tested)
			{
				output.SetFirstOf(_Test!);
			}
			else if (_At is { } at)
			{
				output.SetAlong(state, at);
			}
			else
			{
				output.Set(state);
			}
		}
	}

	private sealed class NoSink : IButtonStateSink
	{
		public static readonly NoSink Instance = new();

		public void SetButtonState(bool pressed)
		{
		}
	}
}
