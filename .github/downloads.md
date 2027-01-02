## Downloads

| | With the editor | Without |
|---|---|---|
| Windows | `sharpsticks-…-win-x64.zip` | `sharpsticks-noeditor-…-win-x64.zip` |
| Windows on ARM | `sharpsticks-…-win-arm64.zip` | `sharpsticks-noeditor-…-win-arm64.zip` |
| Linux | `sharpsticks-…-linux-x64.tar.gz` | `sharpsticks-noeditor-…-linux-x64.tar.gz` |
| Linux on ARM | `sharpsticks-…-linux-arm64.tar.gz` | `sharpsticks-noeditor-…-linux-arm64.tar.gz` |

- Both run the same profiles. The one without the editor has no page and no web server.
- **Windows on ARM can't make virtual sticks**, because there is no vJoy for it. Mouse and keyboard work.
- On Windows, virtual sticks need [vJoy](https://github.com/njz3/vJoy). On Linux, SharpSticks sets them up once.
- The `.nupkg` files are for C# scripts, and are on nuget.org too. Profiles with extensions need the [.NET 11 SDK](https://dotnet.microsoft.com/download).

