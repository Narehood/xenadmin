#:project ../../XenModel/XenModel.csproj
#:property PublishAot=false
#:property RestorePackagesWithLockFile=false
#:property TieredCompilation=false

// Run from the repository root with the .NET 10 SDK, using the same CPU and seed for both revisions.
// dotnet run --file docs/performance/VmNames.cs -c Release -p:RestoreLockedMode=true -- 42
// Omit the seed to put the occupied suffixes at the end of the inventory in reverse order.
// Two warm-up samples precede five timed samples. No server connection is opened.
using System.Diagnostics;
using System.Globalization;
using XenAdmin;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using Console = System.Console;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
const string template = "Ubuntu 24.04 LTS";
string Name(int suffix) => string.Format(Messages.NEWVM_DEFAULTNAME, template, suffix);
var random = args.Length == 0 ? null : new Random(int.Parse(args[0]));
Console.WriteLine($"runtime={Environment.Version} seed={args.FirstOrDefault() ?? "reverse"}");

foreach (var (count, occupied) in new[]
{
    (25, 0), (25, 1), (25, 3), (5000, 0), (5000, 1), (5000, 3),
    (5000, 50), (5000, 500), (5000, 5000), (10000, 1000)
})
{
    using var connection = new XenConnection();
    var indices = Enumerable.Range(1, count).Reverse().ToArray();
    random?.Shuffle(indices);
    var labels = indices.Select(i => i <= occupied ? Name(i) : $"Production service {i}").ToList();
    connection.Cache.UpdateFrom(connection, indices.Select((i, j) =>
    {
        string label = i <= occupied && i % 17 == 0 ? Helpers.MakeHiddenName(labels[j]) : labels[j];
        return new ObjectChange(typeof(VM), $"vm-{i}", new VM { name_label = label, uuid = $"uuid-{i}" });
    }).ToArray());
    labels.Add(template);
    string expected = Name(occupied + 1);
    int iterations = count <= 25 ? 100 : occupied <= 3 ? 5 : 1;
    Measure("DefaultVMName", () => Helpers.DefaultVMName(template, connection));
    Measure("MakeUniqueName", () => Helpers.MakeUniqueName(template, labels));

    void Measure(string helper, Func<string> suggest)
    {
        var times = new List<double>();
        var allocations = new List<long>();
        for (int sample = -2; sample < 5; sample++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < iterations; i++)
                if (suggest() != expected)
                    throw new InvalidOperationException($"{helper} should have returned {expected}");
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / iterations;
            long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
            if (sample < 0)
                continue;
            times.Add(ms);
            allocations.Add(bytes);
        }
        Console.WriteLine($"{helper} VMs={count} occupied={occupied} " +
            $"median_ms={times.Order().ElementAt(2):F5} bytes={allocations.Order().ElementAt(2)}");
    }
}
