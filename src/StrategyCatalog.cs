using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace Zapret2Auto
{
    internal static class TargetCatalog
    {
        public static readonly TargetDef[] All = new TargetDef[]
        {
            new TargetDef("youtube", "YouTube", "YT", "https://www.youtube.com/", "ytcfg",
                Color.FromArgb(255, 100, 116), "Видеосервис YouTube"),
            new TargetDef("discord", "Discord", "DC", "https://discord.com/login", "discord",
                Color.FromArgb(139, 145, 255), "Веб-версия и вход Discord"),
            new TargetDef("x", "X (Twitter)", "X", "https://x.com/", "x.com",
                Color.FromArgb(222, 229, 240), "Социальная сеть X"),
            new TargetDef("rutracker", "RuTracker", "RT", "https://rutracker.org/forum/index.php", "rutracker",
                Color.FromArgb(88, 211, 164), "Крупнейший торрент-форум")
        };

        public static readonly string[] DefaultEnabled = new string[] { "youtube", "discord", "x" };

        public static TargetDef Find(string id)
        {
            for (int i = 0; i < All.Length; i++)
            {
                if (String.Equals(All[i].Id, id, StringComparison.OrdinalIgnoreCase)) return All[i];
            }
            return null;
        }
    }

    /// <summary>
    /// The built-in strategy library. Every entry is a TLS-desync bundle for a catch-all TLS profile;
    /// the surrounding HTTP, QUIC and voice profiles are identical and are assembled by BuildConfig.
    /// All TLS parameters are for zapret2's winws2 (not the older winws).
    /// </summary>
    internal static class StrategyCatalog
    {
        public const string EngineVersion = "1.0.9";

        private static string[] Tls(params string[] desync) { return desync; }

        public static readonly CandidateDef[] Candidates = new CandidateDef[]
        {
            new CandidateDef("hostfake-google", "Hostfakesplit → Google",
                "Подменяет имя в TLS-пакете на google и аккуратно режет ClientHello по SNI. Универсальный старт.",
                Tls("--lua-desync=hostfakesplit:host=www.google.com:tcp_ts=-1000:tcp_md5:repeats=4")),

            new CandidateDef("classic", "Fake + multidisorder",
                "Поддельный TLS-пакет с MD5-подписью, затем разрезка и перестановка частей ClientHello.",
                Tls("--lua-desync=fake:blob=tls_google:tcp_md5:tcp_seq=-10000:repeats=6",
                    "--lua-desync=multidisorder:pos=1,midsld")),

            new CandidateDef("send-stack", "Send → syndata → fake → split",
                "Многоступенчатая связка: реальный ClientHello в SYN, тяжёлый fake с ACK и split с перекрытием.",
                Tls("--lua-desync=send:repeats=2",
                    "--lua-desync=syndata:blob=tls_google",
                    "--lua-desync=fake:blob=tls_google:tcp_ack=-66000:tcp_ts_up:tls_mod=rnd:repeats=2",
                    "--lua-desync=multisplit:pos=2,midsld-2:seqovl=700:seqovl_pattern=tls_google:optional")),

            new CandidateDef("wssize", "Окно wssize 1:6",
                "Заставляет сервер дробить ответ при помощи размера TCP-окна. Помогает при упрямом входе.",
                Tls("--lua-desync=wssize:wsize=1:scale=6")),

            new CandidateDef("hostfake-vk", "Hostfakesplit → VK",
                "Маскирует SNI под vk.com: помогает там, где собственные домены провайдер не режет.",
                Tls("--lua-desync=hostfakesplit:host=vk.com:tcp_ts=-1000:tcp_md5:repeats=4")),

            new CandidateDef("alt11-seqovl", "Fake + seqovl 681",
                "Fake с меткой времени и перекрытие последовательности реальным ClientHello Google.",
                Tls("--lua-desync=fake:blob=tls_google:tcp_ts=-1000:repeats=6",
                    "--lua-desync=multisplit:pos=1,midsld:seqovl=681:seqovl_pattern=tls_google:optional")),

            new CandidateDef("alt10-double", "Двойной fake (Google + VK)",
                "Два поддельных пакета подряд, без разрезки. Часто проходит там, где сплиты не работают.",
                Tls("--lua-desync=fake:blob=tls_google:tcp_ts=-1000:repeats=6",
                    "--lua-desync=fake:blob=tls_vk:tcp_ts=-1000:repeats=6")),

            new CandidateDef("fake-autottl", "Fake autottl + multisplit",
                "Подбирает TTL поддельного пакета по маршруту и режет ClientHello около середины имени.",
                Tls("--lua-desync=fake:blob=tls_google:ip_autottl=-2,3-20:ip6_autottl=-2,3-20:tcp_md5:repeats=6",
                    "--lua-desync=multisplit:pos=midsld")),

            new CandidateDef("fakedsplit-ts", "Fake + fakedsplit (ts)",
                "Фейковая разрезка с меткой времени: дополнительные сегменты не ломают настоящее соединение.",
                Tls("--lua-desync=fake:blob=tls_google:tcp_ts=-1000:repeats=6",
                    "--lua-desync=fakedsplit:tcp_ts=-1000")),

            new CandidateDef("dupsid-split", "Fake dupsid + split (SLD)",
                "Копирует session id из ClientHello и разрезает его сразу после домена второго уровня.",
                Tls("--lua-desync=fake:blob=tls_google:tcp_seq=-10000:ip_autottl=-2,3-20:tls_mod=rnd,dupsid:repeats=2",
                    "--lua-desync=multisplit:pos=sld+1")),

            new CandidateDef("badsum-order", "Fake badsum + multidisorder",
                "Поддельный пакет с испорченной контрольной суммой и перестановка частей имени.",
                Tls("--lua-desync=fake:blob=tls_google:badsum:ip_autottl=-2,3-20:tls_mod=rnd,dupsid:repeats=2",
                    "--lua-desync=multidisorder:pos=sld+1,midsld")),

            new CandidateDef("seqovl-664", "Fake + seqovl 664",
                "Более длинное перекрытие последовательности (664 байта) после fake с меткой времени.",
                Tls("--lua-desync=fake:blob=tls_google:tcp_ts=-1000:repeats=8",
                    "--lua-desync=multisplit:pos=1,midsld:seqovl=664:seqovl_pattern=tls_google:optional")),

            new CandidateDef("hostfake-ms", "Hostfakesplit → Microsoft",
                "Подмена SNI на www.microsoft.com: другой белый домен для чувствительных DPI.",
                Tls("--lua-desync=hostfakesplit:host=www.microsoft.com:tcp_ts=-1000:tcp_md5:repeats=4")),

            new CandidateDef("hostfake-wssize", "Hostfakesplit + wssize",
                "Подмена имени на Google вместе с принудительным дроблением ответа сервера.",
                Tls("--lua-desync=hostfakesplit:host=www.google.com:tcp_ts=-1000:tcp_md5:repeats=4",
                    "--lua-desync=wssize:wsize=1:scale=6")),

            new CandidateDef("sber-order", "Fake Сбербанк + multidisorder",
                "Поддельный ClientHello Сбербанка с автоTTL и перестановка частей настоящего имени.",
                Tls("--lua-desync=fake:blob=tls_sber:tcp_md5:ip_autottl=-2,3-20:repeats=6",
                    "--lua-desync=multidisorder:pos=1,midsld")),

            new CandidateDef("rich-dupsid-order", "Fake dupsid + multidisorder 2",
                "Копирует session id и разрезает ClientHello по нескольким SNI-меткам в обратном порядке.",
                Tls("--lua-desync=fake:blob=tls_google:tls_mod=rnd,dupsid:repeats=6",
                    "--lua-desync=multidisorder:pos=1,sniext+1,host+1,midsld-2,midsld,endhost-1")),

            new CandidateDef("googlevideo-order", "Multidisorder по SNI-меткам",
                "Переставляет сразу несколько фрагментов ClientHello по относительным маркерам SNI.",
                Tls("--lua-desync=multidisorder:pos=1,host+2,sld+2,sld+5,sniext+1,sniext+2,endhost-2")),

            new CandidateDef("hostfake-vk-wssize", "Hostfakesplit VK + wssize",
                "Маскировка под VK и управление размером окна для трудного ответа сервера.",
                Tls("--lua-desync=hostfakesplit:host=vk.com:tcp_ts=-1000:tcp_md5:repeats=4",
                    "--lua-desync=wssize:wsize=1:scale=6")),

            new CandidateDef("seqovl-652", "Seqovl 652 без fake",
                "Только перекрытие последовательности реальным ClientHello: минимальное вмешательство.",
                Tls("--lua-desync=multisplit:pos=2:seqovl=652:seqovl_pattern=tls_google:optional")),

            new CandidateDef("media-stack", "Send → syndata → fake badack → split",
                "Усиленная медиа-связка для упрямых DPI: ACK ниже ожидаемого, метка времени и seqovl 336.",
                Tls("--lua-desync=send:repeats=2",
                    "--lua-desync=syndata:blob=tls_google:ip_autottl=-2,3-20",
                    "--lua-desync=fake:blob=tls_google:tcp_ack=-66000:tcp_ts_up:ip_autottl=-2,3-20:repeats=6",
                    "--lua-desync=multisplit:pos=1,midsld:seqovl=336:seqovl_pattern=tls_google:optional"))
        };

        public static CandidateDef Find(string id)
        {
            if (String.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < Candidates.Length; i++)
            {
                if (String.Equals(Candidates[i].Id, id, StringComparison.OrdinalIgnoreCase)) return Candidates[i];
            }
            return null;
        }

        public static List<CandidateDef> Ordered(string preferredId)
        {
            List<CandidateDef> list = new List<CandidateDef>();
            CandidateDef pref = Find(preferredId);
            if (pref != null) list.Add(pref);
            for (int i = 0; i < Candidates.Length; i++)
            {
                if (pref == null || !String.Equals(Candidates[i].Id, pref.Id, StringComparison.Ordinal)) list.Add(Candidates[i]);
            }
            return list;
        }

        /// <summary>
        /// Builds the complete winws2 configuration. The first profile is by default unnamed, so the
        /// HTTP profile gets its name via --name instead of --new; following profiles use --new=Name.
        /// All file paths are relative to the engine directory (the process working directory).
        /// </summary>
        public static string[] BuildConfig(CandidateDef candidate)
        {
            return BuildConfig(candidate, false);
        }

        /// <summary>
        /// Automatic-mode configuration: DPI is restricted to the RKN/probe/auto hostlists,
        /// z2k's dynamic TTL hook is added where a strategy has no explicit TTL, and a final
        /// hostlist-auto detector profile discovers hosts that the DPI rules did not open.
        /// </summary>
        public static string[] BuildAutoConfig(CandidateDef candidate)
        {
            return BuildConfig(candidate, true);
        }

        private static string[] BuildConfig(CandidateDef candidate, bool autoMode)
        {
            List<string> a = new List<string>();
            bool dynamicTtl = autoMode && File.Exists(Path.Combine(AppPaths.EngineDirectory, "zapret2auto", "z2k-fooling-ext.lua"));
            if (autoMode) AutoModeFiles.EnsureRuntimeFiles();
            // WinDivert capture: outbound HTTP/HTTPS/QUIC plus payload-based STUN/QUIC capture.
            a.Add("--wf-tcp-out=80,443-65535");
            a.Add("--wf-udp-out=443-65535");
            a.Add("--wf-raw-part=@windivert.filter\\windivert_part.stun.txt");
            a.Add("--wf-raw-part=@windivert.filter\\windivert_part.quic_initial_ietf.txt");

            a.Add("--ctrack-disable=0");
            a.Add("--ipcache-lifetime=8400");
            a.Add("--ipcache-hostname=1");

            // Official zapret2 Lua modules, then our one-line randomizer for the default fake.
            a.Add("--lua-init=@lua\\zapret-lib.lua");
            a.Add("--lua-init=@lua\\zapret-antidpi.lua");
            // Our own init lives outside the official lua\ directory so engine updates never overwrite it.
            a.Add("--lua-init=@zapret2auto\\init.lua");
            if (dynamicTtl) a.Add("--lua-init=@zapret2auto\\z2k-fooling-ext.lua");

            a.Add("--blob=tls_google:@files\\fake\\tls_clienthello_www_google_com.bin");
            a.Add("--blob=tls_vk:@files\\fake\\tls_clienthello_vk_com.bin");
            a.Add("--blob=tls_sber:@files\\fake\\tls_clienthello_sberbank_ru.bin");
            a.Add("--blob=quic_google:@files\\fake\\quic_initial_www_google_com.bin");
            a.Add("--blob=quic_vk:@files\\fake\\quic_initial_vk_com.bin");
            a.Add("--blob=stun:@files\\fake\\stun.bin");

            // Profile 1: plain HTTP on port 80.
            a.Add("--name=HTTP");
            a.Add("--filter-tcp=80");
            a.Add("--filter-l7=http");
            a.Add("--out-range=-d10");
            a.Add("--payload=http_req");
            if (autoMode) AddAutoHostlistArgs(a, true);
            a.Add("--lua-desync=fake:blob=fake_default_http:ip_autottl=-2,3-20:ip6_autottl=-2,3-20:tcp_md5");
            a.Add("--lua-desync=fakedsplit:ip_autottl=-2,3-20:ip6_autottl=-2,3-20:tcp_md5");

            // Profile 2: TLS on every high port (catch-all, candidate-specific desync bundle).
            a.Add("--new=TLS");
            a.Add("--filter-tcp=443-65535");
            a.Add("--filter-l7=tls");
            a.Add("--out-range=-d10");
            a.Add("--payload=tls_client_hello");
            if (autoMode) AddAutoHostlistArgs(a, true);
            for (int i = 0; i < candidate.TlsDesync.Length; i++)
            {
                string line = candidate.TlsDesync[i];
                if (dynamicTtl) line = WithDynamicTtl(line);
                a.Add(line);
            }

            // Profile 3: QUIC / HTTP-3.
            a.Add("--new=QUIC");
            a.Add("--filter-udp=443-65535");
            a.Add("--filter-l7=quic");
            a.Add("--payload=quic_initial");
            if (autoMode) AddAutoHostlistArgs(a, true);
            a.Add("--lua-desync=fake:blob=quic_google:repeats=6");

            // Profile 4: Discord voice (STUN + RTP) on its full UDP port ranges.
            a.Add("--new=Voice");
            a.Add("--filter-udp=19294-19344,50000-65535");
            a.Add("--filter-l7=discord,stun");
            if (autoMode) AddAutoExcludes(a);
            a.Add("--lua-desync=fake:blob=quic_google:ip_autottl=-2,3-20:ip6_autottl=-2,3-20:repeats=2");

            if (autoMode)
            {
                // z2k's order: the auto-hostlist profile is last, has no desync and only records
                // hostnames not matched by the profiles above. Once recorded, the name is also
                // in list-wired TLS/HTTP/QUIC profiles via autohost-domains.txt.
                a.Add("--new=AutoHostlist");
                a.Add("--filter-tcp=443,2053,2083,2087,2096,8443");
                a.Add("--filter-l7=tls");
                AddAutoExcludes(a);
                a.Add("--hostlist-auto=zapret2auto\\auto\\autohost-domains.txt");
                a.Add("--hostlist-auto-fail-threshold=3");
                a.Add("--hostlist-auto-fail-time=60");
                a.Add("--hostlist-auto-retrans-threshold=3");
            }

            return a.ToArray();
        }

        private static void AddAutoExcludes(List<string> a)
        {
            a.Add("--hostlist-exclude=zapret2auto\\auto\\warp-exclude-domains.txt");
            a.Add("--ipset-exclude=zapret2auto\\auto\\warp-exclude-ips.txt");
        }

        private static void AddAutoHostlistArgs(List<string> a, bool includeHostlists)
        {
            if (includeHostlists)
            {
                a.Add("--hostlist=zapret2auto\\lists\\rkn-domains.txt");
                a.Add("--hostlist=zapret2auto\\auto\\probe-domains.txt");
                a.Add("--hostlist=zapret2auto\\auto\\autohost-domains.txt");
            }
            AddAutoExcludes(a);
        }

        private static string WithDynamicTtl(string line)
        {
            if (String.IsNullOrEmpty(line)) return line;
            if (!line.StartsWith("--lua-desync=", StringComparison.OrdinalIgnoreCase)) return line;
            if (line.IndexOf("ip_ttl=", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("ip6_ttl=", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("ip_autottl=", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("ip6_autottl=", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("fool=", StringComparison.OrdinalIgnoreCase) >= 0)
                return line;
            return line + ":fool=z2k_dynamic_ttl";
        }
    }
}
