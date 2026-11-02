using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.FSharp.Core;
using StutterScope.Core;
using StutterScope.Probes;

namespace StutterScope.Bridge;

/// <summary>Session verdict flattened to UI-ready strings.</summary>
public sealed record SessionVerdictDto(
    int HitchCount,
    int AfterIdleCount,
    int ManualMarkerCount,
    bool? FreshInstall,
    double? UptimeDays,
    string ClassificationSummary,
    AttributionDto[] StandingSuspects,
    string[] RuledOutLines,
    string[] FindingLines,
    bool CopyFixEnabled);

/// <summary>
/// The only type the WinUI app talks to. Wraps the F# ProbeHost so that the
/// XAML compiler never has to look at an F# assembly.
/// </summary>
public sealed class HostBridge : IDisposable
{
    private readonly ProbeHost _host;

    public HostBridge(string? storeDir = null)
    {
        // F# optional parameter: None is a null FSharpOption reference from C#.
        var dirOption = storeDir is null ? null : FSharpOption<string>.Some(storeDir);
        _host = new ProbeHost(dirOption);
    }

    public void Start() => _host.Start();

    public void Stop() => _host.Stop();

    public LaneDto Snapshot(long rangeMs) => SnapshotMapper.ToDto(_host.Snapshot(rangeMs));

    public List<HitchInfo> NewHitchesSince(long tick) =>
        _host.Lanes.Hitches.Snapshot()
            .Where(h => h.TickMs > tick)
            .Select(h => new HitchInfo(h.TickMs, h.DurationMs, h.Kind.ToString(), h.DisplacementPx))
            .ToList();

    public VerdictDto VerdictFor(long hitchTick)
    {
        var hitch = _host.Lanes.Hitches.Snapshot().FirstOrDefault(h => h.TickMs == hitchTick);
        if (hitch.TickMs != hitchTick)
        {
            throw new ArgumentException($"no hitch with tick {hitchTick}", nameof(hitchTick));
        }
        var verdict = _host.VerdictFor(hitch);
        return ToDto(verdict);
    }

    public void MarkStutter(string label) => _host.MarkStutter(label);

    public SessionVerdictDto SessionVerdict()
    {
        var sv = _host.SessionVerdict();
        var suspects = sv.StandingSuspects
            .Select(a =>
            {
                var line = new StringBuilder();
                line.Append(CultureInfo.InvariantCulture, $"{a.Weight:F2}  {a.Cause}");
                if (!string.IsNullOrEmpty(a.Evidence))
                {
                    line.Append(CultureInfo.InvariantCulture, $" — {a.Evidence}");
                }
                return new AttributionDto(a.Cause, a.Weight, line.ToString());
            })
            .ToArray();

        var ruledOut = sv.RuledOut.Select(r => $"{r.Check} — {r.Evidence}").ToArray();

        var findings = sv.EnvironmentFindings
            .Select(f => f.Severity switch
            {
                "warn" => "⚠ " + f.Text,
                "ok" => "✓ " + f.Text,
                _ => "· " + f.Text,
            })
            .ToArray();

        var summary = new StringBuilder();
        summary.Append(CultureInfo.InvariantCulture, $"{sv.HitchCount} auto-detected hitches ({sv.AfterIdleCount} after-idle)");
        summary.Append(CultureInfo.InvariantCulture, $", {sv.ManualMarkerCount} manual markers");
        if (sv.FreshInstall is { Value: true })
        {
            summary.Append(" · fresh install");
        }
        if (sv.UptimeDays is { Value: var uptime })
        {
            summary.Append(CultureInfo.InvariantCulture, $" · OS age {uptime:F0} days");
        }
        var copyFix = sv.EnvironmentFindings.Any(f => f.Id == "usb-suspend" && f.Severity == "warn");

        return new SessionVerdictDto(
            sv.HitchCount,
            sv.AfterIdleCount,
            sv.ManualMarkerCount,
            sv.FreshInstall is null ? null : sv.FreshInstall.Value,
            sv.UptimeDays is null ? null : sv.UptimeDays.Value,
            summary.ToString(),
            suspects,
            ruledOut,
            findings,
            copyFix);
    }

    private static VerdictDto ToDto(HitchVerdict v) => new(
        v.Hitch.TickMs,
        v.Hitch.DurationMs,
        v.Hitch.Kind.ToString(),
        v.Hitch.DisplacementPx,
        v.Classification.ToString(),
        v.Attributed.Select(a => new AttributionDto(a.Cause, a.Weight, a.Evidence)).ToArray(),
        v.RuledOut.Select(r => new RuledOutDto(r.Check, r.Evidence)).ToArray(),
        v.Notes);

    public static string FormatVerdict(VerdictDto v)
    {
        var wall = DateTime.UtcNow.AddMilliseconds(v.TickMs - Environment.TickCount64);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{wall:HH:mm:ss.fff} · {v.Kind} · {v.DurationMs:F0} ms gap · {v.DisplacementPx:F0} px");
        sb.AppendLine();
        sb.Append("classification: ").Append(v.Classification).AppendLine();
        if (v.Attributed.Length > 0)
        {
            sb.AppendLine("suspects:");
            foreach (var a in v.Attributed)
            {
                sb.Append(CultureInfo.InvariantCulture, $"  {a.Weight:F2}  {a.Cause} — {a.Evidence}").AppendLine();
            }
        }
        if (v.RuledOut.Length > 0)
        {
            sb.AppendLine("ruled out:");
            foreach (var r in v.RuledOut)
            {
                sb.Append(CultureInfo.InvariantCulture, $"  {r.Check} — {r.Evidence}").AppendLine();
            }
        }
        foreach (var n in v.Notes)
        {
            sb.Append("note: ").Append(n).AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    public void Dispose() => _host.Dispose();
}
