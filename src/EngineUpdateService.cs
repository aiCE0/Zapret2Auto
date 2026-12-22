using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Zapret2Auto
{
    internal sealed class UpdateProgress
    {
        public string Stage;
        public int Percent;
        public string Message;
    }

    internal sealed class EngineUpdateInfo
    {
        public string InstalledVersion;
        public string LatestVersion;
        public string TagName;
        public string ReleaseName;
        public string ReleaseUrl;
        public string ReleaseNotes;
        public DateTime? PublishedAtUtc;
        public string ZipName;
        public string ZipUrl;
        public long ZipSize;
        public string ZipDigestSha256;
        public string SumName;
        public string SumUrl;
        public long SumSize;
        public string SumDigestSha256;
        public int LatestVsInstalled;
        public DateTime CheckedAtUtc;

        public bool IsNewer { get { return LatestVsInstalled > 0; } }
    }

    internal sealed class EngineInstallResult
    {
        public string InstalledVersion;
        public string SourceUrl;
        public string BackupDirectory;
        public int FilesUpdated;
    }

    /// <summary>
    /// Checks the official bol-van/zapret2 GitHub release and installs a newer engine:
    /// download -> verify GitHub asset digest + official per-file SHA-256 -> extract only safe
    /// windows/lua/fake files -> validate all strategy configs and Lua init -> backup -> apply ->
    /// smoke-test real WinDivert start -> rollback on any failure.
    /// </summary>
    internal sealed class EngineUpdateService
    {
        private const string ApiLatestUrl = "https://api.github.com/repos/bol-van/zapret2/releases/latest";
        private const string ReleasesBase = "https://github.com/bol-van/zapret2/releases/tag/";
        private const string DownloadPrefix = "/bol-van/zapret2/releases/download/";
        private const long MaxZipBytes = 120L * 1024 * 1024;
        private const long MaxSumBytes = 2L * 1024 * 1024;
        private const long MaxExtractedBytes = 220L * 1024 * 1024;
        private readonly EngineService _engine;
        private readonly string _engineDir;

        public event Action<string> Log;

        public EngineUpdateService(EngineService engine)
        {
            _engine = engine;
            _engineDir = AppPaths.EngineDirectory;
        }

        private void WriteLog(string text)
        {
            Action<string> handler = Log;
            if (handler != null) { try { handler(text); } catch { } }
        }

        // ------------------------------------------------------------------ check

        public async Task<EngineUpdateInfo> CheckForUpdatesAsync(CancellationToken ct)
        {
            string installedRaw = _engine.InstalledVersion;
            string installed;
            if (!VersionUtil.TryNormalize(installedRaw, out installed))
                throw new InvalidOperationException("Не удалось определить версию установленного движка (" + installedRaw + ").");

            string json = await FetchLatestJsonAsync(ct).ConfigureAwait(false);
            Dictionary<string, object> root;
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 3 * 1024 * 1024;
                root = ser.Deserialize<Dictionary<string, object>>(json);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("GitHub вернул неожиданный ответ при проверке обновлений: " + ex.Message);
            }
            if (root == null) throw new InvalidOperationException("GitHub вернул пустой ответ.");

            if (GetBool(root, "draft") || GetBool(root, "prerelease"))
                throw new InvalidOperationException("Последний релиз помечен как черновик или предварительный. Повторите позже.");

            string tag = GetString(root, "tag_name");
            if (!VersionUtil.IsSafeTag(tag)) throw new InvalidOperationException("GitHub вернул недопустимое имя тега релиза.");
            string latest;
            if (!VersionUtil.TryNormalize(tag, out latest))
                throw new InvalidOperationException("Не удалось разобрать версию релиза zapret2: " + tag);

            object assetsObj;
            IEnumerable assetsEnum = null;
            if (root.TryGetValue("assets", out assetsObj) && !(assetsObj is string)) assetsEnum = assetsObj as IEnumerable;
            if (assetsEnum == null) throw new InvalidOperationException("В ответе GitHub отсутствует список файлов релиза.");
            List<Dictionary<string, object>> assets = new List<Dictionary<string, object>>();
            foreach (object obj in assetsEnum)
            {
                Dictionary<string, object> a = obj as Dictionary<string, object>;
                if (a != null) assets.Add(a);
            }
            if (assets.Count == 0) throw new InvalidOperationException("В ответе GitHub отсутствует список файлов релиза.");

            string expectedZip = "zapret2-" + tag + ".zip";
            Dictionary<string, object> zipAsset = null;
            Dictionary<string, object> sumAsset = null;
            for (int i = 0; i < assets.Count; i++)
            {
                Dictionary<string, object> asset = assets[i];
                string name = GetString(asset, "name");
                if (String.Equals(name, expectedZip, StringComparison.OrdinalIgnoreCase)) zipAsset = asset;
                else if (String.Equals(name, "sha256sum.txt", StringComparison.OrdinalIgnoreCase)) sumAsset = asset;
            }
            if (zipAsset == null) throw new InvalidOperationException("В релизе " + tag + " не найден официальный архив " + expectedZip + ".");
            if (sumAsset == null) throw new InvalidOperationException("В релизе " + tag + " не найден файл контрольных сумм sha256sum.txt.");

            string zipUrl = ValidateDownloadUrl(GetString(zipAsset, "browser_download_url"), expectedZip);
            string sumUrl = ValidateDownloadUrl(GetString(sumAsset, "browser_download_url"), "sha256sum.txt");
            long zipSize = GetLong(zipAsset, "size");
            long sumSize = GetLong(sumAsset, "size");
            if (zipSize > MaxZipBytes) throw new InvalidOperationException("Архив обновления неожиданно большой. Установка отклонена.");
            if (sumSize > MaxSumBytes) throw new InvalidOperationException("Файл контрольных сумм неожиданно большой. Установка отклонена.");

            EngineUpdateInfo info = new EngineUpdateInfo();
            info.InstalledVersion = installed;
            info.LatestVersion = latest;
            info.TagName = tag;
            info.ReleaseName = GetString(root, "name");
            if (String.IsNullOrEmpty(info.ReleaseName)) info.ReleaseName = tag;
            info.ReleaseNotes = GetString(root, "body");
            if (info.ReleaseNotes == null) info.ReleaseNotes = "";
            if (info.ReleaseNotes.Length > 40000) info.ReleaseNotes = info.ReleaseNotes.Substring(0, 40000) + "\r\n…";
            string html = GetString(root, "html_url");
            info.ReleaseUrl = IsSafeReleasePageUrl(html) ? html : ReleasesBase + Uri.EscapeDataString(tag);
            DateTime published;
            if (DateTime.TryParse(GetString(root, "published_at"), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out published)) info.PublishedAtUtc = published;
            info.ZipName = expectedZip;
            info.ZipUrl = zipUrl;
            info.ZipSize = zipSize;
            info.ZipDigestSha256 = ParseSha256Digest(GetString(zipAsset, "digest"));
            info.SumName = "sha256sum.txt";
            info.SumUrl = sumUrl;
            info.SumSize = sumSize;
            info.SumDigestSha256 = ParseSha256Digest(GetString(sumAsset, "digest"));
            info.LatestVsInstalled = VersionUtil.CompareNormalized(latest, installed);
            info.CheckedAtUtc = DateTime.UtcNow;
            WriteLog("Checked latest=" + tag + " installed=" + installed + " result=" + info.LatestVsInstalled);
            return info;
        }

        private static async Task<string> FetchLatestJsonAsync(CancellationToken ct)
        {
            using (HttpClientHandler handler = new HttpClientHandler())
            {
                handler.UseProxy = true;
                handler.AllowAutoRedirect = true;
                handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                using (HttpClient client = new HttpClient(handler))
                {
                    client.Timeout = Timeout.InfiniteTimeSpan;
                    using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, ApiLatestUrl))
                    {
                        req.Headers.TryAddWithoutValidation("User-Agent", AppInfo.UserAgent);
                        req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                        using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            cts.CancelAfter(15000);
                            try
                            {
                                using (HttpResponseMessage resp = await client.SendAsync(req, cts.Token).ConfigureAwait(false))
                                {
                                    int code = (int)resp.StatusCode;
                                    if (code == 403 || code == 429)
                                        throw new InvalidOperationException("GitHub ограничил частоту проверок (HTTP " + code + "). Повторите через несколько минут.");
                                    if (code == 404)
                                        throw new InvalidOperationException("Релизы zapret2 не найдены на GitHub (HTTP 404).");
                                    if (!resp.IsSuccessStatusCode)
                                        throw new InvalidOperationException("GitHub вернул HTTP " + code + " при проверке обновлений.");
                                    return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                }
                            }
                            catch (OperationCanceledException)
                            {
                                if (ct.IsCancellationRequested) throw;
                                throw new InvalidOperationException("GitHub не ответил за 15 секунд. Проверьте подключение к интернету.");
                            }
                            catch (HttpRequestException ex)
                            {
                                throw new InvalidOperationException("Не удалось связаться с GitHub: " + InnermostMessage(ex) + ". Проверьте интернет и прокси.");
                            }
                        }
                    }
                }
            }
        }

        private static string InnermostMessage(Exception ex)
        {
            Exception e = ex;
            while (e.InnerException != null) e = e.InnerException;
            string s = e.Message ?? "ошибка сети";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (s.Length > 180) s = s.Substring(0, 179) + "…";
            return s;
        }

        private static string ValidateDownloadUrl(string url, string expectedFileName)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || !String.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Ссылка на файл обновления не использует HTTPS. Установка отклонена.");
            if (!String.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Ссылка на файл обновления ведёт не на github.com. Установка отклонена.");
            if (!u.AbsolutePath.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Ссылка на файл обновления не относится к релизам bol-van/zapret2. Установка отклонена.");
            if (!u.AbsolutePath.EndsWith("/" + expectedFileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Имя файла в ссылке обновления не совпадает с ожидаемым. Установка отклонена.");
            return u.AbsoluteUri;
        }

        private static bool IsSafeReleasePageUrl(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (!String.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            if (!String.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
            return u.AbsolutePath.StartsWith("/bol-van/zapret2/releases/tag/", StringComparison.OrdinalIgnoreCase);
        }

        private static string ParseSha256Digest(string digest)
        {
            if (String.IsNullOrEmpty(digest)) return null;
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
            string h = digest.Substring(7).Trim().ToLowerInvariant();
            if (!EngineManifest.IsHex64(h)) throw new InvalidOperationException("GitHub вернул некорректную контрольную сумму файла релиза.");
            return h;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            object o;
            if (d == null || !d.TryGetValue(key, out o) || o == null) return null;
            return Convert.ToString(o, CultureInfo.InvariantCulture);
        }

        private static bool GetBool(Dictionary<string, object> d, string key)
        {
            object o;
            if (d == null || !d.TryGetValue(key, out o) || o == null) return false;
            try { return Convert.ToBoolean(o, CultureInfo.InvariantCulture); } catch { return false; }
        }

        private static long GetLong(Dictionary<string, object> d, string key)
        {
            object o;
            if (d == null || !d.TryGetValue(key, out o) || o == null) return 0;
            try { return Convert.ToInt64(o, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        // ------------------------------------------------------------------ install

        public async Task<EngineInstallResult> InstallAsync(EngineUpdateInfo info, IProgress<UpdateProgress> progress, CancellationToken ct)
        {
            if (info == null) throw new ArgumentNullException("info");
            if (!info.IsNewer) throw new InvalidOperationException("Обновление не требуется: установлена актуальная версия.");
            if (_engine.IsRunning) throw new InvalidOperationException("Сначала отключите обход DPI: движок должен быть остановлен на время установки.");
            if (!VersionUtil.IsSafeTag(info.TagName)) throw new InvalidOperationException("Недопустимый тег релиза.");
            string archiveRoot = "zapret2-" + info.TagName;
            string expectedZip = "zapret2-" + info.TagName + ".zip";
            string zipUrl = ValidateDownloadUrl(info.ZipUrl, expectedZip);
            string sumUrl = ValidateDownloadUrl(info.SumUrl, "sha256sum.txt");
            Directory.CreateDirectory(AppPaths.UpdatesDirectory);
            Directory.CreateDirectory(AppPaths.BackupsDirectory);
            CleanupOldWorkDirectories();
            string workDir = Path.Combine(AppPaths.UpdatesDirectory, "work-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            try
            {
                string sumsPath = Path.Combine(workDir, "sha256sum.txt");
                string zipPath = Path.Combine(workDir, "release.zip");
                Report(progress, 2, "prepare", "Готовлю загрузку zapret2 v" + info.LatestVersion + "…");
                WriteLog("Downloading " + info.ZipUrl);
                await DownloadToFileAsync(sumUrl, sumsPath, MaxSumBytes, ct, null).ConfigureAwait(false);
                VerifyFileDigest(sumsPath, info.SumDigestSha256, "Файл sha256sum.txt не совпадает с дайджестом GitHub. Загрузка отклонена.");
                string sumsError;
                Dictionary<string, string> sums = ParseSums(File.ReadAllText(sumsPath, Encoding.UTF8), archiveRoot, out sumsError);
                if (sums == null) throw new InvalidOperationException(sumsError);

                Report(progress, 5, "download", "Скачиваю официальный архив zapret2 v" + info.LatestVersion + "…");
                long hintTotal = info.ZipSize > 0 ? info.ZipSize : 0;
                int lastDownloadPercent = -1;
                await DownloadToFileAsync(zipUrl, zipPath, MaxZipBytes, ct, delegate(long read, long total)
                {
                    if (hintTotal <= 0 && total > 0) hintTotal = total;
                    int p;
                    if (hintTotal > 0) p = 5 + (int)Math.Min(40L, read * 40L / hintTotal);
                    else p = 5 + (int)Math.Min(40L, read * 40L / MaxZipBytes);
                    if (p != lastDownloadPercent)
                    {
                        lastDownloadPercent = p;
                        Report(progress, p, "download", "Скачиваю архив zapret2 v" + info.LatestVersion + "… " + FormatMegabytes(read) +
                            (hintTotal > 0 ? " / " + FormatMegabytes(hintTotal) : ""));
                    }
                }).ConfigureAwait(false);

                Report(progress, 46, "verify", "Проверяю SHA-256 скачанного архива…");
                VerifyFileDigest(zipPath, info.ZipDigestSha256, "SHA-256 архива не совпадает с данными GitHub. Загрузка отклонена.");

                ct.ThrowIfCancellationRequested();
                string stagingDir = Path.Combine(workDir, "stage");
                Directory.CreateDirectory(stagingDir);
                int extracted;
                ExtractSelectedFiles(zipPath, stagingDir, archiveRoot, sums, info, progress, ct, out extracted);
                WriteLog("Extracted and verified " + extracted + " official files.");

                string oldCustom = Path.Combine(_engineDir, "zapret2auto");
                string oldInit = Path.Combine(oldCustom, "init.lua");
                if (!File.Exists(oldInit))
                    throw new InvalidOperationException("В текущем движке не найден zapret2auto\\init.lua. Обновление отменено, файлы не изменены.");
                // Preserve the whole custom folder: init.lua, the z2k dynamic-TTL module,
                // the bundled/auto hostlists and the auto-mode runtime state.
                CopyDirectory(oldCustom, Path.Combine(stagingDir, "zapret2auto"));

                string missing;
                EngineManifest stagingManifest = EngineManifest.CreateForDirectory(stagingDir, info.LatestVersion, info.ReleaseUrl);
                if (!stagingManifest.RequiredFilesPresent(stagingDir, out missing))
                {
                    throw new InvalidOperationException("В загруженном архиве отсутствуют обязательные файлы движка" +
                        (String.IsNullOrEmpty(missing) ? "." : ": " + missing + ".") + " Установка отменена.");
                }
                string writeError;
                if (!stagingManifest.Write(stagingDir, out writeError)) throw new InvalidOperationException(writeError);
                EngineManifest reloaded = EngineManifest.Load(stagingDir, out writeError);
                if (reloaded == null || !reloaded.ValidateFiles(stagingDir, out writeError))
                    throw new InvalidOperationException("Проверка целостности нового движка не прошла: " + writeError);

                Report(progress, 69, "validate", "Проверяю совместимость 20 стратегий с новой версией…");
                await ValidateStrategiesAsync(stagingDir, info, progress, ct).ConfigureAwait(false);
                // Compatibility probe files are never included in the installed manifest.
                TryDeleteFile(Path.Combine(stagingDir, "auto-verify.cfg"));

                ct.ThrowIfCancellationRequested();
                if (_engine.IsRunning) throw new InvalidOperationException("Движок снова запущен. Дождитесь остановки обхода и повторите установку.");

                Report(progress, 85, "backup", "Создаю резервную копию текущего движка…");
                string backupDir = CreateBackup(info.InstalledVersion);
                WriteLog("Backup: " + backupDir);
                bool committed = false;
                try
                {
                    Report(progress, 88, "apply", "Устанавливаю новые файлы zapret2 v" + info.LatestVersion + "…");
                    ApplyStagedEngine(stagingDir, stagingManifest, reloaded);
                    _engine.InvalidateValidation();
                    string verifyError;
                    if (!_engine.ValidateEngine(out verifyError))
                        throw new InvalidOperationException("Файлы после установки не прошли проверку: " + verifyError);

                    Report(progress, 94, "restart", "Проверяю реальный запуск нового winws2 и захват WinDivert…");
                    await SmokeTestNewEngineAsync().ConfigureAwait(false);
                    committed = true;
                    Report(progress, 100, "done", "zapret2 v" + info.LatestVersion + " успешно установлен.");
                    PruneBackups();
                    EngineInstallResult res = new EngineInstallResult();
                    res.InstalledVersion = _engine.InstalledVersion;
                    res.SourceUrl = info.ReleaseUrl;
                    res.BackupDirectory = backupDir;
                    res.FilesUpdated = extracted + 1;
                    WriteLog("Update installed successfully: " + res.InstalledVersion + "; backup=" + backupDir);
                    return res;
                }
                catch (Exception installEx)
                {
                    string rollbackNote;
                    try
                    {
                        Report(progress, 98, "rollback", "Установка не удалась. Восстанавливаю предыдущую версию…");
                        RestoreBackup(backupDir);
                        _engine.InvalidateValidation();
                        string oldError;
                        _engine.ValidateEngine(out oldError);
                        rollbackNote = " Предыдущая версия восстановлена из резервной копии.";
                        WriteLog("Rollback completed after error: " + installEx.Message);
                    }
                    catch (Exception rbEx)
                    {
                        rollbackNote = " Автоматически восстановить движок не удалось: " + rbEx.Message + ". Резервная копия: " + backupDir;
                        WriteLog("ROLLBACK FAILED: " + rbEx);
                    }
                    throw new InvalidOperationException(installEx.Message + rollbackNote);
                }
                finally
                {
                    if (!committed) { /* workDir is removed by the outer finally */ }
                }
            }
            finally
            {
                TryDeleteDirectory(workDir);
            }
        }

        private static void Report(IProgress<UpdateProgress> progress, int percent, string stage, string message)
        {
            if (progress == null) return;
            UpdateProgress p = new UpdateProgress();
            p.Percent = percent < 0 ? 0 : (percent > 100 ? 100 : percent);
            p.Stage = stage;
            p.Message = message;
            progress.Report(p);
        }

        private static string FormatMegabytes(long bytes)
        {
            if (bytes <= 0) return "0 МБ";
            double mb = bytes / (1024.0 * 1024.0);
            return mb.ToString(mb >= 10 ? "0.0" : "0.00", CultureInfo.CurrentCulture) + " МБ";
        }

        private static void VerifyFileDigest(string path, string expectedSha256, string errorMessage)
        {
            if (String.IsNullOrEmpty(expectedSha256)) return;
            string actual = EngineManifest.Sha256File(path);
            if (!String.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(errorMessage);
        }

        private static async Task DownloadToFileAsync(string url, string destination, long maxBytes, CancellationToken ct,
            Action<long, long> onProgress)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || !String.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Загрузка разрешена только по HTTPS.");
            using (HttpClientHandler handler = new HttpClientHandler())
            {
                handler.UseProxy = true;
                handler.AllowAutoRedirect = true;
                handler.AutomaticDecompression = DecompressionMethods.None;
                using (HttpClient client = new HttpClient(handler))
                {
                    client.Timeout = Timeout.InfiniteTimeSpan;
                    using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, uri))
                    {
                        req.Headers.TryAddWithoutValidation("User-Agent", AppInfo.UserAgent);
                        req.Headers.TryAddWithoutValidation("Accept", "application/octet-stream, */*");
                        using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            cts.CancelAfter(TimeSpan.FromMinutes(10));
                            HttpResponseMessage resp;
                            try
                            {
                                resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                if (ct.IsCancellationRequested) throw;
                                throw new InvalidOperationException("GitHub не ответил за 10 минут. Загрузка отменена.");
                            }
                            catch (HttpRequestException ex)
                            {
                                throw new InvalidOperationException("Не удалось скачать файл обновления: " + InnermostMessage(ex));
                            }
                            using (resp)
                            {
                                if (!resp.IsSuccessStatusCode)
                                    throw new InvalidOperationException("Не удалось скачать файл обновления: GitHub вернул HTTP " + (int)resp.StatusCode + ".");
                                long total = resp.Content.Headers.ContentLength ?? -1;
                                if (total > maxBytes) throw new InvalidOperationException("Скачиваемый файл неожиданно большой. Загрузка отклонена.");
                                using (Stream input = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                using (FileStream output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan))
                                {
                                    byte[] buf = new byte[65536];
                                    long read = 0;
                                    try
                                    {
                                        while (true)
                                        {
                                            int n = await ReadWithIdleTimeoutAsync(input, buf, cts.Token, 30000).ConfigureAwait(false);
                                            if (n <= 0) break;
                                            read += n;
                                            if (read > maxBytes) throw new InvalidOperationException("Скачиваемый файл превысил допустимый размер. Загрузка отклонена.");
                                            await output.WriteAsync(buf, 0, n, cts.Token).ConfigureAwait(false);
                                            if (onProgress != null) onProgress(read, total > 0 ? total : -1);
                                        }
                                    }
                                    catch (TimeoutException)
                                    {
                                        throw new InvalidOperationException("Загрузка остановилась: сервер не присылает данные. Повторите попытку.");
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        if (ct.IsCancellationRequested) throw;
                                        throw new InvalidOperationException("Загрузка не завершилась за 10 минут. Повторите попытку.");
                                    }
                                    catch (IOException ex)
                                    {
                                        if (ct.IsCancellationRequested) throw;
                                        throw new InvalidOperationException("Ошибка записи при загрузке обновления: " + ex.Message);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        private static async Task<int> ReadWithIdleTimeoutAsync(Stream stream, byte[] buffer, CancellationToken token, int idleTimeoutMs)
        {
            Task<int> read = stream.ReadAsync(buffer, 0, buffer.Length, token);
            Task wait = Task.Delay(idleTimeoutMs, token);
            Task winner = await Task.WhenAny(new Task[] { read, wait }).ConfigureAwait(false);
            if (winner == read) return await read.ConfigureAwait(false);
            Task ignored = read.ContinueWith(delegate(Task t) { if (t.IsFaulted) GC.KeepAlive(t.Exception); }, TaskContinuationOptions.ExecuteSynchronously);
            GC.KeepAlive(ignored);
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            throw new TimeoutException("download read timeout");
        }

        private static Dictionary<string, string> ParseSums(string text, string archiveRoot, out string error)
        {
            error = null;
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = (text ?? "").Replace("\r", "").Split('\n');
            string prefix = archiveRoot + "/";
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length < 68) continue;
                int sp = line.IndexOf(' ');
                if (sp != 64) continue;
                string hash = line.Substring(0, 64);
                if (!EngineManifest.IsHex64(hash)) continue;
                string rest = line.Substring(sp).TrimStart(' ', '*');
                string rel = EngineManifest.NormalizeRelative(rest);
                if (rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) rel = rel.Substring(prefix.Length);
                else continue;
                if (EngineManifest.IsSafeRelative(rel)) map[rel] = hash.ToLowerInvariant();
            }
            if (map.Count == 0) { error = "Файл sha256sum.txt не содержит ожидаемых контрольных сумм для " + archiveRoot + "."; return null; }
            return map;
        }

        private static string ClassifyEntry(string rel)
        {
            string r = EngineManifest.NormalizeRelative(rel);
            if (!EngineManifest.IsSafeRelative(r)) return null;
            string direct;
            if (r.StartsWith("binaries/windows-x86_64/", StringComparison.OrdinalIgnoreCase))
            {
                direct = r.Substring("binaries/windows-x86_64/".Length);
                if (direct.IndexOf('/') >= 0) return null;
                string ext = Path.GetExtension(direct).ToLowerInvariant();
                if (ext != ".exe" && ext != ".dll" && ext != ".sys") return null;
                return direct;
            }
            if (r.StartsWith("lua/", StringComparison.OrdinalIgnoreCase))
            {
                direct = r.Substring(4);
                if (direct.IndexOf('/') >= 0 || !direct.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) return null;
                if (String.Equals(direct, "zapret-auto.lua", StringComparison.OrdinalIgnoreCase)) return null;
                return "lua/" + direct;
            }
            if (r.StartsWith("files/fake/", StringComparison.OrdinalIgnoreCase))
            {
                direct = r.Substring("files/fake/".Length);
                if (direct.IndexOf('/') >= 0 || !direct.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) return null;
                return "files/fake/" + direct;
            }
            if (r.StartsWith("init.d/windivert.filter.examples/", StringComparison.OrdinalIgnoreCase))
            {
                direct = r.Substring("init.d/windivert.filter.examples/".Length);
                if (direct.IndexOf('/') >= 0 || !direct.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return null;
                return "windivert.filter/" + direct;
            }
            if (String.Equals(r, "docs/LICENSE.txt", StringComparison.OrdinalIgnoreCase)) return "licenses/zapret2-LICENSE.txt";
            if (String.Equals(r, "docs/readme.md", StringComparison.OrdinalIgnoreCase)) return "licenses/zapret2-readme.md";
            return null;
        }

        private sealed class SelectedEntry
        {
            public ZipArchiveEntry Entry;
            public string Rel;
            public string DestRel;
            public string ExpectedHash;
        }

        private static void ExtractSelectedFiles(string zipPath, string stagingDir, string archiveRoot,
            Dictionary<string, string> sums, EngineUpdateInfo info, IProgress<UpdateProgress> progress,
            CancellationToken ct, out int extractedCount)
        {
            string prefix = archiveRoot + "/";
            string stagingRoot = Path.GetFullPath(stagingDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            List<SelectedEntry> selected = new List<SelectedEntry>();
            long declaredTotal = 0;
            try
            {
                using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    for (int i = 0; i < archive.Entries.Count; i++)
                    {
                        ZipArchiveEntry entry = archive.Entries[i];
                        string name = entry.FullName.Replace('\\', '/');
                        if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                        string rel = name.Substring(prefix.Length);
                        if (rel.EndsWith("/")) continue;
                        string destRel = ClassifyEntry(rel);
                        if (destRel == null) continue;
                        string expectedHash;
                        // The author's sha256sum.txt covers the binaries, not Lua/fake/docs files.
                        // Those are authenticated by the whole-archive SHA-256 from the GitHub API
                        // (verified before extraction). Without that digest, never install a file
                        // that lacks its own published checksum.
                        if (!sums.TryGetValue(rel, out expectedHash))
                        {
                            if (String.IsNullOrEmpty(info.ZipDigestSha256))
                                throw new InvalidOperationException("GitHub не опубликовал SHA-256 архива, а sha256sum.txt не покрывает файл " +
                                    rel + ". Установка отклонена.");
                            expectedHash = null;
                        }
                        SelectedEntry s = new SelectedEntry();
                        s.Entry = entry; s.Rel = rel; s.DestRel = destRel; s.ExpectedHash = expectedHash;
                        selected.Add(s);
                        if (entry.Length > 0) declaredTotal += entry.Length;
                    }
                    if (declaredTotal > MaxExtractedBytes) throw new InvalidOperationException("Распакованный объём обновления неожиданно большой. Установка отклонена.");

                    for (int i = 0; i < selected.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        SelectedEntry s = selected[i];
                        string dest = Path.GetFullPath(Path.Combine(stagingDir, s.DestRel.Replace('/', Path.DirectorySeparatorChar)));
                        if (!dest.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Небезопасный путь внутри архива обновления. Установка отклонена.");
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        using (Stream input = s.Entry.Open())
                        using (FileStream output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] buf = new byte[65536];
                            long written = 0;
                            while (true)
                            {
                                int n = input.Read(buf, 0, buf.Length);
                                if (n <= 0) break;
                                written += n;
                                if (written > MaxExtractedBytes) throw new InvalidOperationException("Распакованный файл неожиданно большой. Установка отклонена.");
                                output.Write(buf, 0, n);
                            }
                        }
                        if (!String.IsNullOrEmpty(s.ExpectedHash))
                        {
                            string actual = EngineManifest.Sha256File(dest);
                            if (!String.Equals(actual, s.ExpectedHash, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("Контрольная сумма файла " + s.Rel + " не совпадает с официальной sha256sum.txt. Установка отклонена.");
                        }
                        Report(progress, 48 + (int)(20L * (i + 1) / Math.Max(1, selected.Count)), "extract",
                            "Проверяю файлы zapret2: " + (i + 1) + " из " + selected.Count + "…");
                    }
                }
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidOperationException("Архив обновления повреждён: " + ex.Message + " Установка отклонена.");
            }
            extractedCount = selected.Count;
            if (extractedCount == 0) throw new InvalidOperationException("В официальном архиве не найдены файлы движка для Windows. Установка отменена.");
        }

        // ------------------------------------------------------------------ staging validation

        private sealed class ProcResult
        {
            public int ExitCode;
            public string Output;
            public bool TimedOut;
        }

        private async Task ValidateStrategiesAsync(string stagingDir, EngineUpdateInfo info, IProgress<UpdateProgress> progress, CancellationToken ct)
        {
            int total = StrategyCatalog.Candidates.Length;
            string exe = Path.Combine(stagingDir, "winws2.exe");
            string cfg = Path.Combine(stagingDir, "auto-verify.cfg");
            UTF8Encoding utf8 = new UTF8Encoding(false);
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                CandidateDef cand = StrategyCatalog.Candidates[i];
                string[] baseArgs = StrategyCatalog.BuildConfig(cand);
                string[] dry = new string[baseArgs.Length + 1];
                Array.Copy(baseArgs, dry, baseArgs.Length);
                dry[baseArgs.Length] = "--dry-run";
                File.WriteAllLines(cfg, dry, utf8);
                ProcResult p = await RunValidationWithRetryAsync(exe, stagingDir, true, ct).ConfigureAwait(false);
                if (!IsDryRunSuccess(p))
                {
                    WriteLog("Dry-run validation failed for " + cand.Id + ": exit=" + p.ExitCode + " timedOut=" + p.TimedOut + "\n" + (p.Output ?? ""));
                    throw new InvalidOperationException("Новая версия zapret2 несовместима со стратегией «" + cand.Name +
                        "» (проверка параметров, код " + p.ExitCode + "). Установка отменена, текущий движок не изменён." + FirstDiagnostic(p.Output));
                }
                string[] init = new string[baseArgs.Length + 1];
                Array.Copy(baseArgs, init, baseArgs.Length);
                init[baseArgs.Length] = "--intercept=0";
                File.WriteAllLines(cfg, init, utf8);
                p = await RunValidationWithRetryAsync(exe, stagingDir, false, ct).ConfigureAwait(false);
                if (!IsInitSuccess(p))
                {
                    WriteLog("Lua init validation failed for " + cand.Id + ": exit=" + p.ExitCode + " timedOut=" + p.TimedOut + "\n" + (p.Output ?? ""));
                    throw new InvalidOperationException("Новая версия zapret2 не прошла инициализацию Lua для стратегии «" + cand.Name +
                        "» (код " + p.ExitCode + "). Установка отменена, текущий движок не изменён." + FirstDiagnostic(p.Output));
                }
                int pct = 70 + (int)(14L * (i + 1) / Math.Max(1, total));
                Report(progress, pct, "validate", "Проверяю совместимость стратегий: " + (i + 1) + " из " + total + "…");
            }
        }

        private static bool IsDryRunSuccess(ProcResult p)
        {
            if (p == null || p.TimedOut || p.ExitCode != 0) return false;
            return (p.Output ?? "").IndexOf("command line parameters verified", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsInitSuccess(ProcResult p)
        {
            if (p == null || p.TimedOut || p.ExitCode != 0) return false;
            string low = (p.Output ?? "").ToLowerInvariant();
            return low.IndexOf("lua error", StringComparison.Ordinal) < 0 && low.IndexOf("unknown option", StringComparison.Ordinal) < 0;
        }

        private async Task<ProcResult> RunValidationWithRetryAsync(string exe, string stagingDir, bool dryRun, CancellationToken ct)
        {
            ProcResult p = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                p = await Task.Run(delegate { return RunValidationProcess(exe, stagingDir, "@auto-verify.cfg", 15000, ct); }, ct).ConfigureAwait(false);
                if (dryRun ? IsDryRunSuccess(p) : IsInitSuccess(p)) return p;
                // Freshly unpacked Cygwin binaries can occasionally fail to initialize on a busy
                // machine (e.g. STATUS_DLL_INIT_FAILED). A short pause and retry avoids treating
                // that transient Windows loader issue as an incompatible strategy.
                if (attempt < 3) await Task.Delay(300, ct).ConfigureAwait(false);
            }
            return p;
        }

        private static string FirstDiagnostic(string output)
        {
            if (String.IsNullOrEmpty(output)) return "";
            string[] lines = output.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string s = lines[i].Trim();
                string low = s.ToLowerInvariant();
                if (low.IndexOf("error", StringComparison.Ordinal) >= 0 || low.IndexOf("unknown option", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("could not", StringComparison.Ordinal) >= 0 || low.IndexOf("failed", StringComparison.Ordinal) >= 0)
                    return " (" + (s.Length > 160 ? s.Substring(0, 159) + "…" : s) + ")";
            }
            return "";
        }

        private static ProcResult RunValidationProcess(string fileName, string workingDir, string arguments, int timeoutMs, CancellationToken ct)
        {
            ProcResult r = new ProcResult();
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fileName;
            psi.Arguments = arguments;
            psi.WorkingDirectory = workingDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = new UTF8Encoding(false);
            psi.StandardErrorEncoding = new UTF8Encoding(false);
            using (Process p = new Process())
            {
                p.StartInfo = psi;
                try { p.Start(); }
                catch (Exception ex) { r.ExitCode = -1; r.Output = ex.Message; return r; }
                Task<string> stdout = p.StandardOutput.ReadToEndAsync();
                Task<string> stderr = p.StandardError.ReadToEndAsync();
                Stopwatch sw = Stopwatch.StartNew();
                bool exited = false;
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    if (p.WaitForExit(80)) { exited = true; break; }
                    if (ct.IsCancellationRequested)
                    {
                        try { p.Kill(); } catch { }
                        throw new OperationCanceledException(ct);
                    }
                }
                if (!exited)
                {
                    try { p.Kill(); p.WaitForExit(1000); } catch { }
                    r.ExitCode = -1; r.TimedOut = true; r.Output = "timeout";
                    return r;
                }
                p.WaitForExit();
                try { r.Output = (stdout.GetAwaiter().GetResult() ?? "") + "\n" + (stderr.GetAwaiter().GetResult() ?? ""); }
                catch { r.Output = ""; }
                r.ExitCode = p.ExitCode;
                return r;
            }
        }

        // ------------------------------------------------------------------ backup / apply / rollback

        private string CreateBackup(string oldVersion)
        {
            Directory.CreateDirectory(AppPaths.BackupsDirectory);
            string baseName = "engine-v" + (oldVersion ?? "unknown") + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string backup = Path.Combine(AppPaths.BackupsDirectory, baseName);
            int n = 2;
            while (Directory.Exists(backup))
            {
                backup = Path.Combine(AppPaths.BackupsDirectory, baseName + "-" + n);
                n++;
            }
            CopyDirectory(_engineDir, backup);
            return backup;
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            string srcRoot = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string[] files = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories);
            for (int i = 0; i < files.Length; i++)
            {
                string full = Path.GetFullPath(files[i]);
                string rel = full.Substring(srcRoot.Length);
                string dest = Path.Combine(destDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(full, dest, true);
            }
        }

        private void ApplyStagedEngine(string stagingDir, EngineManifest stagingManifest, EngineManifest reloaded)
        {
            string currentSys = Path.Combine(_engineDir, "WinDivert64.sys");
            string newSys = Path.Combine(stagingDir, "WinDivert64.sys");
            bool sysDiffers = !FilesEqualHash(currentSys, newSys);
            if (sysDiffers)
            {
                WriteLog("WinDivert driver differs; stopping WinDivert service before replacement.");
                if (!StopWinDivertDriver(currentSys))
                    throw new IOException("Не удалось остановить службу WinDivert для замены драйвера. Закройте другие программы, использующие WinDivert, и повторите попытку.");
            }
            for (int i = 0; i < reloaded.Files.Count; i++)
            {
                EngineManifestEntry e = reloaded.Files[i];
                string src = EngineManifest.ResolvePath(stagingDir, e.RelativePath);
                string dst = EngineManifest.ResolvePath(_engineDir, e.RelativePath);
                if (!File.Exists(src)) throw new IOException("В подготовленной копии отсутствует файл " + e.RelativePath + ".");
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (String.Equals(e.RelativePath, "WinDivert64.sys", StringComparison.OrdinalIgnoreCase) && !sysDiffers) continue;
                File.Copy(src, dst, true);
            }
            File.Copy(Path.Combine(stagingDir, EngineManifest.FileName), Path.Combine(_engineDir, EngineManifest.FileName), true);
        }

        private static bool FilesEqualHash(string a, string b)
        {
            try
            {
                if (!File.Exists(a) || !File.Exists(b)) return false;
                return String.Equals(EngineManifest.Sha256File(a), EngineManifest.Sha256File(b), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private bool StopWinDivertDriver(string sysPath)
        {
            string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
            ProcResult q = RunValidationProcess(sc, Environment.SystemDirectory, "query WinDivert", 5000, CancellationToken.None);
            if (q.ExitCode == 1060) return true; // service is not installed
            if (q.ExitCode == 0)
            {
                ProcResult stop = RunValidationProcess(sc, Environment.SystemDirectory, "stop WinDivert", 10000, CancellationToken.None);
                // 1062 = service not started; 0 = stop request accepted.
                if (stop.ExitCode != 0 && stop.ExitCode != 1062) WriteLog("sc stop WinDivert exit=" + stop.ExitCode);
            }
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    using (FileStream fs = new FileStream(sysPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    return true;
                }
                catch (IOException) { Thread.Sleep(200); }
                catch (UnauthorizedAccessException) { Thread.Sleep(200); }
            }
            return false;
        }

        private void RestoreBackup(string backupDir)
        {
            if (!Directory.Exists(backupDir)) throw new IOException("Резервная копия не найдена: " + backupDir);
            string backupSys = Path.Combine(backupDir, "WinDivert64.sys");
            string currentSys = Path.Combine(_engineDir, "WinDivert64.sys");
            if (!FilesEqualHash(backupSys, currentSys))
            {
                if (!StopWinDivertDriver(currentSys)) throw new IOException("Не удалось остановить WinDivert для отката драйвера.");
            }
            CopyDirectory(backupDir, _engineDir);
        }

        private async Task SmokeTestNewEngineAsync()
        {
            CandidateDef probe = StrategyCatalog.Candidates[0];
            try
            {
                _engine.Start(probe);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Новый winws2 не запустился: " + ex.Message);
            }
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 5000)
                {
                    if (_engine.SawCaptureStarted) return;
                    if (!_engine.IsRunning) throw new InvalidOperationException("Новый winws2 завершился при запуске: " + _engine.LastExitDescription + ".");
                    await Task.Delay(80).ConfigureAwait(false);
                }
                throw new InvalidOperationException("Новый winws2 не подтвердил запуск захвата WinDivert за 5 секунд.");
            }
            finally
            {
                _engine.Stop();
            }
        }

        private static void PruneBackups()
        {
            try
            {
                string[] dirs = Directory.GetDirectories(AppPaths.BackupsDirectory, "engine-v*");
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < dirs.Length - 3; i++) TryDeleteDirectory(dirs[i]);
            }
            catch { }
        }

        private static void CleanupOldWorkDirectories()
        {
            try
            {
                string[] dirs = Directory.GetDirectories(AppPaths.UpdatesDirectory, "work-*");
                for (int i = 0; i < dirs.Length; i++)
                {
                    try
                    {
                        if (Directory.GetLastWriteTimeUtc(dirs[i]) < DateTime.UtcNow.AddDays(-1)) TryDeleteDirectory(dirs[i]);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryDeleteDirectory(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
