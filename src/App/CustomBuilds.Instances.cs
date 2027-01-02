using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// The modifiers, computed inputs and macro steps that live in the programs, and the change from one program to the next.
internal sealed partial class CustomBuilds
{
	/// <summary>Everything that lives in a program, by its number there. Guarded by the gate.</summary>
	private readonly Dictionary<long, Living> _Living = [];

	private long _LastNumber;

	public event Action<CustomOutput>? Wrote;

	/// <summary>One object in one program. The program that replaces it gets another one.</summary>
	private sealed class Living
	{
		public required RemoteModifier Owner { get; init; }
		public required Build Build { get; init; }
		public required HostProxy Proxy { get; init; }
		public required long Number { get; init; }
		public bool IsContinuous { get; set; }
		public ImmutableArray<string> Inputs { get; set; } = [];
		public ModifierFailure? Failure { get; set; }

		public void Take(HostMessage reply) => (IsContinuous, Inputs) = (reply.IsContinuous, reply.Inputs ?? []);
	}

	private HostProxy NewProxy(Build build, BuiltProgram built)
	{
		HostProxy? proxy = null;
		proxy = new(() => startProxy(built.Program))
		{
			Clock = AnswerClock,
			IsNeeded = () =>
			{
				lock (_Gate)
				{
					return _Living.Values.Any(living => living.Proxy == proxy && living.Failure is null);
				}
			},
			Told = message => Hear(build, message),
			Crashed = problem =>
			{
				Living[] all;
				lock (_Gate)
				{
					all = [.._Living.Values.Where(living => living.Proxy == proxy)];
				}

				foreach (var living in all)
				{
					Fail(living, new() { Code = problem.Code, Message = problem.Message });
				}
			},
		};
		return proxy;
	}

	private void Hear(Build build, HostMessage message)
	{
		Living? living = null;
		string[] profiles;
		lock (_Gate)
		{
			if (message.Instance is { } number)
			{
				_Living.TryGetValue(number, out living);
			}

			profiles = [.._Askers.Values.Where(asker => asker.Build == build).Select(static asker => asker.Profile.Document.Id).Distinct(StringComparer.OrdinalIgnoreCase)];
		}

		switch (message)
		{
			case { Event: HostMessage.Log, Text: { } text } when living is not null:
				living.Owner.Listener.Wrote(text);
				break;
			// Of one that was just closed: nobody shows it any more.
			case { Event: HostMessage.Log, Text: { } text } when message.Instance is null:
				Wrote?.Invoke(new() { ProfileIds = [..profiles], Text = text });
				break;
			case { Event: HostMessage.Died, Failure: { } failure } when living is not null:
				var place = failure.Frames.Select(frame => (File: HostBuilder.RelativeFile(frame.File, customRoot), frame.Line))
					// What a generator wrote isn't the user's either.
					.FirstOrDefault(static frame => frame.File?.Contains("/obj/", StringComparison.OrdinalIgnoreCase) == false);
				Fail(living, new()
				{
					Code = ModifierFailure.ThrownCode, Exception = failure.Type, Message = failure.Message,
					File = place.File, Line = place.File is null || place.Line == 0 ? null : place.Line,
				});
				break;
		}
	}

	private void Fail(Living living, ModifierFailure failure)
	{
		lock (_Gate)
		{
			if (living.Failure is not null)
			{
				return;
			}

			living.Failure = failure = failure with { Kind = SimulatedPart.KindOf(living.Owner.Prepared) };
		}

		living.Owner.Listener.Failed(failure);
	}

	/// <summary>Makes a modifier in a program.</summary>
	/// <returns>Has a <see cref="Living.Failure"/> if its own code threw.</returns>
	/// <exception cref="ProfileException">It has errors, or the program doesn't start.</exception>
	private async Task<Living> MakeAsync(RemoteModifier owner, Build build, HostProxy proxy, LoadedProfile prepared, CancellationToken cancellation)
	{
		var living = new Living { Owner = owner, Build = build, Proxy = proxy, Number = Interlocked.Increment(ref _LastNumber) };
		lock (_Gate)
		{
			_Living.Add(living.Number, living);
		}

		try
		{
			var reply = await proxy.AskAsync(
				new() { Type = HostRequest.Open, Instance = living.Number, Document = HostRequest.ToElement(prepared) }, cancellation).ConfigureAwait(false);
			ThrowIfRefused(reply);
			living.Take(reply);
			return living;
		}
		catch (ProfileException) when (living.Failure is not null)
		{
			return living;
		}
		catch
		{
			Remove(living);
			throw;
		}
	}

