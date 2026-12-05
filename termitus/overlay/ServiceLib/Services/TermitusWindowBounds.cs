namespace ServiceLib.Services;

/// <summary>Ordinary window limits in device-independent units; no native fullscreen maximum.</summary>
public readonly record struct TermitusWindowLimits(double MinWidth, double MinHeight, double MaxWidth, double MaxHeight);

public static class TermitusWindowBounds
{
    public static TermitusWindowLimits ForWorkingArea(double pixelWidth, double pixelHeight, double scaling,
        double frameWidth = 0, double frameHeight = 0)
    {
        if (!double.IsFinite(pixelWidth) || !double.IsFinite(pixelHeight) || pixelWidth <= 0 || pixelHeight <= 0)
            return new(780, 600, 1100, 800); // Screen metadata is not available during early startup.
        if (!double.IsFinite(scaling) || scaling <= 0) scaling = 1;
        if (!double.IsFinite(frameWidth) || frameWidth < 0) frameWidth = 0;
        if (!double.IsFinite(frameHeight) || frameHeight < 0) frameHeight = 0;
        var width = Math.Max(1, pixelWidth / scaling - frameWidth);
        var height = Math.Max(1, pixelHeight / scaling - frameHeight);
        return new(Math.Min(780, width), Math.Min(600, height), Math.Min(1100, width), Math.Min(800, height));
    }
}
