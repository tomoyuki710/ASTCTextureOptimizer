using System.Collections.Generic;

namespace AstcTextureOptimizer.Editor
{
    public enum PolicyOutcome
    {
        Pass,
        Fail,

        /// <summary>判定不能（要確認）。合格扱いしない。</summary>
        Undeterminable,
    }

    public sealed class PolicyVerdict
    {
        public PolicyOutcome Outcome = PolicyOutcome.Pass;
        public List<LocText> Reasons = new List<LocText>();
        public List<LocText> Warnings = new List<LocText>();

        public void Fail(LocText reason)
        {
            Reasons.Add(reason);
            if (Outcome == PolicyOutcome.Pass)
            {
                Outcome = PolicyOutcome.Fail;
            }
        }

        /// <summary>判定不能は不合格より優先しない（不合格が確定していれば不合格のまま）。</summary>
        public void MarkUndeterminable(LocText reason)
        {
            Reasons.Add(reason);
            if (Outcome == PolicyOutcome.Pass)
            {
                Outcome = PolicyOutcome.Undeterminable;
            }
        }
    }

    /// <summary>
    /// 用途別の合否判定（仕様第6.1節: 絶対閾値と現行に対する相対閾値の両方を満たす候補だけを許容）。
    /// 測定値（CandidateMetrics）と閾値（QualityProfile）を分離し、閾値変更時は再圧縮せず再判定できるようにする。
    /// </summary>
    public interface IQualityPolicy
    {
        /// <summary>現行が絶対閾値を満たすか（満たさなければ警告して現行維持）。</summary>
        PolicyVerdict CheckBaseline(CandidateMetrics baseline, QualityProfile profile);

        /// <summary>候補が絶対閾値と現行比の閾値を満たすか。</summary>
        PolicyVerdict Evaluate(CandidateMetrics candidate, CandidateMetrics baseline, QualityProfile profile);

        /// <summary>合格候補の順位付けキー（辞書式に小さいほど高品質）。</summary>
        double[] GetRankKey(CandidateMetrics candidate);
    }
}
