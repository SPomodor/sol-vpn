namespace Sol.Infrastructure.Zapret;
public sealed class ZapretPresets(CommunityZapret community)
{
    public IReadOnlyList<ZapretPreset> All => Array.AsReadOnly<ZapretPreset>(community.Presets.Concat(community.IncludeBundled ? new ZapretPreset[] {
        new("balanced", "YouTube + Discord", "Fake + disorder. Отдельная TLS-стратегия для YouTube из официального примера."),
        new("split", "Split", "Разделение TLS-запроса без fake. Альтернатива, если основной пресет не помогает."),
        new("split-2", "Split · позиция 2", "Простое разделение после второго байта, без fake."),
        new("split-sni", "Split · SNI", "Разделение в расширении SNI и внутри имени сайта, без fake."),
        new("disorder", "Disorder", "Отправка частей TLS-запроса в обратном порядке без fake."),
        new("disorder-sni", "Disorder · SNI", "Несколько частей вокруг SNI и имени сайта в обратном порядке."),
        new("fake-only", "Fake · MD5", "Только fake TLS с MD5 и неверным sequence number, без разделения."),
        new("fake-split", "Fake + Split", "Fake TLS, затем разделение настоящего ClientHello."),
        new("fake-disorder", "Fake + Disorder", "Fake TLS, затем обратный порядок частей с двумя точками разреза."),
        new("fakedsplit", "FakedSplit", "Настоящие и поддельные части TLS чередуются; fake защищён MD5."),
        new("fakeddisorder", "FakedDisorder", "Поддельные части и обратный порядок настоящих частей TLS."),
        new("hostfakesplit", "HostFakeSplit", "Подмена имени сайта в fake-частях с разрезом внутри настоящего имени."),
        new("overlap", "Split · overlap 681", "Перекрытие TCP sequence данными встроенного fake TLS. Экспериментально."),
        new("fake-autottl", "Fake + Split · auto TTL", "Fake с автоматическим TTL, затем разделение TLS. Зависит от маршрута."),
        new("legacy", "Исходный TLS", "TCP-стратегия из SOL 0.2. Для сравнения и возврата к прежнему поведению.")
    } : []).ToArray());
    public ZapretPreset Get(string id) => All.FirstOrDefault(p => p.Id == id)
        ?? throw new InvalidOperationException("Неизвестный пресет zapret2.");

    public string[] BuildArguments(string directory, ZapretOptions options, bool vpnConnected = false)
    {
        if(options.PresetId.StartsWith("online.flowseal.") && !FlowsealCatalog.Read(community.FlowsealPath, community.FlowsealAssets, forceIntegrity:true).Any(p=>p.Id==options.PresetId))
            throw new InvalidOperationException("Стратегия Flowseal или её зависимости повреждены. Повтори загрузку с GitHub.");
        _ = Get(options.PresetId);
        if (community.Contains(options.PresetId)) return community.Build(directory, options, vpnConnected);
        string Asset(string relative)
        {
            var path = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) throw new InvalidOperationException("Не найден файл zapret2: " + relative + ". Обнови компоненты scripts/Download-Zapret.ps1.");
            return path;
        }
        var args = new List<string> { "--wf-tcp-out=443", "--lua-init=@" + Asset("lua/zapret-lib.lua"), "--lua-init=@" + Asset("lua/zapret-antidpi.lua") };
        if (options.Quic)
        {
            args.Add("--blob=quic_google:@" + Asset("files/quic_initial_www_google_com.bin"));
            args.Add("--wf-raw-part=@" + Asset("windivert.filter/windivert_part.quic_initial_ietf.txt"));
        }
        if (options.DiscordVoice)
        {
            args.Add("--wf-raw-part=@" + Asset("windivert.filter/windivert_part.discord_media.txt"));
            args.Add("--wf-raw-part=@" + Asset("windivert.filter/windivert_part.stun.txt"));
        }
        void Tls(string hostlist, string[] strategy)
        {
            args.AddRange(["--filter-tcp=443", "--filter-l7=tls", "--hostlist=" + hostlist, "--out-range=-d10", "--payload=tls_client_hello"]);
            args.AddRange(strategy);
        }
        var hosts = Asset("sol-hosts.txt");
        if (options.PresetId == "balanced")
        {
            Tls(Asset("files/list-youtube.txt"), ["--lua-desync=fake:blob=fake_default_tls:tcp_md5:repeats=11:tls_mod=rnd,dupsid,sni=www.google.com", "--lua-desync=multidisorder:pos=1,midsld"]);
            args.Add("--new");
        }
        Tls(hosts, options.PresetId switch
        {
            "split" => ["--lua-desync=multisplit:pos=1,midsld"],
            "split-2" => ["--lua-desync=multisplit:pos=2"],
            "split-sni" => ["--lua-desync=multisplit:pos=sniext+1,midsld"],
            "disorder" => ["--lua-desync=multidisorder:pos=1,midsld"],
            "disorder-sni" => ["--lua-desync=multidisorder:pos=1,sniext+1,host+1,midsld"],
            "fake-only" => ["--lua-desync=fake:blob=fake_default_tls:tcp_md5:tcp_seq=-10000:repeats=6"],
            "fake-split" => ["--lua-desync=fake:blob=fake_default_tls:tcp_md5:tcp_seq=-10000:repeats=6", "--lua-desync=multisplit:pos=1,midsld"],
            "fake-disorder" => ["--lua-desync=fake:blob=fake_default_tls:tcp_md5:tcp_seq=-10000:repeats=6", "--lua-desync=multidisorder:pos=1,midsld"],
            "fakedsplit" => ["--lua-desync=fakedsplit:pos=2:tcp_md5"],
            "fakeddisorder" => ["--lua-desync=fakeddisorder:pos=2:tcp_md5"],
            "hostfakesplit" => ["--lua-desync=hostfakesplit:host=www.google.com:midhost=midsld:tcp_md5"],
            "overlap" => ["--lua-desync=multisplit:pos=2:seqovl=681:seqovl_pattern=fake_default_tls"],
            "fake-autottl" => ["--lua-desync=fake:blob=fake_default_tls:ip_autottl=-1,3-20:ip6_autottl=-1,3-20:tcp_md5:repeats=6", "--lua-desync=multisplit:pos=1,midsld"],
            _ => ["--lua-desync=fake:blob=fake_default_tls:tcp_md5:tcp_seq=-10000:repeats=6", "--lua-desync=multidisorder:pos=midsld"]
        });
        if (options.Quic)
        {
            args.AddRange(["--new", "--filter-udp=443", "--filter-l7=quic", "--hostlist=" + hosts, "--payload=quic_initial", "--lua-desync=fake:blob=quic_google:repeats=11"]);
        }
        if (options.DiscordVoice)
        {
            args.AddRange(["--new", "--filter-l7=stun,discord", "--payload=stun,discord_ip_discovery", "--lua-desync=fake:blob=0x00000000000000000000000000000000:repeats=2"]);
        }
        return ZapretScope.Apply(args, options, vpnConnected, community.HostListDirectory);
    }
}
