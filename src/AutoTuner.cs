using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Zapret2Auto
{
    /// <summary>
    /// Tries strategies sequentially: start winws2, wait for the filter, probe all goals in parallel,
    /// stop the engine, repeat. The first candidate that passes every enabled goal is kept running.
    /// If none is perfect, the best improving candidate is restarted and kept with a partial status.
    /// </summary>
    internal sealed class AutoTuner
    {
        private const int StartupDelayMs = 1700;
        private const int RestartDelayMs = 1400;
        private readonly EngineService _engine;

        public AutoTuner(EngineService engine)
        {
            _engine = engine;
        }

        public async Task<BaselineCheckResult> CheckBaselineAsync(IList<TargetDef> targets, CancellationToken ct)
        {
            Task<TargetResult[]> probes = NetworkProbe.ProbeTargetsAsync(targets, ct);
            TargetResult[] results = await probes.ConfigureAwait(false);
            int ok = CountOk(results);
            // Any successfully loaded HTTPS target already proves a working base connection.
            // Only when every target fails do we interrogate the neutral health endpoints.
            bool baseInternet = ok > 0;
            if (!baseInternet) baseInternet = await NetworkProbe.IsInternetAvailableAsync(ct).ConfigureAwait(false);
            BaselineCheckResult r = new BaselineCheckResult();
            r.BaseInternet = baseInternet;
            r.Targets = results;
            r.OkCount = ok;
            r.Total = targets.Count;
            return r;
        }

        public async Task<TuneResult> RunAsync(IList<TargetDef> targets, string preferredId, bool force,
            IProgress<TuneUpdate> progress, CancellationToken ct)
        {
            int total = targets.Count;
            BaselineCheckResult baseline = null;
            int attempts = 0;
            try
            {
                _engine.Stop();
                Report(progress, new TuneUpdate { Kind = TuneUpdateKind.TargetsChecking });
                baseline = await CheckBaselineAsync(targets, ct).ConfigureAwait(false);
                Report(progress, new TuneUpdate { Kind = TuneUpdateKind.TargetsUpdated, Results = baseline.Targets });

                if (!baseline.BaseInternet)
                {
                    TuneResult nr = NewResult(TuneOutcomeKind.NoBaseInternet, baseline, total);
                    nr.AttemptsTested = 0;
                    return nr;
                }
                if (baseline.OkCount == total && !force)
                {
                    TuneResult ar = NewResult(TuneOutcomeKind.AlreadyOnline, baseline, total);
                    ar.AttemptsTested = 0;
                    return ar;
                }

                List<CandidateDef> candidates = StrategyCatalog.Ordered(preferredId);
                int bestOk = baseline.OkCount;
                CandidateDef best = null;
                TargetResult[] bestResults = null;

                for (int i = 0; i < candidates.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    CandidateDef cand = candidates[i];
                    attempts++;
                    Report(progress, new TuneUpdate
                    {
                        Kind = TuneUpdateKind.CandidateStarted,
                        Candidate = cand,
                        Index = i + 1,
                        Total = candidates.Count
                    });

                    try
                    {
                        _engine.Start(cand);
                    }
                    catch (Exception ex)
                    {
                        _engine.Stop();
                        TuneResult er = NewResult(TuneOutcomeKind.EngineError, baseline, total);
                        er.AttemptsTested = attempts - 1;
                        er.Message = ex.Message;
                        return er;
                    }

                    await Task.Delay(StartupDelayMs, ct).ConfigureAwait(false);

                    TargetResult[] results;
                    if (!_engine.IsRunning)
                    {
                        results = AllFailed(targets, _engine.LastExitDescription);
                    }
                    else
                    {
                        results = await NetworkProbe.ProbeTargetsAsync(targets, ct).ConfigureAwait(false);
                    }
                    int ok = CountOk(results);

                    Report(progress, new TuneUpdate
                    {
                        Kind = TuneUpdateKind.CandidateFinished,
                        Candidate = cand,
                        Index = i + 1,
                        Total = candidates.Count,
                        OkCount = ok,
                        Results = results
                    });

                    if (ok > bestOk)
                    {
                        best = cand;
                        bestResults = results;
                        bestOk = ok;
                    }

                    if (ok == total)
                    {
                        // Keep this engine instance running: it has just passed every goal.
                        TuneResult sr = new TuneResult();
                        sr.Kind = TuneOutcomeKind.Connected;
                        sr.Candidate = cand;
                        sr.Results = results;
                        sr.BaselineResults = baseline.Targets;
                        sr.OkCount = ok;
                        sr.BaselineOk = baseline.OkCount;
                        sr.Total = total;
                        sr.AttemptsTested = attempts;
                        sr.BaseInternet = baseline.BaseInternet;
                        return sr;
                    }

                    _engine.Stop();
                }

                if (best == null)
                {
                    if (baseline.OkCount == total)
                    {
                        TuneResult ar2 = NewResult(TuneOutcomeKind.AlreadyOnline, baseline, total);
                        ar2.AttemptsTested = attempts;
                        return ar2;
                    }
                    TuneResult nf = NewResult(TuneOutcomeKind.NoSolution, baseline, total);
                    nf.AttemptsTested = attempts;
                    nf.Message = "Ни одна из " + attempts + " стратегий не открыла все выбранные сайты.";
                    return nf;
                }

                // The best improving candidate was not the last one tested. Start it again and
                // verify it once more so the engine left running is exactly the reported winner.
                _engine.Start(best);
                await Task.Delay(RestartDelayMs, ct).ConfigureAwait(false);
                if (!_engine.IsRunning)
                {
                    TuneResult ee = NewResult(TuneOutcomeKind.EngineError, baseline, total);
                    ee.AttemptsTested = attempts;
                    ee.Message = "Лучшая стратегия не запустилась повторно: " + _engine.LastExitDescription + ".";
                    return ee;
                }
                TargetResult[] finalResults = await NetworkProbe.ProbeTargetsAsync(targets, ct).ConfigureAwait(false);
                int finalOk = CountOk(finalResults);
                if (finalOk <= baseline.OkCount)
                {
                    _engine.Stop();
                    TuneResult worsened = NewResult(TuneOutcomeKind.NoSolution, baseline, total);
                    worsened.AttemptsTested = attempts;
                    worsened.Message = "При повторной проверке лучшая стратегия не дала улучшения.";
                    return worsened;
                }
                TuneResult pr = new TuneResult();
                pr.Kind = finalOk == total ? TuneOutcomeKind.Connected : TuneOutcomeKind.Partial;
                pr.Candidate = best;
                pr.Results = finalResults;
                pr.BaselineResults = baseline.Targets;
                pr.OkCount = finalOk;
                pr.BaselineOk = baseline.OkCount;
                pr.Total = total;
                pr.AttemptsTested = attempts;
                pr.BaseInternet = baseline.BaseInternet;
                return pr;
            }
            catch (OperationCanceledException)
            {
                _engine.Stop();
                if (baseline == null)
                {
                    // Cancelled while the baseline probes were still running: the UI rechecks
                    // the direct state instead of guessing whether there is internet access.
                    TuneResult early = new TuneResult();
                    early.Kind = TuneOutcomeKind.Cancelled;
                    early.Total = total;
                    early.AttemptsTested = attempts;
                    early.BaselineResults = null;
                    early.Results = null;
                    return early;
                }
                TuneResult cr = NewResult(TuneOutcomeKind.Cancelled, baseline, total);
                cr.AttemptsTested = attempts;
                return cr;
            }
            catch (Exception ex)
            {
                _engine.Stop();
                TuneResult er2 = baseline != null ? NewResult(TuneOutcomeKind.EngineError, baseline, total)
                    : new TuneResult { Kind = TuneOutcomeKind.EngineError, Total = total, Results = AllFailed(targets, "ошибка"), BaselineResults = AllFailed(targets, "ошибка") };
                er2.AttemptsTested = attempts;
                er2.Message = ex.Message;
                return er2;
            }
        }

        private static TuneResult NewResult(TuneOutcomeKind kind, BaselineCheckResult baseline, int total)
        {
            TuneResult r = new TuneResult();
            r.Kind = kind;
            r.Results = baseline.Targets;
            r.BaselineResults = baseline.Targets;
            r.OkCount = baseline.OkCount;
            r.BaselineOk = baseline.OkCount;
            r.Total = total;
            r.BaseInternet = baseline.BaseInternet;
            return r;
        }

        private static void Report(IProgress<TuneUpdate> progress, TuneUpdate update)
        {
            if (progress != null) progress.Report(update);
        }

        public static int CountOk(TargetResult[] results)
        {
            int n = 0;
            if (results != null)
            {
                for (int i = 0; i < results.Length; i++) if (results[i] != null && results[i].Ok) n++;
            }
            return n;
        }

        private static TargetResult[] AllFailed(IList<TargetDef> targets, string detail)
        {
            TargetResult[] r = new TargetResult[targets.Count];
            for (int i = 0; i < targets.Count; i++) r[i] = new TargetResult(targets[i].Id, false, 0, detail);
            return r;
        }
    }
}
