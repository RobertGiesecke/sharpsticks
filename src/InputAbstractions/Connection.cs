namespace SharpSticks.InputAbstractions;

/// <summary>What <see cref="Connection{TClient}.CreateRuntimeClient"/> gets from the library.</summary>
public interface IConnectionContext;

/// <summary>Settings that several inputs and outputs share. See <see cref="Connection{TClient}"/>.</summary>
public abstract record Connection
{
	private protected Connection()
	{
	}

	internal abstract IDisposable CreateClient(IConnectionContext context);
}

/// <summary>
/// What several inputs and outputs of an extension share: the settings for getting at a game, a server or a device, and the client that
/// does it. They have a property of this type, and get the client from <c>context.Open(Connection)</c>. In an editor it is set up once
/// for the PC, and a profile only says which one it uses.
/// </summary>
/// <remarks>
/// It is a record, because equal settings share one client. Give each setting a default if you can, so that it works before anybody has
/// opened it. A password belongs in a property with <see cref="SecretAttribute"/>.
/// </remarks>
/// <typeparam name="TClient">If it is an <see cref="IReportsProblem"/>, the editor shows its state.</typeparam>
public abstract record Connection<TClient> : Connection where TClient : class, IDisposable
{
	/// <summary>
	/// Called once for everything that uses equal settings at the same time. The library disposes the client when the last one has ended,
	/// on any thread. If somebody needs it again meanwhile, that one waits for it and gets a new client.
	/// It must not wait for the other side: connect on a thread of your own.
	/// </summary>
	public abstract TClient CreateRuntimeClient(IConnectionContext context);

	internal sealed override IDisposable CreateClient(IConnectionContext context) => CreateRuntimeClient(context);
}

/// <summary>
/// On a <see cref="string"/> of a <see cref="Connection{TClient}"/> that nobody else may read, such as a password. It is kept in a file for this
/// account of the PC. It is never part of a profile, a version or an export, and the editor shows it only when asked to.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SecretAttribute : SettingAttribute;
