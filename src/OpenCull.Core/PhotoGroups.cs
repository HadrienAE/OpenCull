namespace OpenCull.Core;

public sealed record PhotoGroup(string Id, IReadOnlyList<string> Members, bool Manual);

public enum GroupingLevel { Moderate, High, VeryHigh }

public sealed record GroupingFeature(
    string Path, DateTime? CapturedAt, ulong DifferenceHash, double[] Histogram, double[] Spatial,
    double AspectRatio = 0)
{
    public CaptureInfo? Capture { get; init; }
    public double? HorizontalContrast { get; init; }
}

public sealed record GroupingResult(IReadOnlyList<PhotoGroup> Groups, IReadOnlyList<string> Warnings);

/// <summary>Bounded complete-link grouping in capture order, with no elapsed-time cutoff.</summary>
public sealed class PhotoGrouping
{
    public IReadOnlyList<PhotoGroup> Analyze(IReadOnlyList<GroupingFeature> features,
        IReadOnlyList<PhotoGroup>? previous = null, CancellationToken cancellationToken = default,
        GroupingLevel level = GroupingLevel.High)
    {
        if (!Enum.IsDefined(level)) { throw new ArgumentOutOfRangeException(nameof(level)); }
        var validPaths = features.Select(feature => feature.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var preserved = (previous ?? []).Where(group => group.Manual)
            .Select(group => group with { Members = group.Members.Where(validPaths.Contains).ToArray() })
            .Where(group => group.Members.Count > 0).ToList();
        var reserved = preserved.SelectMany(group => group.Members).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ordered = features.Where(feature => !reserved.Contains(feature.Path))
            .OrderBy(feature => feature.CapturedAt ?? DateTime.MaxValue).ThenBy(feature => feature.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        Partition(ordered, GroupingLevel.Moderate);
        Validate(preserved, validPaths);
        return preserved;

        // A stricter level can only split a parent group. Never compare across its
        // boundaries, even when looking ahead past a single alternate framing.
        void Partition(IReadOnlyList<GroupingFeature> frames, GroupingLevel stage)
        {
            var limits = stage switch
            {
                GroupingLevel.Moderate => new Limits(1.5, 28, 8.0, null),
                GroupingLevel.High => new Limits(1.2, 18, 4.8, 1.10, AllowMotion: true),
                GroupingLevel.VeryHigh => new Limits(0.55, 8, 1.3, 1.05),
                _ => throw new ArgumentOutOfRangeException(nameof(level))
            };
            var current = new List<GroupingFeature>();
            void Finish()
            {
                if (current.Count == 0) { return; }
                if (current.Count > 1 && stage != level)
                {
                    Partition(current, stage == GroupingLevel.Moderate ? GroupingLevel.High : GroupingLevel.VeryHigh);
                    current.Clear();
                    return;
                }
                preserved.Add(new(Guid.NewGuid().ToString("N"), current.Select(feature => feature.Path).ToArray(), false));
                current.Clear();
            }

            // Try the closest chronological neighbor first. Every other member
            // must also match, so intermediate frames cannot bridge unrelated scenes.
            for (var index = 0; index < frames.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = frames[index];
                if (current.Count == 64) { Finish(); }
                for (var i = current.Count - 1; i >= 0; i--)
                {
                    if (Similar(current[i], candidate, limits)) { continue; }
                    if (stage == GroupingLevel.Moderate && MatchesReverseView(current, candidate)) { break; }
                    // A single alternate framing can interrupt a burst of near duplicates.
                    // Prefer a consecutive pair if the next frame matches the interruption.
                    if (stage == GroupingLevel.VeryHigh && index + 1 < frames.Count
                        && !Similar(candidate, frames[index + 1], limits)
                        && current.All(member => Similar(member, frames[index + 1], limits)))
                    {
                        current.Add(frames[++index]);
                        // Finish the uninterrupted run before returning to the skipped frame.
                        while (current.Count < 64 && index + 1 < frames.Count &&
                               current.All(member => Similar(member, frames[index + 1], limits)))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            current.Add(frames[++index]);
                        }
                        Finish();
                        break;
                    }
                    Finish();
                    break;
                }
                current.Add(candidate);
            }

            Finish();
        }
    }

    private readonly record struct Limits(double Histogram, int Hash, double Spatial, double? MaxRatio, bool AllowMotion = false);

    private static bool Similar(GroupingFeature a, GroupingFeature b, Limits limits)
    {
        if (a.Histogram.Length != 24 || b.Histogram.Length != 24 || a.Spatial.Length != 48 || b.Spatial.Length != 48) { return false; }
        var hash = System.Numerics.BitOperations.PopCount(a.DifferenceHash ^ b.DifferenceHash);
        if (limits.MaxRatio is { } ratio)
        {
            if (hash > 24 && !limits.AllowMotion) { return false; }
            if (a.AspectRatio > 0 && b.AspectRatio > 0 &&
                ((a.AspectRatio < 1) != (b.AspectRatio < 1) ||
                 Math.Max(a.AspectRatio, b.AspectRatio) > ratio * Math.Min(a.AspectRatio, b.AspectRatio)))
            { return false; }
        }
        var histogram = 0.0;
        for (var index = 0; index < 24; index++) { histogram += Math.Abs(a.Histogram[index] - b.Histogram[index]); }
        // A shift in fine detail can disrupt point samples while leaving the
        // larger edges intact. Require both stable contrast and visible edges.
        if (limits.AllowMotion && hash > limits.Hash && hash <= 36 && histogram <= 1.35
            && a.HorizontalContrast is >= 10 and double leftContrast
            && b.HorizontalContrast is >= 10 and double rightContrast
            && Math.Max(leftContrast, rightContrast) <= 1.05 * Math.Min(leftContrast, rightContrast)
            && MatchesStableEdges(a.Spatial, b.Spatial))
        {
            return true;
        }
        if (histogram > limits.Histogram)
        {
            // Exposure changes can move a whole sky across a histogram bin boundary.
            // Keep the near-duplicate mode strict and require independent structural evidence.
            return (limits.AllowMotion || limits.MaxRatio is null) && hash <= 18
                && MatchesLightingChange(a, b);
        }
        // A shared horizon can dominate both the color grid and the hash.
        // Ignore small gradients where noise makes ratios unreliable.
        var contrastRatio = double.PositiveInfinity;
        if (a.HorizontalContrast is { } left && b.HorizontalContrast is { } right)
        {
            var strongest = Math.Max(left, right);
            if (strongest >= 10) { contrastRatio = strongest / Math.Max(1, Math.Min(left, right)); }
            if (strongest >= 10 && contrastRatio > 2.5 && histogram > 0.65) { return false; }
        }
        if (limits.MaxRatio is null)
        {
            return MatchesScene(a, b, limits, hash);
        }
        // A small subject shift can flip many point samples. Require close
        // agreement on all three other cues before relaxing the hash check.
        var spatialLimit = limits.Spatial;
        if (hash > limits.Hash)
        {
            // Only detailed surfaces with stable contrast justify a larger hash
            // distance. High must also accept pairs that pass this stricter check.
            var stableDetail = hash <= 24 && histogram <= 0.55 && contrastRatio <= 1.1;
            if (limits.AllowMotion && histogram <= 0.45 && contrastRatio <= 1.2) { spatialLimit = 1.8; }
            else if (stableDetail) { spatialLimit = 1.3; }
            else { return false; }
        }
        var spatial = 0.0;
        for (var index = 0; index < 48; index++)
        {
            spatial += Math.Abs(a.Spatial[index] - b.Spatial[index]);
            if (spatial > spatialLimit) { return false; }
        }

        return true;
    }

    private static bool MatchesStableEdges(double[] first, double[] second)
    {
        double error = 0, strength = 0;
        for (var i = 0; i < 48; i++)
        {
            if (i % 12 >= 9) { continue; }
            var a = first[i + 3] - first[i];
            var b = second[i + 3] - second[i];
            error += (a - b) * (a - b);
            strength += a * a + b * b;
        }
        // Across 36 channel differences, cap RMS error at 10 brightness levels.
        return strength > 0 && error * 255 * 255 <= 36 * 100 && error <= 0.25 * strength;
    }

    // Opposite viewpoints can reverse a composition. Require agreement from the
    // whole burst and at least one strong match to avoid merging unrelated pairs.
    private static bool MatchesReverseView(List<GroupingFeature> group, GroupingFeature candidate)
    {
        if (group.Count < 2 || candidate.Spatial.Length != 48 || candidate.Histogram.Length != 24 ||
            candidate.HorizontalContrast is not double contrast || contrast < 10) { return false; }

        // Reverse each row of horizontal comparisons and invert gradient direction.
        ulong reversed = 0;
        for (var bit = 0; bit < 64; bit++)
        {
            reversed |= ((~candidate.DifferenceHash >> (bit ^ 7)) & 1UL) << bit;
        }

        var strong = false;
        foreach (var member in group)
        {
            if (member.Spatial.Length != 48 || member.Histogram.Length != 24 || member.HorizontalContrast is not double other ||
                Math.Max(contrast, other) > 1.25 * Math.Min(contrast, other)) { return false; }
            var distance = System.Numerics.BitOperations.PopCount(member.DifferenceHash ^ reversed);
            if (distance > 28) { return false; }

            // Normalized correlation discounts global brightness and contrast changes.
            double x = 0, y = 0, xx = 0, yy = 0, direct = 0, mirrored = 0;
            for (var cell = 0; cell < 16; cell++)
            {
                var a = Luminance(member.Spatial, cell);
                var b = Luminance(candidate.Spatial, cell);
                x += a;
                y += b;
                xx += a * a;
                yy += b * b;
                direct += a * b;
                mirrored += a * Luminance(candidate.Spatial, cell ^ 3);
            }
            var scale = Math.Sqrt((xx - x * x / 16) * (yy - y * y / 16));
            if (!(scale > 0.01) || mirrored - direct < 0.2 * scale) { return false; }
            var correlation = (mirrored - x * y / 16) / scale;
            if (correlation < 0.6) { return false; }
            strong |= distance <= 20 && correlation >= 0.75;
        }
        return strong;

        static double Luminance(double[] rgb, int cell) =>
            0.2126 * rgb[cell * 3] + 0.7152 * rgb[cell * 3 + 1] + 0.0722 * rgb[cell * 3 + 2];
    }

    private static bool MatchesScene(GroupingFeature a, GroupingFeature b, Limits limits, int hash)
    {
        // Compare frame shapes independently of rotation, but avoid matching panoramas to standard frames.
        if (a.AspectRatio > 0 && b.AspectRatio > 0)
        {
            var first = Math.Max(a.AspectRatio, 1 / a.AspectRatio);
            var second = Math.Max(b.AspectRatio, 1 / b.AspectRatio);
            if (Math.Max(first, second) > 1.5 * Math.Min(first, second)) { return false; }
        }

        // Reframing can disrupt either the point samples or the colour grid, but not both.
        // A similar palette alone cannot compensate for strongly conflicting gradients.
        if (hash > 36) { return false; }
        var maxDistance = hash <= limits.Hash ? limits.Spatial : 4.5;
        double distance = 0, energy = 0;
        for (var i = 0; i < 48; i++)
        {
            var delta = a.Spatial[i] - b.Spatial[i];
            distance += Math.Abs(delta);
            if (distance > maxDistance) { return false; }
            // Compare horizontal RGB gradients in the cached 4x4 grid, skipping row boundaries.
            if (i % 12 >= 9) { continue; }
            var change = delta - (a.Spatial[i + 3] - b.Spatial[i + 3]);
            energy += change * change;
        }

        if (a.HorizontalContrast is not double left || b.HorizontalContrast is not double right)
        {
            return hash <= limits.Hash;
        }

        // In low-detail scenes a shared horizon can hide a different foreground.
        var tolerance = Math.Max(left, right) < 10 ? 0.55 : 0.75;
        var allowed = Math.Max(4, tolerance * (left + right));
        return energy * 255 * 255 <= 36 * allowed * allowed;
    }

    private static bool MatchesLightingChange(GroupingFeature a, GroupingFeature b)
    {
        if (a.HorizontalContrast is not { } left || b.HorizontalContrast is not { } right
            || Math.Min(left, right) < 2 || Math.Max(left, right) > 1.25 * Math.Min(left, right)
            || Math.Min(a.AspectRatio, b.AspectRatio) <= 0
            || (a.AspectRatio < 1) != (b.AspectRatio < 1)
            || Math.Max(a.AspectRatio, b.AspectRatio) > 1.10 * Math.Min(a.AspectRatio, b.AspectRatio))
        { return false; }

        // Remove one global brightness offset, keeping local and colour differences.
        // The 4x4 RGB grid is already cached, so this needs no additional JPEG decoding.
        Span<double> channels = stackalloc double[3];
        channels.Clear();
        double sum = 0, squares = 0;
        for (var i = 0; i < a.Spatial.Length; i++)
        {
            var delta = (a.Spatial[i] - b.Spatial[i]) * 255;
            channels[i % 3] += delta;
            sum += delta;
            squares += delta * delta;
        }
        // Exposure changes mostly move channels together. Reject a change of palette.
        var range = Math.Max(channels[0], Math.Max(channels[1], channels[2]))
            - Math.Min(channels[0], Math.Min(channels[1], channels[2]));
        if (range / 16 > 10) { return false; }
        var mean = sum / a.Spatial.Length;
        var variance = squares / a.Spatial.Length - mean * mean;
        if (Math.Abs(mean) > 20 || variance > 16 * 16) { return false; }

        // Earth mover's distance counts how far colours shifted across adjacent bins.
        double distance = 0;
        for (var channel = 0; channel < 3; channel++)
        {
            double balance = 0;
            for (var bin = 0; bin < 7; bin++)
            {
                var index = channel * 8 + bin;
                balance += a.Histogram[index] - b.Histogram[index];
                distance += Math.Abs(balance);
            }
        }
        return distance <= 2;
    }

    public static IReadOnlyList<PhotoGroup> Merge(IReadOnlyList<PhotoGroup> groups, IEnumerable<string> ids)
    {
        var selected = ids.ToHashSet(StringComparer.Ordinal);
        var members = groups.Where(group => selected.Contains(group.Id)).SelectMany(group => group.Members).ToArray();
        if (selected.Count < 2 || groups.Count(group => selected.Contains(group.Id)) != selected.Count)
        {
            throw new ArgumentException(UiText.Get("Sélectionnez au moins deux groupes existants."));
        }

        return groups.Where(group => !selected.Contains(group.Id))
            .Append(new PhotoGroup(Guid.NewGuid().ToString("N"), members, true)).ToArray();
    }

    public static IReadOnlyList<PhotoGroup> Split(IReadOnlyList<PhotoGroup> groups, string id, IEnumerable<string> paths)
    {
        var group = groups.Single(group => group.Id == id);
        var selected = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0 || selected.Any(path => !group.Members.Contains(path, StringComparer.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(UiText.Get("Sélection de membres invalide."));
        }

        var result = groups.Where(item => item.Id != id).ToList();
        var remainder = group.Members.Where(path => !selected.Contains(path)).ToArray();
        if (remainder.Length > 0) { result.Add(group with { Members = remainder, Manual = true }); }
        result.AddRange(group.Members.Where(selected.Contains).Select(path =>
            new PhotoGroup(Guid.NewGuid().ToString("N"), [path], true)));
        return result;
    }

    public static void Validate(IReadOnlyList<PhotoGroup> groups, IReadOnlySet<string> validPaths)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            if (string.IsNullOrWhiteSpace(group.Id) || !ids.Add(group.Id) || group.Members.Count == 0
                || group.Members.Any(path => !validPaths.Contains(path) || !members.Add(path)))
            {
                throw new InvalidDataException(UiText.Get("Les groupes contiennent des membres dupliqués ou inconnus."));
            }
        }
    }
}
