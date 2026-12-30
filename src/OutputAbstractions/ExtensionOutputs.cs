using System.Runtime.ExceptionServices;

namespace SharpSticks.OutputAbstractions;

/// <summary>The sinks of the targets that were written outside of the library. A runtime without any has none of these.</summary>
/// <param name="opens">False for a runtime that only shows values: their devices must not be touched then.</param>
internal sealed class ExtensionOutputs(bool opens) : IDisposable
{
	private readonly List<ExtensionSink> _Sinks = [];

	public IButtonStateSink Open(ButtonTarget target, IButtonSinkContext context)
	{
		if (!opens)
		{
			return NoSink.Instance;
		}

		var sink = new ExtensionSink(target, target.CreateRuntimeSink(context));
		_Sinks.Add(sink);
		return sink;
	}

	/// <summary>Those that can say why they don't work, with their targets.</summary>
	public IEnumerable<(object Part, IReportsProblem Reporter)> Reporters =>
		_Sinks.Where(static sink => sink.Reporter is not null).Select(static sink => ((object)sink.Target, sink.Reporter!));

	/// <summary>Until <see cref="Write"/>, only remembers what is pressed. So the runtime before this one can let go of the rest first.</summary>
	public void HoldBack()
	{
		foreach (var sink in _Sinks)
		{
			sink.IsHeldBack = true;
		}
	}

	public void Write()
	{
		foreach (var sink in _Sinks)
		{
			sink.IsHeldBack = false;
		}
	}

	/// <summary>Lets go of everything that is pressed. The sinks stay open.</summary>
	public void ReleaseAll() => ForEach(static sink => sink.Release());

	/// <summary>The next runtime holds what is still pressed, so <see cref="Dispose"/> leaves it alone.</summary>
	public void HandOver()
	{
		foreach (var sink in _Sinks)
		{
			sink.HandOver();
		}
	}

	/// <summary>Lets go of what is pressed, and closes the sinks.</summary>
	public void Dispose() => ForEach(static sink => sink.Dispose());

	/// <summary>One that fails must not keep the others from it.</summary>
	private void ForEach(Action<ExtensionSink> action)
	{
		Exception? first = null;
		foreach (var sink in _Sinks)
		{
			try
			{
				action(sink);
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

	private sealed class ExtensionSink(ButtonTarget target, IButtonStateSink inner) : IButtonStateSink, IDisposable
	{
		public ButtonTarget Target => target;
		public IReportsProblem? Reporter => inner as IReportsProblem;
		private bool _IsWanted;
		private bool _IsPressed;
		private bool _IsClosed;

		public bool IsHeldBack
		{
			get;
			set
			{
				field = value;
				Write();
			}
		}

		public void SetButtonState(bool pressed)
		{
			_IsWanted = pressed;
			Write();
		}

		public void Release()
		{
			// Also what was never written: it isn't wanted anymore.
			_IsWanted = false;
			IsHeldBack = false;
		}

		public void HandOver() => _IsWanted = _IsPressed = false;

		public void Dispose()
		{
			if (_IsClosed)
			{
				return;
			}

			_IsClosed = true;
			using (inner as IDisposable)
			{
				Release();
			}
		}

		private void Write()
		{
			if (!IsHeldBack && _IsPressed != _IsWanted)
			{
				_IsPressed = _IsWanted;
				inner.SetButtonState(_IsWanted);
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
