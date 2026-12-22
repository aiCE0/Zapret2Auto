using System;
using System.Drawing;

namespace Zapret2Auto
{
    public enum TargetStatus
    {
        Unknown,
        Checking,
        Ok,
        Fail
    }

    public sealed class TargetDef
    {
        public string Id;
        public string Name;
        public string Badge;
        public string Url;
        public string Marker;
        public Color BadgeColor;
        public string Hint;

        public TargetDef(string id, string name, string badge, string url, string marker, Color badgeColor, string hint)
        {
            Id = id; Name = name; Badge = badge; Url = url; Marker = marker; BadgeColor = badgeColor; Hint = hint;
        }
    }

    public sealed class TargetResult
    {
        public string TargetId;
        public bool Ok;
        public int LatencyMs;
        public string Detail;

        public TargetResult() { }

        public TargetResult(string targetId, bool ok, int latencyMs, string detail)
        {
            TargetId = targetId; Ok = ok; LatencyMs = latencyMs; Detail = detail;
        }
    }

    public sealed class CandidateDef
    {
        public string Id;
        public string Name;
        public string Summary;
        public string[] TlsDesync;

        public CandidateDef(string id, string name, string summary, string[] tlsDesync)
        {
            Id = id; Name = name; Summary = summary; TlsDesync = tlsDesync;
        }
    }

    public enum UiMode
    {
        Checking,
        ReadyToTune,
        Tuning,
        Connected,
        AlreadyOnline,
        NoBase,
        NoSolution,
        NoEngine,
        Error,
        WarpConnecting,
        WarpOn,
        AutoConnecting,
        AutoActive
    }

    public sealed class BaselineCheckResult
    {
        public bool BaseInternet;
        public TargetResult[] Targets;
        public int OkCount;
        public int Total;
    }

    public enum TuneOutcomeKind
    {
        AlreadyOnline,
        NoBaseInternet,
        Connected,
        Partial,
        NoSolution,
        Cancelled,
        EngineError
    }

    public sealed class TuneResult
    {
        public TuneOutcomeKind Kind;
        public CandidateDef Candidate;
        public TargetResult[] Results;
        public TargetResult[] BaselineResults;
        public int OkCount;
        public int BaselineOk;
        public int Total;
        public int AttemptsTested;
        public string Message;
        public bool BaseInternet;
    }

    public enum TuneUpdateKind
    {
        TargetsChecking,
        TargetsUpdated,
        CandidateStarted,
        CandidateFinished
    }

    public sealed class TuneUpdate
    {
        public TuneUpdateKind Kind;
        public CandidateDef Candidate;
        public int Index;
        public int Total;
        public int OkCount;
        public TargetResult[] Results;
    }

    public sealed class NetworkInfo
    {
        public string Key;
        public string DisplayName;
    }
}
