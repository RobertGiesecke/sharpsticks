using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Answers questions about the custom types in this program, and keeps the modifiers, computed inputs and macro
/// steps that the editor has open, until the input ends. Opens no device.
/// </summary>
/// <remarks>
/// One thread reads, so that a question can be cancelled, and another one runs all of the user's code, one
/// question after the other: a modifier isn't made for several threads.
/// </remarks>
internal sealed class HostProxyServer
{
	private const int MaxFrames = 30;

	private readonly Stream _Output;
	private readonly Func<CustomKinds> _Load;
	private readonly Lock _Writing = new();
	private readonly BlockingCollection<HostRequest> _Questions = [];
	private readonly Dictionary<long, SimulatedPart> _Instances = [];

	/// <summary>By the id of the question. Those that wait and the one that is worked on.</summary>
	private readonly ConcurrentDictionary<long, CancellationTokenSource> _Open = [];

	/// <summary>Whose code runs, also on threads that this code has started.</summary>
	private readonly AsyncLocal<long?> _Running = new();

	private readonly LogWriter _Log;
	private CustomKinds? _Kinds;

	private HostProxyServer(Stream output, Func<CustomKinds> load)
	{
		(_Output, _Load) = (output, load);
		_Log = new(text => Send(new() { Event = HostMessage.Log, Instance = _Running.Value, Text = text }));
	}

	/// <param name="requests">The app's questions.</param>
	/// <param name="output">Gets the answers and events.</param>
	/// <param name="load">Gives the custom types. Called with the first question, where an exception still becomes an answer.</param>
	/// <param name="redirectConsole">Makes what the user's code writes go to the given writer.</param>
	/// <returns>The exit code.</returns>
	public static int Run(TextReader requests, Stream output, Func<CustomKinds> load, Action<TextWriter>? redirectConsole = null)
	{
		var server = new HostProxyServer(output, load);
		redirectConsole?.Invoke(server._Log);
		// In the background: code that hangs mustn't keep the program alive when the app is gone.
		new Thread(server.Work) { IsBackground = true, Name = "Custom code" }.Start();
		while (requests.ReadLine() is { } line)
		{
			var request = JsonSerializer.Deserialize(line, HostWireContext.Default.HostRequest)!;
			if (request.Type == HostRequest.Cancel)
			{
				if (server._Open.TryGetValue(request.Target, out var target))
				{
					target.Cancel();
				}

				continue;
			}

			server._Open[request.Id] = new();
			server._Questions.Add(request);
		}

		server._Questions.CompleteAdding();
		return 0;
	}

	private void Work()
	{
		try
		{
			Send(new() { Event = HostMessage.Ready });
			foreach (var request in _Questions.GetConsumingEnumerable())
			{
				var answer = Answer(request, _Open[request.Id].Token);
				_Log.EndLine();
				_Running.Value = null;
				_Open.TryRemove(request.Id, out _);
				Send(answer with { Id = request.Id });
			}
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException)
		{
			// The app is gone.
		}
	}

	private void Send(HostMessage message)
	{
		byte[] line = [..JsonSerializer.SerializeToUtf8Bytes(message, HostWireContext.Default.HostMessage), (byte)'\n'];
		lock (_Writing)
		{
			_Output.Write(line);
			_Output.Flush();
		}
	}

	private HostMessage Answer(HostRequest request, CancellationToken cancellation)
	{
		_Running.Value = request.Instance == 0 ? null : request.Instance;
		try
		{
			cancellation.ThrowIfCancellationRequested();
			return Answer(request, _Kinds ??= _Load(), cancellation);
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			// Nobody reads it.
			return new();
		}
		catch (ProfileException exception)
		{
			return new() { Problems = HostProblem.From(exception.Problems) };
		}
		// It is code of the user, so it can be anything, and the next question may still work.
		catch (Exception exception)
		{
			var failure = Describe(exception);
			if (request.Instance != 0)
			{
				// It may have stopped half-way, so nothing it says from now on would mean anything.
				Remove(request.Instance);
				_Log.EndLine();
				Send(new() { Event = HostMessage.Died, Instance = request.Instance, Failure = failure });
			}

			return new() { Failure = failure };
		}
	}

