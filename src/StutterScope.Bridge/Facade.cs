using System;
using System.Linq;
using Microsoft.FSharp.Core;
using StutterScope.Core;

namespace StutterScope.Bridge;

// C#-friendly flattened view of the F# lane snapshot.
// Lives in the Bridge project because the WinUI XAML compiler must never see an F# assembly.

public readonly record struct ValuePointDto(long TickMs, double Value);

public readonly record struct CpuPointDto(long TickMs, string Process, double PctOfTotal);

public readonly record struct BucketDto(long TickMs, int Count);

public readonly record struct CrashDto(long TickMs, string App, string Detail);

public readonly record struct MarkerDto(long TickMs, string Label);

public readonly record struct HitchInfo(long TickMs, double DurationMs, string Kind, double DisplacementPx);

public sealed record EnvFindingDto(string Id, string Severity, string Text);

public sealed record AttributionDto(string Cause, double Weight, string Evidence);

public sealed record RuledOutDto(string Check, string Evidence);

public sealed record VerdictDto(
    long TickMs,
    double DurationMs,
    string Kind,
    double DisplacementPx,
    string Classification,
    AttributionDto[] Attributed,
    RuledOutDto[] RuledOut,
    string[] Notes);

public sealed class LaneDto
{
    public long NowMs { get; init; }
    public long RangeMs { get; init; }
    public BucketDto[] Buckets { get; init; } = Array.Empty<BucketDto>();
    public CpuPointDto[] Cpu { get; init; } = Array.Empty<CpuPointDto>();
    public ValuePointDto[] Dpc { get; init; } = Array.Empty<ValuePointDto>();
    public ValuePointDto[] Intr { get; init; } = Array.Empty<ValuePointDto>();
    public ValuePointDto[] Disk { get; init; } = Array.Empty<ValuePointDto>();
    public ValuePointDto[] Mem { get; init; } = Array.Empty<ValuePointDto>();
    public CrashDto[] Crashes { get; init; } = Array.Empty<CrashDto>();
    public CrashDto[] CrashLoops { get; init; } = Array.Empty<CrashDto>();
    public HitchInfo[] Hitches { get; init; } = Array.Empty<HitchInfo>();
    public MarkerDto[] Markers { get; init; } = Array.Empty<MarkerDto>();
    public ValuePointDto[] Overhead { get; init; } = Array.Empty<ValuePointDto>();
    public bool? UsbSuspend { get; init; }
    public bool? FreshInstall { get; init; }
    public double? UptimeDays { get; init; }
    public double? DefenderAgeDays { get; init; }
    public EnvFindingDto[] Findings { get; init; } = Array.Empty<EnvFindingDto>();
}

public static class SnapshotMapper
{
    private static bool? ToNullable(FSharpOption<bool>? o) => o is null ? null : o.Value;

    private static double? ToNullable(FSharpOption<double>? o) => o is null ? null : o.Value;

    public static LaneDto ToDto(UiSnapshot s) => new()
    {
        NowMs = s.NowMs,
        RangeMs = s.RangeMs,
        Buckets = s.Buckets.Select(b => new BucketDto(b.TickMs, b.Count)).ToArray(),
        Cpu = s.Cpu.Select(c => new CpuPointDto(c.TickMs, c.Process, c.PctOfTotal)).ToArray(),
        Dpc = s.Dpc.Select(d => new ValuePointDto(d.TickMs, d.Value)).ToArray(),
        Intr = s.Intr.Select(d => new ValuePointDto(d.TickMs, d.Value)).ToArray(),
        Disk = s.Disk.Select(d => new ValuePointDto(d.TickMs, d.Value)).ToArray(),
        Mem = s.Mem.Select(d => new ValuePointDto(d.TickMs, d.Value)).ToArray(),
        Crashes = s.Crashes.Select(c => new CrashDto(c.TickMs, c.App, c.Provider)).ToArray(),
        CrashLoops = s.CrashLoops.Select(l => new CrashDto(l.TickMs, l.App, $"x{l.Count} in {l.SpanMs / 1000}s")).ToArray(),
        Hitches = s.Hitches.Select(h => new HitchInfo(h.TickMs, h.DurationMs, h.Kind.ToString(), h.DisplacementPx)).ToArray(),
        Markers = s.Markers.Select(m => new MarkerDto(m.TickMs, m.Label)).ToArray(),
        Overhead = s.Overhead.Select(o => new ValuePointDto(o.TickMs, o.Value)).ToArray(),
        UsbSuspend = ToNullable(s.UsbSuspend),
        FreshInstall = ToNullable(s.FreshInstall),
        UptimeDays = ToNullable(s.UptimeDays),
        DefenderAgeDays = ToNullable(s.DefenderAgeDays),
        Findings = s.EnvironmentFindings.Select(f => new EnvFindingDto(f.Id, f.Severity, f.Text)).ToArray(),
    };
}
