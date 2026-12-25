using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Narazaka.VRChat.Jnto.Editor.Analysis;
using Narazaka.VRChat.Jnto.Editor.Resolution;
using Narazaka.VRChat.Jnto.Editor.Sizing;
using Object = UnityEngine.Object;

namespace Narazaka.VRChat.Jnto.Editor.Preview
{
    /// <summary>
    /// ビルドせずに TextureSizer を少しずつ進め、アバターごとに結果を持つ。
    /// ビルド中に作られる素材やアニメーションは見えないため、結果は目安になる。
    ///
    /// - EditorApplication.update 1 回につき 1 区切り進める (アバターは順番に 1 体ずつ)
    /// - Replacement は engine 所有。再計算 / CancelAll / ルート破棄で DestroyImmediate する
    /// - 状態を持つ間は構成を 1 秒間隔で監視し、変化したら自動で再計算する
    /// </summary>
    public class ProposalEngine
    {
        static ProposalEngine _instance;
        public static ProposalEngine Instance
        {
            get
            {
                if (_instance != null) return _instance;
                _instance = new ProposalEngine();
                AssemblyReloadEvents.beforeAssemblyReload += _instance.CancelAll;
                return _instance;
            }
        }

        static readonly TextureResult[] EmptyResults = new TextureResult[0];

        /// <summary>ルート 1 つ分の計算状態。</summary>
        class RootState
        {
            public GameObject Root;
            public List<TextureResult> Results = new List<TextureResult>();
            public bool HasConfigHash;
            public int ConfigHash;
            public bool Pending;
            public TextureSizer Sizer;
            public IEnumerator Run;
            /// <summary>watcher デバウンス: この時刻以降に自動再計算 (&lt; 0 = 待ち無し)。</summary>
            public double PendingRecomputeAt = -1.0;
        }

        readonly Dictionary<GameObject, RootState> _states = new Dictionary<GameObject, RootState>();
        readonly List<RootState> _queue = new List<RootState>();
        ScoreCache _cache;

        // ---- 自動再計算ウォッチャー (実 EditorApplication.update 経由のみ動作) ----
        const double WatchIntervalSec = 1.0;
        const double RecomputeDebounceSec = 0.7;
        bool _watching;
        double _nextWatchCheckTime;

        /// <summary>共有キューを処理中か (全ルート横断)。</summary>
        public bool IsRunning { get; private set; }
        /// <summary>処理中のアバターの進捗 (0..1)。</summary>
        public float Progress => TotalCount == 0 ? 0f : (float)ProcessedCount / TotalCount;
        public int ProcessedCount => Current?.Sizer?.Processed ?? 0;
        public int TotalCount => Current?.Sizer?.Total ?? 0;

        RootState Current => _queue.Count > 0 ? _queue[0] : null;

        /// <summary>
        /// 結果リストが変化するたびに increment される世代カウンタ。
        /// NDMF Preview (D3) が ComputeContext.Observe で監視し invalidate に使う。
        /// </summary>
        public int Generation { get; private set; }

        /// <summary>進捗/結果の変化通知 (Window の Repaint 用)。</summary>
        public event Action Updated;

        /// <summary>
        /// root の結果。計算が終わるまでは空。
        /// 要素の Replacement は engine 所有 — 参照のみ可。
        /// </summary>
        public IReadOnlyList<TextureResult> ResultsFor(GameObject root)
        {
            if (root == null) return EmptyResults;
            return _states.TryGetValue(root, out var state) ? (IReadOnlyList<TextureResult>)state.Results : EmptyResults;
        }

        /// <summary>計算状態を保持しているルート (計算中含む。破棄済みルートは除く)。</summary>
        public IEnumerable<GameObject> ComputedRoots
        {
            get
            {
                foreach (var kv in _states)
                {
                    if (kv.Key != null) yield return kv.Key; // Unity overloaded == (destroy 済み除外)
                }
            }
        }

        /// <summary>root のテクスチャが共有キューに残っているか。</summary>
        public bool IsComputing(GameObject root)
        {
            return root != null && _states.TryGetValue(root, out var state) && state.Pending;
        }

        /// <summary>
        /// root の提案計算を要求する (冪等)。
        /// 未計算、または構成ハッシュが前回スケジュール時から変化している場合のみ (再)計算をスケジュールする。
        /// 計算済み (計算中含む) かつハッシュ一致なら no-op — NDMF Preview filter から毎回呼ばれる前提。
        /// root 配下に TextureOptimizer が無い場合は何もしない。
        /// </summary>
        public void Request(GameObject root)
        {
            if (!EnsureEligible(root)) return;

            bool hasHash = TryComputeConfigHash(root, out int hash);
            if (_states.TryGetValue(root, out var state))
            {
                // 判定不能 (シーン操作中などの一時的失敗) は既存状態を維持 — watcher が後で拾う
                if (!hasHash) return;
                if (state.HasConfigHash && hash == state.ConfigHash) return; // 冪等 no-op
            }
            Schedule(root, hash, hasHash);
        }

