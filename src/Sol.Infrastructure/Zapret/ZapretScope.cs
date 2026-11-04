namespace Sol.Infrastructure.Zapret;

internal static class ZapretScope
{
    public static string[] Apply(List<string> arguments,ZapretOptions options,bool vpnConnected,string directory)
    {
        vpnConnected = options.AutoPreferVpn && vpnConnected;
        static string[] Lines(string? text)
        {
            if(string.IsNullOrEmpty(text)) return [];
            if(text.Length>1_000_000) throw new InvalidOperationException("Список правил ZAPRET слишком большой.");
            return text.Split('\n');
        }
        var mixed=ZapretRuleTargets.Canonical(Lines(options.MixedHostList));
        var included=ZapretRuleTargets.Canonical(Lines(options.RuleHostList).Concat(vpnConnected ? [] : Lines(mixed)));
        return Apply(arguments,options.Global,included,vpnConnected ? mixed : null,directory);
    }
    // Preserve service-specific sections, then reuse the last strategy for other hosts.
    // Global scope broadens the domain selection, not the protocols understood by a preset.
    public static string[] Apply(List<string> arguments, bool global, string? ruleHostList,string? excludedHosts,string directory)
    {
        if (!global && string.IsNullOrEmpty(ruleHostList)) return AddExclusions(arguments,excludedHosts,directory);
        var hostlist = global ? null : ZapretRuleTargets.WriteHostList(ruleHostList,directory);
        var sections = new List<List<string>> { new() };
        foreach (var argument in arguments)
            if (argument == "--new") sections.Add(new()); else sections[^1].Add(argument);
        foreach (var protocol in new[] { "tls", "quic" })
        {
            var section = sections.LastOrDefault(s => s.Any(a => a.StartsWith("--filter-l7=", StringComparison.Ordinal) &&
                a["--filter-l7=".Length..].Split(',').Contains(protocol)) && s.Any(a => a.StartsWith("--lua-desync=")));
            if (section == null) continue;
            var start = section.FindIndex(a => a.StartsWith("--filter-", StringComparison.Ordinal));
            var fallback = section.Skip(start).Where(a => !a.StartsWith("--hostlist", StringComparison.Ordinal) &&
                !a.StartsWith("--ipset", StringComparison.Ordinal)).ToArray();
            arguments.Add("--new");
            arguments.AddRange(fallback);
            if (hostlist != null) arguments.Add("--hostlist=" + hostlist);
        }
        return AddExclusions(arguments,excludedHosts,directory);
    }
    private static string[] AddExclusions(List<string> arguments,string? excludedHosts,string directory)
    {
        var file=ZapretRuleTargets.WriteHostList(excludedHosts,directory);
        if(file==null) return arguments.ToArray();
        var result=new List<string>();var processing=false;
        foreach(var argument in arguments)
        {
            if(argument=="--new")
            { if(processing) result.Add("--hostlist-exclude="+file);processing=false; }
            if(argument.StartsWith("--lua-desync=")) processing=true;
            result.Add(argument);
        }
        if(processing) result.Add("--hostlist-exclude="+file);
        return result.ToArray();
    }
}
