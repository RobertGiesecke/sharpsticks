# SharpSticks

An experiment in building low-latency [vJoy](https://github.com/njz3/vJoy) configurations purely from C# code, with heavy assistance from a Roslyn source generator that materialises a strongly-typed `Devices` / `Typed` surface so scripts can refer to axes and buttons by name (`RightStick.Axes.X`, `VJoy1.Buttons.Fire`).

See [`examples/`](examples/) for working scripts.

## Prerequisites

### Windows
Any version of vJoy, and the .NET 11 SDK (the project targets both .NET 10 and .NET 11):

```
winget install -e --id ShaulEizikovich.vJoyDeviceDriver
winget install -e --id Microsoft.DotNet.SDK.11
```

If you don't already have a modern C# editor, install VS Code:

```
winget install -e --id Microsoft.VisualStudioCode
```

or download it from <https://code.visualstudio.com/>.

### Linux

An editor like VS Code or Zed and the .NET 11 SDK. The project targets both .NET 10 and .NET 11.

#### Debian/Ubuntu
```
sudo apt-get install -y dotnet-sdk-11.0
```

or download it from the [.NET 11 download page](https://dotnet.microsoft.com/download/dotnet/11.0).

## Writing a script

Create a new `.cs` file (e.g. `your-game.cs`) and open it in VS Code. Put this as the first line — it pulls down the package and everything needed for the editor to give you full IntelliSense over the typed device surface:

```csharp
#:package SharpSticks.Console@0.1.0-debug15
```

when you have problems in vscode with some types not known, then use this package
```csharp
#:package SharpSticks.Editor@0.1.0-debug15
```


Run it with `dotnet run your-game.cs`.

Create a small standalone exe (no dependency on dotnet) with `dotnet publish your-game.cs`.