	private HostMessage Answer(HostRequest request, CustomKinds kinds, CancellationToken cancellation)
	{
		switch (request.Type)
		{
			case HostRequest.Kinds:
				using (var stream = new MemoryStream())
				{
					using (var writer = new Utf8JsonWriter(stream))
					{
						kinds.WriteSchemas(writer);
					}

					using var json = JsonDocument.Parse(stream.ToArray());
					return new() { Kinds = json.RootElement.Clone() };
				}

			case HostRequest.Validate:
				return new() { Problems = HostProblem.From(ProfileValidator.Validate(Profile(request), kinds)) };
			case HostRequest.Open:
				Remove(request.Instance);
				var opened = SimulatedPart.Open(Profile(request), kinds);
				_Instances.Add(request.Instance, opened);
				return new() { IsContinuous = opened.IsContinuous };
			case HostRequest.Step:
				var step = Instance(request).Step(new()
				{
					Value = request.Value, Run = request.Run, Settings = request.Settings ?? ImmutableSortedDictionary<string, double>.Empty,
				}, request.ElapsedMs);
				return new()
				{
					Output = step.Output, Blend = step.Blend, IsRunning = step.IsRunning, WaitMs = step.WaitMs,
					Sent = step.Sent.IsDefaultOrEmpty ? null : MacroActionJson.ToElement(step.Sent),
				};
			case HostRequest.Sweep:
				return new() { Outputs = ((SimulatedModifier)Instance(request)).Sweep(request.From, request.To, request.Points, cancellation) };
			case HostRequest.Set:
				var changed = Instance(request);
				var state = changed.Set(Profile(request));
				return new() { State = state, IsContinuous = changed.IsContinuous };
			case HostRequest.Close:
				Remove(request.Instance);
				return new();
			default:
				throw new NotSupportedException($"There is no question '{request.Type}'.");
		}
	}

	private SimulatedPart Instance(HostRequest request) =>
		_Instances.GetValueOrDefault(request.Instance) ?? throw new InvalidOperationException("It isn't open.");

	private void Remove(long instance)
	{
		if (_Instances.Remove(instance, out var part))
		{
			part.Dispose();
		}
	}

	private static LoadedProfile Profile(HostRequest request) =>
		LoadedProfile.FromDocument(ProfileJson.Parse(request.Document!.Value.GetRawText()));

	private static HostFailure Describe(Exception exception)
	{
		// What these two wrap is what the user's code has thrown.
		while (exception is TargetInvocationException or TypeInitializationException && exception.InnerException is { } inner)
		{
			exception = inner;
		}

		return new()
		{
			Type = exception.GetType().FullName ?? exception.GetType().Name,
			Message = exception.Message,
			Frames =
			[
				..new StackTrace(exception, fNeedFileInfo: true).GetFrames()
					.Where(static frame => frame.GetFileName() is not null)
					.Take(MaxFrames)
					.Select(static frame => new HostFrame { File = frame.GetFileName()!, Line = frame.GetFileLineNumber() }),
			],
		};
	}

	/// <summary>Sends each line that is written to it.</summary>
	private sealed class LogWriter(Action<string> send) : TextWriter
	{
		private const int MaxLength = 2000;
		private readonly StringBuilder _Line = new();
		private readonly Lock _Gate = new();

		public override Encoding Encoding => Encoding.UTF8;

		public override void Write(char value)
		{
			lock (_Gate)
			{
				Add(value);
			}
		}

		public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));
		public override void Write(string? value) => Write(value.AsSpan());

		public override void Write(ReadOnlySpan<char> buffer)
		{
			lock (_Gate)
			{
				foreach (var letter in buffer)
				{
					Add(letter);
				}
			}
		}

		// In one piece, so that lines of several threads don't mix.
		public override void WriteLine(string? value) => Write($"{value}\n");
		public override void WriteLine(ReadOnlySpan<char> buffer) => Write($"{buffer}\n");

		/// <summary>Sends what was written without the end of a line.</summary>
		public void EndLine()
		{
			lock (_Gate)
			{
				if (_Line.Length > 0)
				{
					Add('\n');
				}
			}
		}

		private void Add(char letter)
		{
			if (letter == '\n')
			{
				var text = _Line.ToString();
				_Line.Clear();
				send(text);
			}
			else if (letter != '\r' && _Line.Length < MaxLength)
			{
				_Line.Append(letter);
			}
		}
	}
}