	/// <summary>Forgets it here and in its program. Doesn't wait.</summary>
	private void Remove(Living living)
	{
		bool isAlive;
		lock (_Gate)
		{
			_Living.Remove(living.Number);
			isAlive = living.Failure is null;
		}

		if (isAlive && !_Over.IsCancellationRequested)
		{
			_ = CloseAsync();
		}

		async Task CloseAsync()
		{
			try
			{
				await living.Proxy.AskAsync(new() { Type = HostRequest.Close, Instance = living.Number }, CancellationToken.None).ConfigureAwait(false);
			}
			catch (ProfileException)
			{
				// Its program is gone, and so is it.
			}
		}
	}

	private static void ThrowIfRefused(HostMessage reply)
	{
		if (reply.Problems is { } problems)
		{
			throw new ProfileException([..problems.Select(static problem => problem.ToProblem())]);
		}
	}

	public async Task<IOpenModifier> OpenAsync(LoadedProfile prepared, ModifierListener listener, CancellationToken cancellation)
	{
		if (await ReadyAsync(prepared, cancellation).ConfigureAwait(false) is not { } ready)
		{
			// There is no code, so the custom type is unknown, which the validator says best.
			return ModifierSimulator.OpenHere(prepared);
		}

		var modifier = new RemoteModifier(this, listener, prepared);
		await modifier.StartAsync(ready.Build, cancellation).ConfigureAwait(false);
		return modifier;
	}

	public async Task<CustomBuildState> ReloadAsync(LoadedProfile profile, CancellationToken cancellation, string? branch = null)
	{
		// Versions that a restored state came with are given up for the current ones.
		var now = WithoutRestored(profile);
		var restored = now == profile ? null : Ask(profile, retry: true).Build;
		profile = now;
		var view = Ask(profile, retry: true);
		while (!view.Running.IsEmpty)
		{
			await Task.WhenAll(view.Running).WaitAsync(cancellation).ConfigureAwait(false);
			view = Ask(profile, retry: false);
		}

		if (view.State.Status == CustomBuildStatus.None)
		{
			return view.State;
		}

		if (view is not { Build: { } before, Newest: { } next } || next.Status != CustomBuildStatus.Ok)
		{
			throw view.Exception ?? Failure(view.State, profile);
		}

		before = restored ?? before;
		await next.Changing.WaitAsync(cancellation).ConfigureAwait(false);
		try
		{
			// The same program is started anew, which also gives up what its code keeps for all modifiers. Others that
			// have the newest one loaded already keep theirs.
			var isRestart = next == before;
			HostProxy old;
			BuiltProgram built;
			lock (_Gate)
			{
				(old, built) = (next.Proxy!, next.Built!);
			}

			// Shows that it starts before anything is given up.
			var proxy = isRestart ? NewProxy(next, built) : old;
			try
			{
				ThrowIfRefused(await proxy.AskAsync(new() { Type = HostRequest.Kinds }, cancellation).ConfigureAwait(false));
			}
			catch
			{
				if (isRestart)
				{
					proxy.Dispose();
				}

				throw;
			}

			// From here on there is no way back, so nothing is cancelled.
			lock (_Gate)
			{
				(next.Proxy, next.LoadedAt) = (proxy, DateTimeOffset.UtcNow);
			}

			var followed = EntriesOf(profile.Document, _File.Read()).Where(static entry => entry.Package.Follow)
				.Select(entry => entry with { Package = entry.Package with { Version = VersionIn(next.Packages, entry.Package) } }).ToImmutableArray();
			MoveGlobal([..followed.Where(static entry => entry.IsGlobal).Select(static entry => entry.Package)]);
			ImmutableArray<PackageDto> moved = [..followed.Where(static entry => !entry.IsGlobal).Select(static entry => entry.Package)];
			await RemakeAsync(before, next, proxy, profile.Document.Id, branch, moved).ConfigureAwait(false);
			if (isRestart)
			{
				_ = old.RetireAsync();
			}

			// The state that the profile has with its new versions, which it has to be told about.
			var state = Ask(WithVersions(profile, moved), retry: false).State;
			var own = (profile.Document.Packages ?? []).ToImmutableArray();
			NotifySoon();
			return state with { Moved = [..moved.Where(package => !own.Contains(package))], MovedFrom = [] };
		}
		finally
		{
			next.Changing.Release();
		}
	}

