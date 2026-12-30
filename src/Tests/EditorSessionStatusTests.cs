using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

public sealed class EditorSessionStatusTests
{
	private const string Token = "secret";
	private static readonly string Hello = EditorHello.Text;

	private sealed class Status : IProfileStatus
	{
		public event Action? Changed;

		public bool IsWatched => Changed is not null;

		public void Raise() => Changed?.Invoke();
	}

	/// <summary>Only the list matters here.</summary>
	private sealed class Store : IProfileStore
	{
		public string? Running { get; set; }
		public bool IsBroken { get; set; }

		public ImmutableArray<StoredProfile> List() => IsBroken
			? throw new IOException("The folder is gone.")
			:
			[
				..new[] { "one", "two" }.Select(id => new StoredProfile { Id = id, Name = id, File = id + ".json", IsRunning = id == Running }),
			];

		public string? Read(string profileId) => null;
		public DeviceFileDocument ReadDeviceFile(string name) => throw new NotSupportedException();
		public int Revision(string profileId) => 1;
		public int Write(string profileId, string json) => throw new NotSupportedException();
		public void Create(string name, string json) => throw new NotSupportedException();
		public string? ReadDraft(string profileId, string branch) => null;
		public void WriteDraft(string profileId, string branch, string text) => throw new NotSupportedException();
		public void DeleteDraft(string profileId, string branch) => throw new NotSupportedException();
		public ImmutableArray<StoredVersion> Versions(string profileId) => [];
		public string? ReadVersion(string profileId, StoredVersion version) => null;
	}

	private readonly Status _Status = new();
	private readonly Store _Store = new();
	private readonly List<string> _Pushed = [];

	private EditorSession Session() => new(_Store, Token) { Services = new() { Status = _Status }, Push = _Pushed.Add };

	[Fact]
	public void AChange_PushesTheListOfProfiles()
	{
		using var session = Session();
		session.Handle(Hello);
		_Store.Running = "two";

		_Status.Raise();

		using var message = JsonDocument.Parse(Assert.Single(_Pushed));
		Assert.Equal("profiles.status", message.RootElement.GetProperty("type").GetString());
		Assert.False(message.RootElement.TryGetProperty("id", out _));
		Assert.Equal(["one stopped", "two running"], message.RootElement.GetProperty("profiles").EnumerateArray()
			.Select(static profile => $"{profile.GetProperty("profile").GetString()} {profile.GetProperty("state").GetString()}"));
	}

	[Fact]
	public void BeforeHello_NothingIsPushed()
	{
		using var session = Session();
		session.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "wrong" }""");

		_Status.Raise();

		Assert.False(_Status.IsWatched);
		Assert.Empty(_Pushed);
	}

	[Fact]
	public void ASecondHello_DoesNotDoubleTheEvents()
	{
		using var session = Session();
		session.Handle(Hello);
		session.Handle(Hello);

		_Status.Raise();

		Assert.Single(_Pushed);
	}

	[Fact]
	public void AClosedConnection_StopsListening()
	{
		var session = Session();
		session.Handle(Hello);
		Assert.True(_Status.IsWatched);

		session.Dispose();

		Assert.False(_Status.IsWatched);
	}

	/// <summary>Another page makes the new key between the look at this one's and its joining, so nobody ends it.</summary>
	[Fact]
	public void ANewKeyDuringHello_RefusesThePage_AndNothingOfItStays()
	{
		var looks = 0;
		var session = new EditorSession(_Store, () => looks++ == 0 ? Token : "new") { Services = new() { Status = _Status }, Push = _Pushed.Add };

		using var reply = JsonDocument.Parse(session.Handle(Hello));

		Assert.Equal("hello.token", reply.RootElement.GetProperty("code").GetString());
		Assert.True(session.IsRefused);
		Assert.False(session.IsOpen);
		Assert.True(_Status.IsWatched);
		Assert.Single(session.Services.Sessions.Others(null));

		session.Dispose();

		Assert.False(_Status.IsWatched);
		Assert.Empty(session.Services.Sessions.Others(null));
	}

	[Fact]
	public void AnUnreadableFolder_DoesNotReachTheSender()
	{
		using var session = Session();
		session.Handle(Hello);
		_Store.IsBroken = true;

		_Status.Raise();

		Assert.Empty(_Pushed);
	}
}
