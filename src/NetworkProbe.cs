using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Zapret2Auto
{
    /// <summary>
    /// Real HTTPS checks. Every attempt goes directly (UseProxy=false), uses a fresh handler,
    /// closes its TCP connection afterwards and requires the expected page content so a captive
    /// portal, ISP stub or empty TLS endpoint cannot be mistaken for a working site.
    /// </summary>
    internal static class NetworkProbe
    {
        private const string BrowserUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
        public const int TargetTimeoutMs = 6500;
        private const int HealthTimeoutMs = 4000;
        private const int BodyLimitBytes = 262144;

        private static readonly TargetDef HealthNcsi = new TargetDef(
            "health-ncsi", "Microsoft NCSI", "NC", "http://www.msftconnecttest.com/connecttest.txt",
            "Microsoft Connect Test", Color.Gray, "Проверка базового доступа в интернет");
        private static readonly TargetDef HealthCloudflare = new TargetDef(
            "health-cf", "Cloudflare", "CF", "https://cp.cloudflare.com/generate_204",
            null, Color.Gray, "Проверка базового доступа в интернет");
        private static readonly TargetDef HealthGoogle = new TargetDef(
            "health-google", "Google", "G", "https://www.gstatic.com/generate_204",
            null, Color.Gray, "Проверка базового доступа в интернет");

        public static async Task<bool> IsInternetAvailableAsync(CancellationToken ct)
        {
            Task<TargetResult>[] checks = new Task<TargetResult>[]
            {
                ProbeAsync(HealthNcsi, ct, HealthTimeoutMs),
                ProbeAsync(HealthCloudflare, ct, HealthTimeoutMs),
                ProbeAsync(HealthGoogle, ct, HealthTimeoutMs)
            };
            await Task.WhenAll(checks).ConfigureAwait(false);
            for (int i = 0; i < checks.Length; i++) if (checks[i].Result.Ok) return true;
            return false;
        }

        public static async Task<TargetResult[]> ProbeTargetsAsync(IList<TargetDef> targets, CancellationToken ct)
        {
            Task<TargetResult>[] tasks = new Task<TargetResult>[targets.Count];
            for (int i = 0; i < targets.Count; i++) tasks[i] = ProbeAsync(targets[i], ct, TargetTimeoutMs);
            return await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        public static async Task<TargetResult> ProbeAsync(TargetDef target, CancellationToken ct, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            // Belt and braces: .NET Framework's HTTP response stream may occasionally ignore
            // cancellation while a server stalls a response body (seen in a live trial).
            // The core has its own per-read timeout, and this outer guard guarantees that one
            // stuck endpoint can never freeze the whole autotuner.
            Task<TargetResult> core = ProbeCoreAsync(target, ct, timeoutMs);
            Task guard = Task.Delay(timeoutMs + 1300, ct);
            Task winner = await Task.WhenAny(new Task[] { core, guard }).ConfigureAwait(false);
            if (winner == core) return await core.ConfigureAwait(false);
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            ObserveAbandoned(core);
            return Fail(target, sw, "таймаут TLS");
        }

        private static async Task<TargetResult> ProbeCoreAsync(TargetDef target, CancellationToken ct, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(timeoutMs);
                try
                {
                    using (HttpClientHandler handler = new HttpClientHandler())
                    {
                        handler.UseProxy = false;
                        handler.AllowAutoRedirect = true;
                        handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                        using (HttpClient client = new HttpClient(handler))
                        {
                            client.Timeout = Timeout.InfiniteTimeSpan;
                            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, target.Url))
                            {
                                req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
                                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/json;q=0.9,*/*;q=0.8");
                                req.Headers.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7");
                                req.Headers.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
                                req.Headers.ConnectionClose = true;

                                using (HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                                {
                                    int code = (int)resp.StatusCode;
                                    if (code < 200 || code >= 400)
                                    {
                                        return Fail(target, sw, "HTTP " + code);
                                    }
                                    if (String.IsNullOrEmpty(target.Marker))
                                    {
                                        return Ok(target, sw, "HTTP " + code);
                                    }

                                    using (Stream stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                    {
                                        byte[] buf = new byte[8192];
                                        using (MemoryStream ms = new MemoryStream())
                                        {
                                            int total = 0;
                                            bool found = false;
                                            while (total < BodyLimitBytes)
                                            {
                                                int n = await ReadWithTimeoutAsync(stream, buf, cts.Token, sw, timeoutMs).ConfigureAwait(false);
                                                if (n <= 0) break;
                                                ms.Write(buf, 0, n);
                                                total += n;
                                                string part = Encoding.UTF8.GetString(ms.ToArray());
                                                if (part.IndexOf(target.Marker, StringComparison.OrdinalIgnoreCase) >= 0)
                                                {
                                                    found = true;
                                                    break;
                                                }
                                            }
                                            if (found) return Ok(target, sw, "HTTP " + code);
                                            return Fail(target, sw, "HTTP " + code + ", но страница не похожа на " + target.Name);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    return Fail(target, sw, "таймаут TLS");
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    return Fail(target, sw, DescribeNetworkError(ex));
                }
            }
        }

        private static async Task<int> ReadWithTimeoutAsync(Stream stream, byte[] buffer, CancellationToken token,
            Stopwatch total, int timeoutMs)
        {
            Task<int> read = stream.ReadAsync(buffer, 0, buffer.Length, token);
            int remaining = timeoutMs - (int)total.ElapsedMilliseconds + 200;
            if (remaining < 1) remaining = 1;
            Task wait = Task.Delay(remaining, token);
            Task winner = await Task.WhenAny(new Task[] { read, wait }).ConfigureAwait(false);
            if (winner == read) return await read.ConfigureAwait(false);
            ObserveAbandoned(read);
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            throw new TimeoutException("probe read timeout");
        }

        private static void ObserveAbandoned(Task task)
        {
            Task ignored = task.ContinueWith(delegate(Task t)
            {
                if (t.IsFaulted) GC.KeepAlive(t.Exception);
            }, TaskContinuationOptions.ExecuteSynchronously);
            GC.KeepAlive(ignored);
        }

        private static TargetResult Ok(TargetDef target, Stopwatch sw, string detail)
        {
            sw.Stop();
            int ms = (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds);
            if (ms < 1) ms = 1;
            return new TargetResult(target.Id, true, ms, detail);
        }

        private static TargetResult Fail(TargetDef target, Stopwatch sw, string detail)
        {
            sw.Stop();
            return new TargetResult(target.Id, false, (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds), detail);
        }

        private static string DescribeNetworkError(Exception ex)
        {
            if (ex is TimeoutException) return "таймаут TLS";
            string all = ex.ToString().ToLowerInvariant();
            if (all.Contains("timed out") || all.Contains("timeout")) return "таймаут TLS";
            if (all.Contains("forcibly closed") || all.Contains("connection reset") || all.Contains("unexpected eof") ||
                all.Contains("response ended prematurely") || all.Contains("wsaeconnreset") || all.Contains("econnreset"))
                return "соединение сброшено";
            if (all.Contains("could not resolve") || all.Contains("remote name") || all.Contains("no such host"))
                return "DNS не отвечает";
            if (all.Contains("unable to connect") || all.Contains("connection refused") || all.Contains("network unreachable"))
                return "нет соединения";
            if (all.Contains("underlying connection was closed") || all.Contains("unexpected error occurred on a send") ||
                all.Contains("unexpected error occurred on a receive")) return "соединение закрыто";
            if (all.Contains("authentication") || all.Contains("ssl") || all.Contains("certificate")) return "ошибка TLS";
            return "ошибка сети";
        }
    }
}