        /// <summary>root の提案計算を強制的に (再) スケジュールする (Window の Compute ボタン)。</summary>
        public void Recompute(GameObject root)
        {
            if (!EnsureEligible(root)) return;
            bool hasHash = TryComputeConfigHash(root, out int hash);
            Schedule(root, hash, hasHash);
        }

        /// <summary>
        /// 全ルートの計算を停止し、結果と replacement テクスチャを全て破棄する。
        /// </summary>
        public void CancelAll()
        {
            StopTicking();
            StopWatching();
            _queue.Clear();
            bool hadResults = false;
            foreach (var kv in _states)
            {
                hadResults |= kv.Value.Results.Count > 0;
                DisposeState(kv.Value);
            }
            _states.Clear();
            NotifyUpdated(resultsChanged: hadResults);
        }

        /// <summary>
        /// root が計算対象として有効か。TextureOptimizer が外されたルートは
        /// 既存状態 (結果/replacement/キュー残) を破棄する — watcher の再計算ループ防止。
        /// (root 自体が破棄された場合の掃除は watcher が行う)
        /// </summary>
        bool EnsureEligible(GameObject root)
        {
            if (root == null) return false;
            if (root.GetComponentInChildren<TextureOptimizer>(true) != null) return true;

            if (_states.TryGetValue(root, out var state))
            {
                RemovePendingFor(state);
                bool hadResults = state.Results.Count > 0;
                DisposeState(state);
                _states.Remove(root);
                if (_queue.Count == 0) StopTicking();
                NotifyUpdated(resultsChanged: hadResults);
            }
            return false;
        }

        static bool TryComputeConfigHash(GameObject root, out int hash)
        {
            try
            {
                hash = ComputeConfigHash(root);
                return true;
            }
            catch (Exception)
            {
                hash = 0;
                return false;
            }
        }

        /// <summary>root の結果を捨てて計算を積み直す。</summary>
        void Schedule(GameObject root, int configHash, bool hasConfigHash)
        {
            if (!_states.TryGetValue(root, out var state)) _states.Add(root, state = new RootState { Root = root });

            RemovePendingFor(state);
            bool hadResults = state.Results.Count > 0;
            DisposeState(state);
            state.ConfigHash = configHash;
            state.HasConfigHash = hasConfigHash;
            state.PendingRecomputeAt = -1.0;
            state.Pending = true;
            _queue.Add(state);

            StartWatching();
            if (!IsRunning)
            {
                IsRunning = true;
                EditorApplication.update += Tick;
            }
            NotifyUpdated(resultsChanged: hadResults);
        }

        void RemovePendingFor(RootState state)
        {
            _queue.Remove(state);
            state.Pending = false;
            state.Sizer?.Dispose();
            state.Sizer = null;
            state.Run = null;
        }

        /// <summary>state の結果と replacement テクスチャを破棄する (state 自体は残る)。</summary>
        void DisposeState(RootState state)
        {
            RemovePendingFor(state);
            foreach (var r in state.Results)
                if (r.Replacement != null) Object.DestroyImmediate(r.Replacement);
            state.Results = new List<TextureResult>();
        }

        void Tick() => ProcessOne();

        /// <summary>テスト用: EditorApplication.update を介さず 1 区切り進める。</summary>
        internal bool ProcessOneForTest() => ProcessOne();

