using System.Runtime.CompilerServices;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>No test may see or change the connections of the PC that it runs on.</summary>
internal static class TestConnections
{
	[ModuleInitializer]
	internal static void UseNone() =>
		Environment.SetEnvironmentVariable(ConnectionFile.PathVariable, Path.Combine(Path.GetTempPath(), $"sharpsticks no connections {Environment.ProcessId}", "connections.json"));
}
