# Shell alert backlog probe

This measures the Avalonia dispatcher work from `ShellAlertHub.Attach` through
`MainViewModel.AlertItems` and a dispatcher drain. It uses a disposable profile,
one synthetic pool, one host and shuffled `FAILED_LOGIN_ATTEMPTS` messages. The
cache and view model are ready before timing starts. The checks and detach run
outside the timed interval. No server connection, window layout or rendering
is involved. Allocation counts cover the dispatcher thread's managed allocations.

## Reproduce on Linux

Run from the checkout root using the SDK in `global.json` and the shell's usual
Skia dependencies. Use the same CPU for both builds. The temporary project uses
the existing UI probe assembly name to access the isolated profile switch.
Keep separate output directories for each revision and rerun the final command
in alternating order to reduce the effect of other work on the machine.

```bash
set -euo pipefail
repo=$PWD
mkdir -p "$HOME/.cache"
probe=$(mktemp -d "$HOME/.cache/alert-attach.XXXXXXXX")
export DOTNET_PROCESSOR_COUNT=2
export XDG_CONFIG_HOME="$probe/config" XDG_DATA_HOME="$probe/data"
mkdir -p "$XDG_CONFIG_HOME" "$XDG_DATA_HOME"
dotnet build XcpNgCenter.Shell/XcpNgCenter.Shell.csproj -c Release -m:1 -p:RestoreLockedMode=true
cat > "$probe/Alerts.csproj" <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>AdvancedNetworking.UiProbe</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$(Repo)/XcpNgCenter.Shell/XcpNgCenter.Shell.csproj" />
  </ItemGroup>
</Project>
PROJECT
cat > "$probe/Program.cs" <<'CS'
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Threading;
using XenAdmin.Alerts;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using Console = System.Console;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
AppBuilder.Configure<Application>().UseStandardRuntimePlatformSubsystem()
    .UseWindowingSubsystem(() => { }, "Offscreen").UseSkia().UseHarfBuzz().SetupWithoutStarting();
ShellPaths.UseTemporaryProfile();
var root = Directory.GetParent(ShellPaths.GetConfigRoot())!.Parent!;
try
{
    ShellBootstrap.Initialize();
    using var main = new MainViewModel();
    var hub = (ShellAlertHub)typeof(MainViewModel)
        .GetField("_alertHub", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main)!;
    var now = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);
    foreach (var n in new[] { 20, 100, 1000, 5000, 10000 })
    {
        using var server = new XenConnection { Hostname = "192.0.2.10", FriendlyName = "Synthetic" };
        var changes = new List<ObjectChange>
        {
            new(typeof(Pool), "pool", new Pool { uuid = "p", name_label = "Synthetic pool", master = new("host") }),
            new(typeof(Host), "host", new Host { uuid = "h", name_label = "Synthetic host" })
        };
        for (int i = 0; i < n; i++)
            changes.Add(new(typeof(Message), $"m-{i}", new Message
            {
                uuid = $"alert-{i}", name = "FAILED_LOGIN_ATTEMPTS", cls = cls.Host,
                obj_uuid = "h", body = "Synthetic alert", priority = 3,
                timestamp = now.AddSeconds(-(i * 131 % n))
            }));
        server.Cache.UpdateFrom(server, changes);
        Dispatcher.UIThread.RunJobs();
        if (server.Cache.Messages.Length != n) throw new Exception("Incomplete cache");
        var count = n >= 5000 ? 5 : 9;
        var times = new double[count];
        var bytes = new long[count];
        for (int r = -2; r < count; r++)
        {
            var startBytes = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            hub.Attach(server);
            Dispatcher.UIThread.RunJobs();
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            if (r >= 0) { times[r] = elapsed; bytes[r] = allocated; }
            if (main.AlertCount != n || main.AlertItems.Count != n || Alert.AlertCount != n ||
                main.AlertItems.Select(row => row.Alert.uuid).Distinct().Count() != n ||
                main.AlertItems.Where((row, i) => row.Alert.Timestamp != now.AddSeconds(-i)).Any())
                throw new Exception("Wrong count, duplicates or order");
            hub.Detach(server);
            Dispatcher.UIThread.RunJobs();
            if (main.AlertCount != 0 || main.AlertItems.Count != 0 || Alert.AlertCount != 0)
                throw new Exception("Incomplete detach");
        }
        Console.WriteLine($"{n}: {times.Order().ElementAt(count / 2):F3} ms, " +
            $"{bytes.Order().ElementAt(count / 2)} B, samples {string.Join(',', times)}");
    }
}
finally
{
    if (root.Name.StartsWith("xcpng-smoke-") && root.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()))
        root.Delete(recursive: true);
}
CS
dotnet build "$probe/Alerts.csproj" -c Release -m:1 -p:Repo="$repo" -p:BuildProjectReferences=false
echo "Probe output in $probe"
env -u DISPLAY DOTNET_PROCESSOR_COUNT=1 DOTNET_TieredCompilation=0 \
  taskset -c "${CPU:-11}" dotnet "$probe/bin/Release/net10.0/AdvancedNetworking.UiProbe.dll"
```
