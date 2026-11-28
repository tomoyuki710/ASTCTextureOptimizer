using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    public enum AnalysisJobStatus
    {
        /// <summary>実行中。</summary>
        Running,

        /// <summary>キャンセル要求済み（次の安全な境界で止まる）。</summary>
        Cancelling,

        /// <summary>全対象を処理した（失敗を含む場合がある）。</summary>
        Completed,

        /// <summary>ユーザーのキャンセルで止まった（Resume できる）。</summary>
        Cancelled,

        /// <summary>domain reload・Play Mode・ビルド・終了・異常終了などで止まった（Resume できる。自動では再開しない）。</summary>
        Interrupted,
    }

    /// <summary>ジョブが 1 テクスチャごとに行う処理。値は状態ファイルに保存するので変えない（0 = 古いファイルの既定）。</summary>
    public enum AnalysisJobMode
    {
        /// <summary>解析（足りない測定値だけ測る。キャッシュに保存する）。</summary>
        Analyze = 0,

        /// <summary>再判定（保存済みの測定値だけで判定し直す。インポート・復号なし。キャッシュに書かない）。</summary>
        Rejudge = 1,
    }

    /// <summary>解析ジョブの状態ファイル（再開と、ウィンドウを開き直したときの表示に使う）。JsonUtility で読み書きする。</summary>
    [Serializable]
    public sealed class AnalysisJobState
    {
        public const int CurrentSchemaVersion = 1;

        public int schemaVersion = CurrentSchemaVersion;
        public string jobId;
        public AnalysisJobStatus status;
        public string reason;

        /// <summary>reason の英語（古い状態ファイルには無い。無ければ reason を使う）。</summary>
        public string reasonEn;
        public string startedAtUtc;
        public string updatedAtUtc;

        /// <summary>理由を日本語・英語の両方で設定する。</summary>
        public void SetReason(LocText text)
        {
            reason = text?.Ja;
            reasonEn = text?.En;
        }

        /// <summary>理由（今の言語で表示できる形）。英語の欄が無い古い状態ファイルは、日本語の欄を両方に使う。</summary>
        public LocText GetReason()
        {
            if (reason == null)
            {
                return null;
            }

            return new LocText(reason, string.IsNullOrEmpty(reasonEn) ? reason : reasonEn);
        }

        /// <summary>処理の種類（古い状態ファイルには無いので既定の Analyze になる）。</summary>
        public AnalysisJobMode mode = AnalysisJobMode.Analyze;

        /// <summary>開始時に固定した対象（GUID）。</summary>
        public List<string> guids = new List<string>();

        public SearchSettings search = new SearchSettings();
        public QualityProfile profile = QualityProfile.CreateStandard();

        public int processedCount;
        public int cachedCount;
        public int analyzedCount;
        public int succeededCount;
        public int failedCount;
        public int skippedCount;
        public int interruptedCount;

        /// <summary>再判定で、判定に必要な測定値が無かった件数（「未解析」。中断には数えない）。</summary>
        public int notAnalyzedCount;

        public bool CanResume => status == AnalysisJobStatus.Cancelled || status == AnalysisJobStatus.Interrupted;
    }

    /// <summary>解析ジョブの状態ファイルの読み書き。壊れたファイルや版の違うファイルは「ジョブなし」として扱う。</summary>
    public sealed class AnalysisJobStateStore
    {
        public const string DefaultRelativePath = "Library/ASTCTextureOptimizer/Jobs/LastJob.json";

        public AnalysisJobStateStore()
            : this(GetDefaultPath())
        {
        }

        public AnalysisJobStateStore(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException(Loc.T("状態ファイルのパスが空です。", "The state file path is empty."), nameof(path));
            }

            Path = System.IO.Path.GetFullPath(path);
        }

        public string Path { get; }

        public static string GetDefaultPath()
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return System.IO.Path.Combine(projectRoot, DefaultRelativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));
        }

        public bool TryLoad(out AnalysisJobState state)
        {
            state = null;
            if (!File.Exists(Path))
            {
                return false;
            }

            AnalysisJobState loaded;
            try
            {
                loaded = JsonUtility.FromJson<AnalysisJobState>(File.ReadAllText(Path, AtomicFile.Utf8WithoutBom));
            }
            catch (Exception exception) when (exception is ArgumentException || exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning(Loc.T(
                    $"[{nameof(AnalysisJobStateStore)}] ジョブの状態ファイルを読めないため、ジョブなしとして扱います: {Path} ({exception.Message})",
                    $"[{nameof(AnalysisJobStateStore)}] Cannot read the job state file, so treating it as no job: {Path} ({exception.Message})"));
                return false;
            }

            bool isValid = loaded != null && loaded.schemaVersion == AnalysisJobState.CurrentSchemaVersion;
            if (!isValid || loaded.guids == null)
            {
                return false;
            }

            state = loaded;
            return true;
        }

        public void Save(AnalysisJobState state)
        {
            state.schemaVersion = AnalysisJobState.CurrentSchemaVersion;
            state.updatedAtUtc = DateTime.UtcNow.ToString("o");
            AtomicFile.WriteAllText(Path, JsonUtility.ToJson(state));
        }
    }
}
