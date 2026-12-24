#pragma warning disable
using System.Text.Json;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Performance.Tests.Support;
namespace OpenCode.Sdk.Performance.Tests;
/// <summary>Scratch, never merged: the time of reading with and without shared strings.</summary>
internal static class StringProbe
{
    static readonly byte[][] Coding = BenchmarkFixtures.JsonLines("turn-2-coding-read-write.jsonl").Skip(1).ToArray();
    static readonly byte[] Id = "\"ses_5a1c9e0b7ffeXk2mQ8vT4rWz1L\""u8.ToArray(), Short = "\"opencode\""u8.ToArray();
    static readonly SharedStrings Warm = new();
    static void Turn(SharedStrings? t) { foreach (var f in Coding) { SharedStrings.Reading = t; try { _ = JsonSerializer.Deserialize(f, OpenCodeJsonContext.Default.IEvent); } finally { SharedStrings.Reading = null; } } }
    static void Threads(Func<SharedStrings?> t) { Parallel.For(0, 4, new ParallelOptions { MaxDegreeOfParallelism = 4 }, _ => { for (var i = 0; i < 25; i++) Turn(t()); }); }
    static void Thousand(SharedStrings? t, byte[] value) { SharedStrings.Reading = t; for (var i = 0; i < 1000; i++) { var r = new Utf8JsonReader(value); r.Read(); _ = SharedStrings.Read(ref r); } SharedStrings.Reading = null; }
    public static int Run(int v)
    {
        switch (v)
        {
            case 0: case 7: Turn(null); break;
            case 1: case 10: Turn(new SharedStrings()); break;
            case 2: Turn(Warm); break;
            case 3: Threads(() => null); break;
            case 4: Threads(() => new SharedStrings()); break;
            case 5: Thousand(null, Short); break;
            case 6: Thousand(Warm, Short); break;
            case 8: Thousand(null, Id); break;
            case 9: Thousand(Warm, Id); break;
        }
        return v;
    }
}