	/// <summary>Makes the modifiers again that get the new program with a reload.</summary>
	/// <param name="branch">Only the modifiers of this branch of the profile go over to other versions. Null for all.</param>
	private async Task RemakeAsync(Build before, Build next, HostProxy proxy, string profileId, string? branch, ImmutableArray<PackageDto> moved)
	{
		RemoteModifier[] modifiers;
		lock (_Gate)
		{
			modifiers = [.._Living.Values.Where(living => living.Build == before).Select(static living => living.Owner).Distinct()];
		}

		foreach (var modifier in modifiers)
		{
			var prepared = modifier.Prepared;
			if (string.Equals(prepared.Document.Id, profileId, StringComparison.OrdinalIgnoreCase) && (branch is null || modifier.Branch is null || modifier.Branch == branch))
			{
				prepared = WithVersions(WithoutRestored(prepared), moved);
			}

			// Another profile or branch only comes along if it was a package of all profiles.
			if (before == next || TryLook(prepared, retry: false).Build == next)
			{
				await modifier.ReloadAsync(before, next, proxy, prepared).ConfigureAwait(false);
			}
		}
	}

	/// <summary>A modifier in a program, which stays the same one for its owner when that program is replaced.</summary>
	private sealed class RemoteModifier(CustomBuilds builds, ModifierListener listener, LoadedProfile prepared) : IOpenModifier, IPartAsker
	{
		/// <summary>
		/// One question after the other. Whoever also needs <see cref="Build.Changing"/> takes that one first.
		/// </summary>
		private readonly SemaphoreSlim _Busy = new(1, 1);

		private volatile LoadedProfile _Prepared = prepared;
		private Living? _Living;
		private volatile bool _IsClosed;

		/// <summary>Who waits for the step or the sweep that is under way. Only one is, because that holds <see cref="_Busy"/>.</summary>
		private IPartAsker? _Asker;

		public LoadedProfile Prepared => _Prepared;
		public string? Branch => listener.Branch;

		public ModifierListener Listener => _IsClosed ? ModifierListener.None : listener;
		public bool IsContinuous => _Living!.IsContinuous;
		public ImmutableArray<string> Inputs => _Living!.Inputs;
		public ModifierFailure? Failure => _Living!.Failure;
		public int Reloads { get; private set; }

		public async Task StartAsync(Build build, CancellationToken cancellation)
		{
			await build.Changing.WaitAsync(cancellation).ConfigureAwait(false);
			try
			{
				_Living = await builds.MakeAsync(this, build, builds.ProxyOf(build), _Prepared, cancellation).ConfigureAwait(false);
			}
			finally
			{
				build.Changing.Release();
			}
		}

		// The usual case makes no garbage: a page asks for the next step when it has the last one.
		public void Pass(ReadOnlySpan<byte> question, IPartAsker asker)
		{
			if (_Busy.Wait(0))
			{
				PassNow(question, asker);
				return;
			}

			_ = PassLaterAsync(question.ToArray(), asker);
		}

		// Not a local function: one that is async makes an object for what it captures with every call of the outer one.
		private async Task PassLaterAsync(byte[] question, IPartAsker asker)
		{
			await _Busy.WaitAsync().ConfigureAwait(false);
			PassNow(question, asker);
		}

		private void PassNow(ReadOnlySpan<byte> question, IPartAsker asker)
		{
			_Asker = asker;
			var living = _Living!;
			try
			{
				if (living.Failure is { } failure)
				{
					throw failure.ToException();
				}

				living.Proxy.Pass(living.Number, question, this);
			}
			catch (ProfileException exception)
			{
				PartHeader.TryRead(question, out var header);
				Refused(header.Question, exception);
			}
		}