        /// <summary>1 区切り進める。戻り値は「未処理が残っているか」。</summary>
        bool ProcessOne()
        {
            var state = Current;
            if (state == null)
            {
                StopTicking();
                return false;
            }
            bool finished = false;
            try
            {
                if (state.Root == null) RemovePendingFor(state);
                else
                {
                    if (_cache == null) _cache = ScoreCache.Load(ScoreCache.DefaultDirectory);
                    if (state.Sizer == null)
                    {
                        state.Sizer = new TextureSizer(state.Root, ClipEdits.FromAvatar(state.Root), _cache);
                        state.Run = state.Sizer.Run();
                    }
                    if (!state.Run.MoveNext())
                    {
                        state.Results = TextureResult.Build(state.Sizer.Decisions, _cache);
                        foreach (var r in state.Results)
                            if (r.Replacement != null) r.Replacement.hideFlags = HideFlags.HideAndDontSave;
                        _cache.Save();
                        RemovePendingFor(state);
                        finished = true;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"[JNTO/Proposal] {(state.Root != null ? state.Root.name : "?")}: {e}");
                RemovePendingFor(state);
            }
            if (_queue.Count == 0) StopTicking();
            NotifyUpdated(resultsChanged: finished);
            return _queue.Count > 0;
        }

        void StopTicking()
        {
            if (!IsRunning) return;
            EditorApplication.update -= Tick;
            IsRunning = false;
        }

        // ---------- 自動再計算ウォッチャー ----------

        void StartWatching()
        {
            _nextWatchCheckTime = EditorApplication.timeSinceStartup + WatchIntervalSec;
            if (_watching) return;
            _watching = true;
            EditorApplication.update += WatchTick;
        }

        void StopWatching()
        {
            if (!_watching) return;
            _watching = false;
            EditorApplication.update -= WatchTick;
        }

        /// <summary>
        /// 状態を保持する全ルートを 1 秒間隔で監視する:
        /// - ルートが破棄されたら state ごと掃除 (replacement 破棄)
        /// - 構成ハッシュが変化したら 0.7 秒のデバウンス後に Recompute を自動実行
        /// </summary>
        void WatchTick()
        {
            if (_states.Count == 0 && !IsRunning)
            {
                StopWatching();
                return;
            }

            double now = EditorApplication.timeSinceStartup;

            // 破棄されたルートの掃除 (毎 tick、軽量)
            List<GameObject> deadRoots = null;
            List<RootState> deadStates = null;
            foreach (var kv in _states)
            {
                if (kv.Key != null) continue; // Unity overloaded ==
                if (deadRoots == null)
                {
                    deadRoots = new List<GameObject>();
                    deadStates = new List<RootState>();
                }
                deadRoots.Add(kv.Key);
                deadStates.Add(kv.Value);
            }
            if (deadRoots != null)
            {
                bool hadResults = false;
                for (int i = 0; i < deadRoots.Count; i++)
                {
                    var state = deadStates[i];
                    RemovePendingFor(state);
                    hadResults |= state.Results.Count > 0;
                    DisposeState(state);
                    _states.Remove(deadRoots[i]);
                }
                if (_queue.Count == 0) StopTicking();
                NotifyUpdated(resultsChanged: hadResults);
                if (_states.Count == 0)
                {
                    StopWatching();
                    return;
                }
            }

            // デバウンス満了した自動再計算 (Recompute は _states のキー集合を変えないが、
            // 列挙中のキュー/state 変更を避けるため列挙後に実行)
            List<GameObject> recompute = null;
            foreach (var kv in _states)
            {
                var state = kv.Value;
                if (state.PendingRecomputeAt >= 0.0 && now >= state.PendingRecomputeAt)
                {
                    state.PendingRecomputeAt = -1.0;
                    if (recompute == null) recompute = new List<GameObject>();
                    recompute.Add(kv.Key);
                }
            }
            if (recompute != null)
            {
                foreach (var root in recompute)
                {
                    Debug.Log($"[JNTO/Proposal] settings changed, recomputing ({root.name})");
                    Recompute(root);
                }
                return;
            }

            if (now < _nextWatchCheckTime) return;
            _nextWatchCheckTime = now + WatchIntervalSec;

            foreach (var kv in _states)
            {
                var state = kv.Value;
                if (!state.HasConfigHash) continue;
                int hash;
                try
                {
                    hash = ComputeConfigHash(kv.Key);
                }
                catch (Exception)
                {
                    continue; // 一時的な失敗 (シーン操作中など) は無視して次の間隔で再試行
                }
                if (hash != state.ConfigHash && state.PendingRecomputeAt < 0.0)
                    state.PendingRecomputeAt = now + RecomputeDebounceSec;
            }
        }

        /// <summary>結果に影響する構成のハッシュ。部位ごとのプリセットと素材の内容、除外リストを見る。</summary>
        static int ComputeConfigHash(GameObject root)
        {
            int hash = 17;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                hash = hash * 31 + r.GetInstanceID();
                hash = hash * 31 + (int)(SettingsResolver.Resolve(r.transform) ?? (QualityPreset)(-1));
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null) continue;
                    hash = hash * 31 + m.GetInstanceID();
                    hash = hash * 31 + m.ComputeCRC();
                }
            }
            foreach (var o in root.GetComponentsInChildren<TextureOptimizer>(true).SelectMany(c => c.ExcludeList))
                hash = hash * 31 + (o != null ? o.GetInstanceID() : 0);
            return hash;
        }

        void NotifyUpdated(bool resultsChanged)
        {
            if (resultsChanged) Generation++;
            Updated?.Invoke();
        }
    }
}
