using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <remarks>
/// The programs of versions are made up too. The file can say what is there, all of it optional:
/// <code>
/// "tools": { "sdk": true, "native": true },
/// "versionPrograms": [ { "profile": "", "program": "", "versions": [ "" ], "native": true, "asked": false, "running": false, "broken": false, "size": 0 } ]
/// </code>
/// Making one takes a moment and builds nothing.
/// </remarks>
internal sealed partial class SimulatedBuilds
{
	public IVersionPrograms ProgramsOf(ProfileStore store) => new MadeUpPrograms(this, store);

	private sealed class MadeUpPrograms : IVersionPrograms
	{
		private readonly Lock _Gate = new();
		private readonly SimulatedBuilds _Owner;
		private readonly ProfileStore _Store;
		private readonly List<(string Profile, VersionProgram Program)> _Made = [];
		private readonly List<string> _Making = [];
		private int _Number;

		public event Action<string>? Changed;

		public MadeUpPrograms(SimulatedBuilds owner, ProfileStore store)
		{
			(_Owner, _Store) = (owner, store);
			using var document = JsonDocument.Parse(owner._Text);
			if (!document.RootElement.TryGetProperty("versionPrograms", out var programs))
			{
				return;
			}

			foreach (var program in programs.EnumerateArray())
			{
				_Made.Add((program.GetProperty("profile").GetString()!, new()
				{
					Key = program.GetProperty("program").GetString()!, Versions = [..program.GetProperty("versions").EnumerateArray().Select(static version => version.GetString()!)],
					BuiltAt = DateTimeOffset.UtcNow, IsNative = Is(program, "native"), IsAsked = Is(program, "asked"), IsRunning = Is(program, "running"), IsBroken = Is(program, "broken"),
					Size = program.TryGetProperty("size", out var size) ? size.GetInt64() : 0, Path = string.Empty,
				}));
			}
		}

		private static bool Is(JsonElement element, string name, bool usual = false) => element.TryGetProperty(name, out var value) ? value.GetBoolean() : usual;

		private static bool Is(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

		public int Keep
		{
			get => _Store.Settings.Current.KeptPrograms;
			set => _Store.Settings.Change(settings => settings with { KeptPrograms = value });
		}

		public ImmutableArray<VersionProgram> Of(string profileId)
		{
			lock (_Gate)
			{
				return [.._Made.Where(made => Is(made.Profile, profileId)).Select(static made => made.Program)];
			}
		}

		public bool IsMaking(string profileId)
		{
			lock (_Gate)
			{
				return _Making.Contains(profileId, StringComparer.OrdinalIgnoreCase);
			}
		}

		// Read each time, so that a test can take the tools away.
		public Task<ProgramTools> ToolsAsync(CancellationToken cancellation)
		{
			using var document = JsonDocument.Parse(_Owner._Text);
			var tools = document.RootElement.TryGetProperty("tools", out var given) ? given : default;
			var hasAny = tools.ValueKind == JsonValueKind.Object;
			return Task.FromResult(new ProgramTools(!hasAny || Is(tools, "sdk", true), !hasAny || Is(tools, "native", true), "“Desktop development with C++” in the Visual Studio Installer"));
		}

		public async Task<VersionProgram> MakeAsync(string profileId, string version, CancellationToken cancellation)
		{
			lock (_Gate)
			{
				_Making.Add(profileId);
			}

			Changed?.Invoke(profileId);
			try
			{
				await Task.Delay(TimeSpan.FromSeconds(1.5), cancellation).ConfigureAwait(false);
				lock (_Gate)
				{
					var program = new VersionProgram { Key = $"made-{++_Number}", Versions = [version], BuiltAt = DateTimeOffset.UtcNow, IsNative = true, IsAsked = true, Size = 10_200_000, Path = string.Empty };
					_Made.Insert(0, (profileId, program));
					return program;
				}
			}
			finally
			{
				lock (_Gate)
				{
					_Making.Remove(profileId);
				}

				Changed?.Invoke(profileId);
			}
		}

		public void Remove(string profileId, string key)
		{
			lock (_Gate)
			{
				if (_Made.RemoveAll(made => Is(made.Profile, profileId) && made.Program.Key == key && !made.Program.IsRunning) == 0)
				{
					throw new ProfileException(new ProfileProblem
					{
						Severity = ProblemSeverity.Error, Code = "program.used", Path = string.Empty, Message = "This program is in use, or it is gone already.",
					});
				}
			}

			Changed?.Invoke(profileId);
		}

		// A check looks for this line.
		public void Show(string profileId, string key) => Console.WriteLine($"show {profileId} {key}");
	}
}