		public void Answered(ReadOnlySpan<byte> answer, uint instance, uint question) => Release().Answered(answer, instance, question);

		public void Refused(uint question, Exception reason) => Release().Refused(question, reason);

		private IPartAsker Release()
		{
			var asker = _Asker!;
			_Asker = null;
			_Busy.Release();
			return asker;
		}

		private async Task<HostMessage> AskNowAsync(HostRequest request, CancellationToken cancellation)
		{
			var living = _Living!;
			if (living.Failure is { } failure)
			{
				throw failure.ToException();
			}

			var reply = await living.Proxy.AskAsync(request with { Instance = living.Number }, cancellation).ConfigureAwait(false);
			ThrowIfRefused(reply);
			return reply;
		}

		public async Task<SimulatedState> SetAsync(LoadedProfile prepared, CancellationToken cancellation)
		{
			// Other packages in the profile mean another program.
			if (await builds.ReadyAsync(prepared, cancellation).ConfigureAwait(false) is not { Build: var build })
			{
				throw new ProfileException(ProfileValidator.Validate(prepared));
			}

			await build.Changing.WaitAsync(cancellation).ConfigureAwait(false);
			try
			{
				await _Busy.WaitAsync(cancellation).ConfigureAwait(false);
				try
				{
					var living = _Living!;
					var proxy = builds.ProxyOf(build);
					if (living.Failure is null && living.Proxy == proxy)
					{
						try
						{
							var reply = await AskNowAsync(new() { Type = HostRequest.Set, Document = HostRequest.ToElement(prepared) }, cancellation).ConfigureAwait(false);
							_Prepared = prepared;
							living.Take(reply);
							return reply.State ?? SimulatedState.None;
						}
						// The new settings are what its code failed with, so they are the ones to try again after a reload.
						catch (ProfileException) when (living.Failure is not null)
						{
							_Prepared = prepared;
							return SimulatedState.Lost;
						}
					}

					await ReplaceAsync(build, proxy, prepared, cancellation).ConfigureAwait(false);
					return SimulatedState.Lost;
				}
				finally
				{
					_Busy.Release();
				}
			}
			finally
			{
				build.Changing.Release();
			}
		}

		/// <summary>Makes it again in the new program, whose build is locked.</summary>
		/// <param name="before">Nothing happens if it no longer lives there.</param>
		/// <param name="next">The build of the new program.</param>
		/// <param name="proxy">The new program.</param>
		/// <param name="prepared">The profile as that program needs it.</param>
		public async Task ReloadAsync(Build before, Build next, HostProxy proxy, LoadedProfile prepared)
		{
			await _Busy.WaitAsync().ConfigureAwait(false);
			try
			{
				if (_IsClosed || _Living!.Build != before)
				{
					return;
				}

				try
				{
					await ReplaceAsync(next, proxy, prepared, CancellationToken.None).ConfigureAwait(false);
				}
				catch (ProfileException exception)
				{
					// The new code refuses the settings. The old one is about to end.
					builds.Fail(_Living, new() { Code = exception.Problems is [var first, ..] ? first.Code : ModifierFailure.ThrownCode, Message = exception.Reason });
				}

				Reloads++;
			}
			finally
			{
				_Busy.Release();
			}
		}

		private async Task ReplaceAsync(Build build, HostProxy proxy, LoadedProfile prepared, CancellationToken cancellation)
		{
			var next = await builds.MakeAsync(this, build, proxy, prepared, cancellation).ConfigureAwait(false);
			var old = _Living!;
			(_Living, _Prepared) = (next, prepared);
			builds.Remove(old);
		}

		public void Close()
		{
			_IsClosed = true;
			_ = CloseAsync();

			async Task CloseAsync()
			{
				await _Busy.WaitAsync().ConfigureAwait(false);
				try
				{
					builds.Remove(_Living!);
				}
				finally
				{
					_Busy.Release();
				}
			}
		}
	}

	private HostProxy ProxyOf(Build build)
	{
		lock (_Gate)
		{
			return build.Proxy!;
		}
	}
}
