namespace ServiceLib.Models.Dto;

[Serializable]
public class SpeedTestResult
{
    public ServiceLib.Services.TermitusProbeOutcome? ProbeOutcome { get; set; }

    public string? IndexId { get; set; }

    public string? Delay { get; set; }

    public string? Speed { get; set; }

    public string? IpInfo { get; set; }
}
