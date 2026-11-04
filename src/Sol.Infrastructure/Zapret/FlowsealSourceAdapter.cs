using System.Text;
using System.Text.RegularExpressions;

namespace Sol.Infrastructure.Zapret;

// Data-only translation. Batch commands are never executed; only reviewed option grammars are accepted.
internal static class FlowsealSourceAdapter
{
    private static bool Match(string value, string pattern) => Regex.IsMatch(value, "\\A(?:" + pattern + ")\\z", RegexOptions.CultureInvariant);
    private static string Require(string value, string pattern)
        => Match(value, pattern) ? value : throw new InvalidDataException("Неподдерживаемое значение Flowseal: " + value);
    internal static bool AssetPath(string path) => Match(path, @"(?:lists/[a-z0-9_-]+\.txt|bin/[a-zA-Z0-9_-]+\.bin)");
    private static string Ports(string value)
    {
        Require(value, @"[0-9,-]{1,100}");
        foreach (var range in value.Split(','))
        {
            var pair = range.Split('-');
            if (pair.Length is < 1 or > 2 || pair.Any(p => !int.TryParse(p,out var n) || n is < 1 or > 65535) ||
                (pair.Length == 2 && int.Parse(pair[0]) > int.Parse(pair[1]))) throw new InvalidDataException("Недопустимый диапазон портов.");
        }
        return value;
    }

