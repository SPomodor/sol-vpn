namespace Sol.Core.Zapret;
public enum ProbeOutcome { Passed, Failed, Timeout, Unsupported }
public sealed record ProbeSignal(ProbeOutcome Outcome, string Detail)
{
    public bool Passed => Outcome == ProbeOutcome.Passed;
    public bool Scored => Outcome != ProbeOutcome.Unsupported;
    public string Label => Outcome switch { ProbeOutcome.Passed => "OK", ProbeOutcome.Timeout => "Время", ProbeOutcome.Unsupported => "—", _ => "Ошибка" };
}
public sealed record HostProbeResult(string Domain, ProbeSignal Tls12, ProbeSignal Tls13, ProbeSignal Https)
{
    public int Weighted => (Tls12.Passed ? 1 : 0) + (Tls13.Passed ? 1 : 0) + (Https.Passed ? 3 : 0);
    public int Maximum => (Tls12.Scored ? 1 : 0) + (Tls13.Scored ? 1 : 0) + (Https.Scored ? 3 : 0);
    public int Successes => (Tls12.Passed ? 1 : 0) + (Tls13.Passed ? 1 : 0) + (Https.Passed ? 1 : 0);
    public bool Perfect => Https.Passed && (!Tls12.Scored || Tls12.Passed) && (!Tls13.Scored || Tls13.Passed);
}
public enum ProbeScope { Both, Discord, YouTube }

