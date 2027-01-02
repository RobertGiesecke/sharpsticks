using Tmds.DBus.Protocol;

namespace SharpSticks.App;

/// <summary>An object on the bus with read-only properties and some methods.</summary>
internal abstract class DBusObject : IPathMethodHandler
{
	private const string PropertiesInterface = "org.freedesktop.DBus.Properties";

	public abstract string Path { get; }

	public bool HandlesChildPaths => false;

	/// <summary>What it has, in the words of the bus (XML). Some desktops ask for it before they call anything.</summary>
	protected abstract ReadOnlyMemory<byte> Description { get; }

	/// <summary>All of them, as they are now.</summary>
	protected abstract KeyValuePair<string, VariantValue>[] Properties();

	/// <summary>Any other call than one for properties. It must answer.</summary>
	protected abstract void Call(MethodContext context);

	public ValueTask HandleMethodAsync(MethodContext context)
	{
		if (context.IsDBusIntrospectRequest)
		{
			context.ReplyIntrospectXml([Description]);
		}
		else if (context.Request.InterfaceAsString == PropertiesInterface)
		{
			Read(context);
		}
		else
		{
			Call(context);
		}

		return ValueTask.CompletedTask;
	}

	private void Read(MethodContext context)
	{
		var reader = context.Request.GetBodyReader();
		switch (context.Request.MemberAsString)
		{
			case "GetAll":
			{
				using var writer = context.CreateReplyWriter("a{sv}");
				writer.WriteDictionary(Properties());
				context.Reply(writer.CreateMessage());
				break;
			}
			case "Get":
			{
				reader.ReadString();
				var name = reader.ReadString();
				foreach (var (key, value) in Properties())
				{
					if (key == name)
					{
						using var writer = context.CreateReplyWriter("v");
						writer.WriteVariant(value);
						context.Reply(writer.CreateMessage());
						return;
					}
				}

				context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", $"There is no property {name}.");
				break;
			}
			case "Set":
				context.ReplyError("org.freedesktop.DBus.Error.PropertyReadOnly", "It can only be read.");
				break;
			default:
				context.ReplyUnknownMethodError();
				break;
		}
	}

	/// <summary>An answer without anything in it.</summary>
	protected static void Done(MethodContext context)
	{
		if (!context.NoReplyExpected)
		{
			using var writer = context.CreateReplyWriter(null!);
			context.Reply(writer.CreateMessage());
		}
	}
}
