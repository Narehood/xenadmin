namespace XcpNgCenter.Shell.Services.Performance;

public static class PerformanceValueFormatter
{
    public static string Format(double value, string? units = null, string? seriesId = null)
    {
        // Keep plot scales compatible with disk and other byte rates on mixed graphs.
        // RrdSeries has already normalized MiB/s. Xen reports byte rates when the
        // PIF/VIF metadata is missing, and error counters have a different suffix.
        if (seriesId != null && IsNetworkThroughput(seriesId))
        {
            if (units is null or "" or "unknown" or "B/s" or "bytes/s" or "MiB/s")
            {
                value *= 8;
                units = "bps";
            }
            else if (units is "b/s" or "bits/s")
                units = "bps";
        }

        if (!double.IsFinite(value) || value < 0)
            return "—";
        if (units == "bps")
        {
            if (value >= 1_000_000_000_000) return $"{value / 1_000_000_000_000:0.##} Tbps";
            if (value >= 1_000_000_000) return $"{value / 1_000_000_000:0.##} Gbps";
            if (value >= 1_000_000) return $"{value / 1_000_000:0.##} Mbps";
            if (value >= 1_000) return $"{value / 1_000:0.##} Kbps";
            return $"{value:0.##} bps";
        }
        if (units == "bytes")
        {
            if (value >= 1L << 40) return $"{value / (1L << 40):0.##} TiB";
            if (value >= 1L << 30) return $"{value / (1L << 30):0.##} GiB";
            if (value >= 1L << 20) return $"{value / (1L << 20):0.##} MiB";
            if (value >= 1L << 10) return $"{value / (1L << 10):0.##} KiB";
            return $"{value:0.##} B";
        }
        if (value >= 1_000_000_000) return $"{value / 1_000_000_000:0.##}G";
        if (value >= 1_000_000) return $"{value / 1_000_000:0.##}M";
        if (value >= 1_000) return $"{value / 1_000:0.##}K";
        return $"{value:0.##}";
    }

    private static bool IsNetworkThroughput(string id)
    {
        var leaf = id.AsSpan(id.LastIndexOf(':') + 1);
        return leaf.Length > "pif__rx".Length
            && (leaf.StartsWith("pif_", StringComparison.Ordinal) || leaf.StartsWith("vif_", StringComparison.Ordinal))
            && (leaf.EndsWith("_rx", StringComparison.Ordinal) || leaf.EndsWith("_tx", StringComparison.Ordinal));
    }
}
