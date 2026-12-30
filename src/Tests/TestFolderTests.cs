using System.Runtime.InteropServices;

namespace SharpSticks.Tests;

/// <summary>Elsewhere files that are in use can be deleted, so this is only about Windows.</summary>
public sealed class TestFolderTests : IDisposable
{
	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _File;
	private nint _Loaded;

	public TestFolderTests()
	{
		_File = Path.Combine(_Folder, "Collections.Pooled.dll");
		File.Copy(typeof(PooledList<>).Assembly.Location, _File);
	}

	public void Dispose()
	{
		LetGo();
		TestFolder.Delete(_Folder, Patience.Short);
	}

	/// <summary>As a program does whose library it is.</summary>
	private void Hold()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows keeps files that are in use.");
		_Loaded = NativeLibrary.Load(_File);
	}

	private void LetGo()
	{
		if (Interlocked.Exchange(ref _Loaded, 0) is not 0 and var loaded)
		{
			NativeLibrary.Free(loaded);
		}
	}

	[Fact]
	public async Task AFileThatIsLetGoSoon_IsDeleted()
	{
		Hold();
		Assert.Contains("Collections.Pooled.dll", Assert.Throws<UnauthorizedAccessException>(() => Directory.Delete(_Folder, recursive: true)).Message);
		var deleted = Task.Run(() => TestFolder.Delete(_Folder, Patience.Limit));
		await Task.Delay(200);
		Assert.False(deleted.IsCompleted);
		LetGo();
		await deleted;
		Assert.False(Directory.Exists(_Folder));
	}

	[Fact]
	public void AFileThatStaysInUse_IsAFailure()
	{
		Hold();
		Assert.Throws<UnauthorizedAccessException>(() => TestFolder.Delete(_Folder, FromMilliseconds(200)));
		Assert.True(File.Exists(_File));
	}
}
