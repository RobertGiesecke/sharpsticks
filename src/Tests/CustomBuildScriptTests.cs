using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Packages that are made of a single .cs file.</summary>
public sealed class CustomBuildScriptTests : CustomBuildTestBase
{
	private const string ScriptId = "MouseAssist";
	private IExtensionPackages Packages => _Builds;

	private string NewScript(string name = "mouse-assist.cs", string text = "public class A;")
	{
		var path = Path.Combine(_Home, "scripts", name);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
		return path;
	}

	private Task<string> PackedScript(string? path = null, string id = ScriptId) => Packages.PackScriptAsync(id, path, CancellationToken.None).WaitAsync(_Patience);

	[Fact]
	public async Task AScript_GetsANewVersionForEachChange()
	{
		var path = NewScript();
		Assert.Null(Packages.ScriptOf(ScriptId));
		Assert.Equal("1.0.1", await PackedScript(path));
		Assert.Equal((path, ScriptState.Same), (Packages.ScriptOf("mouseassist")!.Path, Packages.ScriptOf(ScriptId)!.State));
		Assert.True(File.Exists(Path.Combine(PackageFolder, $"{ScriptId}.1.0.1.nupkg")));
		// The user has let it run by packing it, but nothing else of that name.
		Assert.True(Packages.IsAllowed(ScriptId, "1.0.1"));
		Assert.False(Packages.IsAllowed(ScriptId, "1.0.2"));

		// Unchanged, so there is nothing to do.
		Assert.Equal("1.0.1", await PackedScript());
		Assert.Equal(1, _Sdk.Packs);

		File.AppendAllText(path, "// more");
		Assert.Equal(ScriptState.Changed, Packages.ScriptOf(ScriptId)!.State);
		Assert.Equal("1.0.2", await PackedScript());
		Assert.Equal(ScriptState.Same, Packages.ScriptOf(ScriptId)!.State);

		// NuGet has seen a version that isn't in the folder any more.
		Directory.CreateDirectory(Path.Combine(_Home, "nuget", ScriptId.ToLowerInvariant(), "1.0.7"));
		File.AppendAllText(path, "// more");
		Assert.Equal("1.0.8", await PackedScript());

		// A change in a file that it includes is one too.
		var included = Path.Combine(Path.GetDirectoryName(path)!, "included.cs");
		File.WriteAllText(included, "// one");
		File.WriteAllText(path, "#:include included.cs\n" + File.ReadAllText(path));
		Assert.Equal("1.0.9", await PackedScript());
		File.WriteAllText(included, "// two");
		Assert.Equal(ScriptState.Changed, Packages.ScriptOf(ScriptId)!.State);
		Assert.Equal("1.0.10", await PackedScript());
	}

	[Fact]
	public async Task AScript_ThatIsGone_CanComeBackElsewhere()
	{
		var path = NewScript();
		await PackedScript(path);
		var other = NewScript("other.cs");
		// The id belongs to a script that is still there.
		Assert.NotNull(Packages.WhyNotScript(ScriptId, other));
		Assert.Equal("package.script", (await Fails(PackedScript(other))).Problems[0].Code);

		File.Delete(path);
		Assert.Equal(ScriptState.Missing, Packages.ScriptOf(ScriptId)!.State);
		Assert.Equal("package.script", (await Fails(PackedScript())).Problems[0].Code);
		Assert.Null(Packages.WhyNotScript(ScriptId, other));
		// The same text, so the package stays the same.
		Assert.Equal("1.0.1", await PackedScript(other));
		Assert.Equal(other, Packages.ScriptOf(ScriptId)!.Path);
	}

	[Fact]
	public async Task AScript_IsRefusedForAReason()
	{
		var path = NewScript();
		_Custom.Create(OwnId);
		Assert.NotNull(Packages.WhyNotScript(OwnId, path));
		Assert.NotNull(Packages.WhyNotScript("no id!", path));
		Assert.NotNull(Packages.WhyNotScript(ScriptId, "mouse-assist.cs"));
		Assert.NotNull(Packages.WhyNotScript(ScriptId, @"\\somewhere\share\mouse-assist.cs"));
		Assert.NotNull(Packages.WhyNotScript(ScriptId, path + ".txt"));
		Assert.Equal("extension.unknown", (await Fails(PackedScript())).Problems[0].Code);

		_Sdk.Error = $"{path}(3,1): error CS8805: Program using top-level statements must be an executable. [{path}.csproj]";
		Assert.Contains("main program", (await Fails(PackedScript(path))).Message);
		_Sdk.Error = $"{path}(3,1): error CS0103: No such name. [{path}.csproj]";
		Assert.Contains("mouse-assist.cs", (await Fails(PackedScript(path))).Message);
		Assert.Null(Packages.ScriptOf(ScriptId));
		Assert.False(Packages.IsAllowed(ScriptId, "1.0.1"));

		_Sdk.Error = null;
		_Sdk.OnBuild = () => File.AppendAllText(path, "// saved meanwhile");
		Assert.Contains("changed while", (await Fails(PackedScript(path))).Message);
	}

	[Fact]
	public async Task AChangedScript_IsNoticedWhileAPageIsOpen()
	{
		var path = NewScript();
		await PackedScript(path);
		using var changed = new SemaphoreSlim(0);
		Packages.PackageFilesChanged += () => changed.Release();
		var follower = new object();
		_Builds.Follow(follower, With());

		File.AppendAllText(path, "// more");
		Assert.True(await changed.WaitAsync(_Patience));

		// One that is packed while the page is open is watched from then on.
		var second = NewScript("second.cs");
		await PackedScript(second, "Second");
		Assert.True(SpinWait.SpinUntil(() =>
		{
			File.AppendAllText(second, "// more");
			return changed.Wait(500);
		}, _Patience));
		_Builds.Unfollow(follower);
	}
}
