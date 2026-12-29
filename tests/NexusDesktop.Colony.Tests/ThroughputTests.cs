using System.Diagnostics;
using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

/// <summary>
/// Not a test but a measurement, so it only runs when asked for. In Release, or the numbers mean nothing:
/// dotnet run -c Release --project tests\NexusDesktop.Colony.Tests -- -explicit only -showliveoutput
/// </summary>
public class ThroughputTests(ITestOutputHelper output)
{
    [Fact(Explicit = true)]
    public void How_much_faster_than_real_time()
    {
        output.WriteLine("one thread, every scent in use   ants   cells      x real time");
        foreach (var (ants, w, h) in new[] { (150, 96, 64), (150, 192, 128), (150, 256, 192), (800, 256, 192), (800, 512, 384) })
        {
            var s = new ColonySim(1);
            s.Enqueue(new AddEnclosure(w, h, Climate.Default));
            s.Enqueue(new SetMaterial(1, 1, 1, w, h, Material.Dug));      // ants all over it
            s.Enqueue(new AddAnts(1, w / 2f, h / 2f, Caste.Worker, ants));
            s.Run(2_000);                                                 // compiled and spread out
            long ticks = 0;
            var time = Stopwatch.StartNew();
            while (time.ElapsedMilliseconds < 2_000)
            {
                for (var f = FieldId.FoodTrail; f <= FieldId.Waste; f++) s.Enclosures[0].TopUp(f, w / 2f, h / 2f, 100);
                s.Run(200); ticks += 200;
            }
            output.WriteLine($"{"",31}{ants,6}{w * h,8}{ticks * (double)ColonyClock.TickSeconds / time.Elapsed.TotalSeconds,17:N0}");
        }
    }
}