    internal static CommunityProfile Parse(string filename, byte[] bytes, string commit, Func<string, string> asset)
    {
        Require(filename, @"general(?: \([A-Z0-9 ]+\))?\.bat");
        var text = new UTF8Encoding(false, true).GetString(bytes).Replace("\r", "");
        if (text.Contains("altorder=1") || text.Contains("--dpi-desync=syndata"))
            throw new InvalidDataException("altorder / SYN-фаза не поддерживаются адаптером zapret2.");
        var marker = "\"%BIN%winws.exe\"";
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) throw new InvalidDataException("Не найдена команда winws.exe.");
        var command = text[(start + marker.Length)..].Replace("^\n", "").Replace("^!", "!");
        const string token = "--[a-zA-Z0-9-]+(?:=(?:\"[^\"]*\"|[^\\s]+))?";
        if (!string.IsNullOrWhiteSpace(Regex.Replace(command, token, ""))) throw new InvalidDataException("Неизвестный синтаксис BAT.");
        var globals = new List<string>();var sections = new List<List<string>> { new() };
        foreach (Match match in Regex.Matches(command, token))
        {
            var arg = match.Value;
            if (arg.StartsWith("--wf-"))
            {
                arg = arg.Replace(",%GameFilterTCP%", "").Replace(",%GameFilterUDP%", "");
                if (!Match(arg, @"--wf-(tcp|udp)=[0-9,-]+")) throw new InvalidDataException("Неизвестный фильтр перехвата.");
                Ports(arg.Split('=',2)[1]);
                globals.Add(arg.Replace("--wf-tcp=", "--wf-tcp-out=").Replace("--wf-udp=", "--wf-udp-out="));
            }
            else if (arg == "--new") sections.Add(new());else sections[^1].Add(arg);
        }
        if (globals.Count != 2) throw new InvalidDataException("Не найдены фильтры TCP/UDP.");
        var blobs = new Dictionary<string, string>();var output = new List<string>();
        string Blob(string v)
        {
            if (v.StartsWith("%BIN%"))
            {
                var path = "bin/" + v[5..];
                if (!AssetPath(path)) throw new InvalidDataException("Недопустимый путь blob.");
                var name = "flow_" + Regex.Replace(Path.GetFileNameWithoutExtension(path).ToLowerInvariant(), "[^a-z0-9_]", "_");
                blobs[name] = asset(path);return name;
            }
            Require(v, "0x[0-9a-fA-F]{2,8192}");
            if (v.Length % 2 != 0) throw new InvalidDataException("Некорректный hex blob.");
            return v;
        }
        foreach (var section in sections)
        {
            if (section.Any(a => a is "--filter-tcp=%GameFilterTCP%" or "--filter-udp=%GameFilterUDP%")) continue;
            var flags = new Dictionary<string, List<string>>();var filters = new List<string>();
            foreach (var arg in section)
            {
                var parts = arg.Split('=', 2);if (parts.Length != 2) throw new InvalidDataException("Нет значения параметра.");
                var k = parts[0];var v = parts[1].Trim('"');
                if (k.StartsWith("--dpi-desync") || k == "--ip-id")
                { if (!flags.TryGetValue(k, out var values)) flags[k] = values = [];values.Add(v);continue; }
                if (k is "--filter-tcp" or "--filter-udp") v = Ports(v);
                else if (k == "--filter-l7") v = Require(v, "discord,stun|quic|tls|http|tls,http|http,tls");
                else if (k == "--filter-l3") v = Require(v, "ipv[46]");
                else if (k == "--hostlist-domains") v = Require(v, "[a-zA-Z0-9.,-]{1,200}");
                else if (k is "--hostlist" or "--hostlist-exclude" or "--ipset" or "--ipset-exclude")
                {
                    if (!v.StartsWith("%LISTS%")) throw new InvalidDataException("Недопустимый список.");
                    var path = "lists/" + v[7..];if (!AssetPath(path)) throw new InvalidDataException("Недопустимый путь списка.");
                    v = asset(path);
                }
                else throw new InvalidDataException("Неподдерживаемый параметр: " + k);
                filters.Add(k + "=" + v);
            }
            var supported = new HashSet<string>(("--dpi-desync --dpi-desync-repeats --dpi-desync-fake-quic --dpi-desync-fake-discord --dpi-desync-fake-stun --dpi-desync-fake-tls --dpi-desync-fake-http --dpi-desync-fake-tls-mod --dpi-desync-fooling --dpi-desync-badseq-increment --dpi-desync-split-pos --dpi-desync-split-seqovl --dpi-desync-split-seqovl-pattern --dpi-desync-hostfakesplit-mod --dpi-desync-fakedsplit-pattern --ip-id").Split(' '));
            if (flags.Keys.Any(k => !supported.Contains(k))) throw new InvalidDataException("Неподдерживаемые параметры стратегии.");
            string Last(string k, string fallback = "") => flags.TryGetValue(k, out var values) ? values[^1] : fallback;
            string Number(string k, string fallback) => Require(Last(k, fallback), @"-?[0-9]{1,8}");
            var udp = filters.Any(a => a.StartsWith("--filter-udp="));
            var voice = filters.Contains("--filter-l7=discord,stun");
            var explicitL7 = filters.FirstOrDefault(a => a.StartsWith("--filter-l7="))?[12..];
            string[] protocols = voice ? ["discord", "stun"] : udp ? ["quic"] : explicitL7 != null ? explicitL7.Split(',') : filters.Any(a => a.StartsWith("--filter-tcp=80,")) ? ["tls", "http"] : ["tls"];
            if (udp && explicitL7 is not (null or "quic" or "discord,stun")) throw new InvalidDataException("Неподдерживаемая комбинация UDP/L7.");
            if (!udp && protocols.Any(p => p is not ("tls" or "http"))) throw new InvalidDataException("Неподдерживаемая комбинация TCP/L7.");
            foreach (var protocol in protocols)
            {
                var current = filters.Where(a => !a.StartsWith("--filter-l7=")).ToList();
                current.AddRange(["--filter-l7=" + protocol, "--out-range=-d10", "--payload=" + (protocol switch { "tls" => "tls_client_hello", "http" => "http_req", "quic" => "quic_initial", "discord" => "discord_ip_discovery", _ => "stun" })]);
                var fooling = new List<string>();
                foreach (var f in Last("--dpi-desync-fooling").Split(','))
                    switch (f)
                    {
                        case "": break;
                        case "ts": fooling.Add("tcp_ts=-600000");break;
                        case "md5sig": fooling.Add("tcp_md5");break;
                        case "badseq": fooling.AddRange(["tcp_seq=" + Number("--dpi-desync-badseq-increment", "-10000"), "tcp_ack=-66000"]);break;
                        default: throw new InvalidDataException("Неизвестный fooling.");
                    }
                var ipid = Last("--ip-id");if (ipid.Length > 0) fooling.Add("ip_id=" + Require(ipid, "zero"));
                var repeats = Number("--dpi-desync-repeats", "1");
                if (!int.TryParse(repeats, out var repeatCount) || repeatCount is < 1 or > 32) throw new InvalidDataException("Недопустимое repeats.");
                foreach (var mode in Last("--dpi-desync").Split(','))
                {
                    var parameters = new List<string>();
                    if (mode == "fake")
                    {
                        var fakeValues = flags.GetValueOrDefault("--dpi-desync-fake-" + protocol) ?? [""];
                        foreach (var fake in fakeValues)
                        {
                            if (fake.Length == 0 && protocol is "discord" or "stun") throw new InvalidDataException("Не задан поддерживаемый fake blob для голоса.");
                            string fakeBlob;
                            if (fake == "!" && protocol == "tls") { current.Add("--lua-desync=tls_client_hello_clone:blob=flow_clone");fakeBlob = "flow_clone"; }
                            else fakeBlob = fake.Length == 0 ? "fake_default_" + protocol : Blob(fake);
                            parameters = ["blob=" + fakeBlob, "repeats=" + repeats, .. fooling];
                            var mod = Last("--dpi-desync-fake-tls-mod");
                            if (protocol == "tls" && mod.Length > 0 && mod != "none") parameters.Add("tls_mod=" + Require(mod, @"(?:rnd|rndsni|dupsid|padencap|sni=[a-zA-Z0-9.-]{1,253})(?:,(?:rnd|rndsni|dupsid|padencap|sni=[a-zA-Z0-9.-]{1,253}))*"));
                            current.Add("--lua-desync=fake:" + string.Join(':', parameters));
                        }
                        continue;
                    }
                    if (mode is "multisplit" or "multidisorder" or "fakedsplit")
                    {
                        parameters.Add("pos=" + Require(Last("--dpi-desync-split-pos", "2"), @"(?:[0-9]{1,5}|midsld|sniext\+[0-9]{1,3})(?:,(?:[0-9]{1,5}|midsld|sniext\+[0-9]{1,3}))*"));
                        if (Last("--dpi-desync-split-seqovl").Length > 0) parameters.Add("seqovl=" + Number("--dpi-desync-split-seqovl", "0"));
                        if (Last("--dpi-desync-split-seqovl-pattern").Length > 0) parameters.Add("seqovl_pattern=" + Blob(Last("--dpi-desync-split-seqovl-pattern")));
                        if (mode == "fakedsplit")
                        {
                            parameters.AddRange(fooling);parameters.Add("repeats=" + repeats);
                            if (Last("--dpi-desync-fakedsplit-pattern").Length > 0) parameters.Add("pattern=" + Blob(Last("--dpi-desync-fakedsplit-pattern")));
                        }
                        else if (ipid.Length > 0) parameters.Add("ip_id=" + ipid);
                    }
                    else if (mode == "hostfakesplit") parameters.AddRange(new[] { Require(Last("--dpi-desync-hostfakesplit-mod", "host=www.google.com"), @"host=[a-zA-Z0-9.-]{1,253}") }.Concat(fooling).Append("repeats=" + repeats));
                    else throw new InvalidDataException("Неизвестный режим desync: " + mode);
                    current.Add("--lua-desync=" + mode + ":" + string.Join(':', parameters));
                }
                if (output.Count > 0) output.Add("--new");output.AddRange(current);
            }
        }
        globals.AddRange(["--lua-init=@{ROOT}/lua/zapret-lib.lua", "--lua-init=@{ROOT}/lua/zapret-antidpi.lua"]);
        globals.AddRange(blobs.Select(b => "--blob=" + b.Key + ":@" + b.Value));globals.AddRange(output);
        if (globals.Count > 512 || !globals.Any(a => a.StartsWith("--filter-tcp="))) throw new InvalidDataException("Некорректный размер стратегии.");
        var slug = Regex.Replace(filename[..^4].ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        var args = globals.ToArray();
        return new("online.flowseal." + slug + "." + OnlineZapretCatalog.ArgumentHash(args), filename[..^4].Replace("general", "Flowseal"),
            FlowsealCatalog.Repository + " " + commit[..7] + " · MIT", "Получена с GitHub. Адаптация winws1 → zapret2, Game Filter выключен. Проверяй на своей сети.", args);
    }
}
