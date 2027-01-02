using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Yx.ModSdk;

namespace YxDrawPredict
{
    /// <summary>
    /// Ultra-thin, zero-stutter Yi Xian sensor & halo renderer (v0.5.0).
    /// All heavy probability & ranking math runs in the native overlay process (0 ms main-thread math).
    /// Zero per-frame Canvas rebuilds, zero 3s heartbeat File.Replace, writes tiny live_raw.json ONLY on real change.
    /// </summary>
    public sealed class DrawPredictMod : YxMod
    {
        string _dataDir, _liveRawPath, _liveRecoPath, _seasonCatalogPath;
        string _overlayOptions;
        Dictionary<int, string> _englishNames;
        bool _enabled;
        static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        GameBridge _bridge;
        PlanningStars _stars;
        CardMetaMap _meta;
        List<HandCardRef> _lastHand;
        RectTransform _highlight;

        bool _haloEnabled;
        bool _exportedSeasonCatalog;
        float _nextCatalogTry;
        int _tickCounter;
        int _recommendedBaseId;
        LiveSnapshot _lastWritten;
        bool _wasConnected;
        string _lastError;

        public override void OnLoad(ModContext ctx)
        {
            _bridge = new GameBridge();
            _stars = new PlanningStars(_bridge, WriteTextSafe);
            _meta = new CardMetaMap();
            _lastHand = new List<HandCardRef>();
            _haloEnabled = true;
            _lastWritten = null;
            _wasConnected = false;
            _exportedSeasonCatalog = false;
            _nextCatalogTry = 0f;
            _recommendedBaseId = 0;

            _dataDir = null;
            _enabled = true;
            bool english = false;
            try { english = InternalSettingsManager.settings?.language == LanguageType.English; }
            catch (Exception) { }
            _overlayOptions = english ? "{\"english\":true}" : "{}";
            _englishNames = english ? new Dictionary<int, string>() : null;
            if (ctx.Native != null && ctx.Native.IsAvailable("overlay"))
                ctx.Native.Call("overlay", "overlay_open", _overlayOptions, OnNativeResult);
            else ctx.Log.Warn("加载器未提供 overlay 原生通道，无法自动启动悬浮窗。");
            ctx.Log.Info("换牌概率推演 v0.8.1-beta.6 已加载（F8 开关光圈 · F9 呼出/收起牌序玉简 · 侧栏可开启动态规划）。");
        }

        void OnNativeResult(string json)
        {
            if (!_enabled || Context == null) return;
            string dir = NativeReply.DataDir(json);
            if (string.IsNullOrEmpty(dir))
            {
                Context.Log.Warn("牌序玉简调用失败：" + json);
                return;
            }
            _liveRawPath = Path.Combine(dir, "live_raw.json");
            _liveRecoPath = Path.Combine(dir, "live_reco.txt");
            _seasonCatalogPath = Path.Combine(dir, "season_catalog.json");
            _dataDir = dir;
            WriteTextSafe(_liveRawPath, "{\"connected\":false}");
            _tickCounter = 29;
            Context.Log.Info("牌序玉简已启动");
        }

        void OnToggleKey()
        {
            _haloEnabled = !_haloEnabled;
            if (!_haloEnabled) ClearAllHalos();
            else ApplyHalo(_lastHand, _recommendedBaseId);
            string statusText = _haloEnabled ? "开启" : "关闭";
            Context.Log.Info("换牌推荐光圈已" + statusText);
        }

        void OnToggleOverlayResult(string json)
        {
            if (!_enabled || Context == null) return;
            string dir = NativeReply.DataDir(json);
            if (!string.IsNullOrEmpty(dir))
            {
                _liveRawPath = Path.Combine(dir, "live_raw.json");
                _liveRecoPath = Path.Combine(dir, "live_reco.txt");
                _seasonCatalogPath = Path.Combine(dir, "season_catalog.json");
                _dataDir = dir;
                _lastWritten = null;
                _tickCounter = 29;
                Context.Log.Info("牌序玉简已重新启动");
            }
        }

        void OnToggleOverlayKey()
        {
            if (Context != null && Context.Native != null && Context.Native.IsAvailable("overlay"))
                Context.Native.Call("overlay", "overlay_toggle", _overlayOptions, OnToggleOverlayResult);
        }

        public override void OnUpdate()
        {
            try
            {
                if (Input.GetKeyDown(KeyCode.F8)) OnToggleKey();
                if (Input.GetKeyDown(KeyCode.F9)) OnToggleOverlayKey();
            }
            catch (Exception) { }

            // A tooltip can appear and disappear between two full hand snapshots.
            if (_enabled && _lastWritten != null && _dataDir != null)
            {
                try { _stars.Update(_dataDir, _lastWritten.BeginTs); }
                catch (Exception ex)
                {
                    if (_stars.Error != ex.Message) Context.Log.Warn("动态规划：" + ex.Message);
                    _stars.Error = ex.Message;
                    _stars.Clear();
                }
            }
            _tickCounter++;
            if (_tickCounter % 30 != 0) return;

            try
            {
                if (!_enabled || _dataDir == null || _bridge == null || _meta == null) return;

                if (!_exportedSeasonCatalog && Time.realtimeSinceStartup >= _nextCatalogTry)
                {
                    _nextCatalogTry = Time.realtimeSinceStartup + 3f;
                    if (_bridge.SeasonReady()) TryExportSeasonCatalog();
                }

                if (_bridge.ExchangePending()) return;
                LiveSnapshot snap = _bridge.ReadLive(_meta);
                if (snap == null)
                {
                    _bridge.Detach();
                    if (_wasConnected)
                    {
                        _lastWritten = null;
                        _recommendedBaseId = 0;
                        _stars.Clear();
                        ClearAllHalos();
                        _lastHand = null;
                        _wasConnected = !WriteTextSafe(_liveRawPath, "{\"connected\":false}");
                    }
                    return;
                }

                _wasConnected = true;

                // Compare exact (id, count) pairs. XOR could not distinguish
                // two cards swapping counts, or a catalog arriving late.
                bool changed = !snap.SameInputs(_lastWritten);
                if (changed && ExportRawJson(snap))
                    _lastWritten = snap;

                _lastHand = snap.HandCards;
                _stars.Hand = _lastHand;
                int next = snap.CanExchange ? ReadRecoId() : 0;
                if (next > 0 && snap.ReportedIds.Contains(next) &&
                    snap.SectCounts.GetOrZero(next) == 0 && snap.SideCounts.GetOrZero(next) == 0)
                {
                    // Immediately after export the host may still be returning
                    // the previous hand's pick. Wait a poll before a zero fallback.
                    if (changed) next = 0;
                    else if (next != _recommendedBaseId)
                        Context.Log.Info("换牌推荐：第 " + snap.Round.ToString(CultureInfo.InvariantCulture) + " 轮，" +
                            (_meta.GetOrNull(next)?.Name ?? next.ToString(CultureInfo.InvariantCulture)) +
                            "（剩 0，备选）");
                }
                _recommendedBaseId = next;
                // Pooled transforms can now represent another base ID. Recheck
                // identity even if neither the hand IDs nor recommendation moved.
                if (_haloEnabled && _recommendedBaseId > 0)
                    ApplyHalo(_lastHand, _recommendedBaseId);
                else ClearAllHalos();

                _lastError = null;
            }
            catch (Exception ex)
            {
                if (_lastError != ex.Message)
                {
                    _lastError = ex.Message;
                    Context.Log.Warn("换牌概率推演异常：" + ex.Message);
                }
            }
        }

        int ReadRecoId()
        {
            try
            {
                if (!File.Exists(_liveRecoPath)) return 0;
                string txt = File.ReadAllText(_liveRecoPath, Encoding.UTF8).Trim();
                int id;
                return int.TryParse(txt, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) ? id : 0;
            }
            catch (Exception) { return _recommendedBaseId; }
        }

        void ApplyHalo(List<HandCardRef> hand, int bestId)
        {
            if (hand == null || bestId <= 0) { ClearAllHalos(); return; }
            RectTransform newTarget = null;
            int bestRarity = int.MaxValue;
            int bestCopies = int.MaxValue;
            for (int i = 0; i < hand.Count; i++)
            {
                HandCardRef card = hand[i];
                if (card == null || card.Rt == null) continue;
                int r = card.Rarity >= 0 ? card.Rarity : 0;
                int c = card.Copies > 0 ? card.Copies : 1;
                if (card.Exchangeable && card.BaseId == bestId &&
                    InitialPool.IsBetterHaloCandidate(r, c, bestRarity, bestCopies))
                {
                    bestRarity = r;
                    bestCopies = c;
                    newTarget = card.Rt;
                }
            }
            for (int i = 0; i < hand.Count; i++)
            {
                HandCardRef card = hand[i];
                if (card != null && card.Rt != null && card.Rt != newTarget)
                    CardHalo.ClearHalo(card.Rt);
            }
            if (_highlight != null && _highlight != newTarget)
                CardHalo.ClearHalo(_highlight);
            _highlight = newTarget;
            if (_highlight != null) CardHalo.EnsureHalo(_highlight);
        }

        void ClearAllHalos()
        {
            if (_highlight != null) CardHalo.ClearHalo(_highlight);
            _highlight = null;
            if (_lastHand == null) return;
            for (int i = 0; i < _lastHand.Count; i++)
            {
                HandCardRef card = _lastHand[i];
                if (card != null && card.Rt != null)
                    CardHalo.ClearHalo(card.Rt);
            }
        }

        static string EscapeJson(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length + 4);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"' || c == '\\') { sb.Append('\\'); sb.Append(c); }
                else if (c >= 32) sb.Append(c);
            }
            return sb.ToString();
        }

        bool WriteTextSafe(string path, string content)
        {
            try
            {
                if (!Directory.Exists(_dataDir)) return false;
                string temp = path + ".tmp";
                File.WriteAllText(temp, content, Utf8NoBom);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return true;
            }
            catch (Exception) { return false; }
        }

        // Keep the Chinese name as the key for targets, routes and share codes.
        void AppendName(StringBuilder sb, int id, string name)
        {
            sb.Append(",\"name\":\"").Append(EscapeJson(name)).Append("\"");
            if (_englishNames == null) return;
            string translation;
            if (!_englishNames.TryGetValue(id, out translation))
            {
                translation = TranslateUtil.GetCardNameTranslate(id);
                if (string.IsNullOrEmpty(translation) ||
                    translation == "CardName_" + id.ToString(CultureInfo.InvariantCulture)) return;
                _englishNames[id] = translation;
            }
            sb.Append(",\"name_en\":\"").Append(EscapeJson(translation)).Append("\"");
        }

        void TryExportSeasonCatalog()
        {
            try
            {
                if (!Directory.Exists(_dataDir)) return;
                List<SeasonPoolCard> all = _bridge.LoadAllSeasonCards();
                if (all == null || all.Count < 40) return;
                var sb = new StringBuilder(16384);
                sb.Append("[");
                for (int i = 0; i < all.Count; i++)
                {
                    if (i > 0) sb.Append(",");
                    SeasonPoolCard c = all[i];
                    sb.Append("{\"id\":").Append(c.BaseId.ToString(CultureInfo.InvariantCulture));
                    AppendName(sb, c.BaseId, c.Name);
                    sb.Append(",\"phase\":").Append(c.Phase.ToString(CultureInfo.InvariantCulture));
                    sb.Append(",\"deck\":\"").Append(c.IsSideJob ? "side" : "sect").Append("\"");
                    sb.Append(",\"group\":").Append(c.GroupId.ToString(CultureInfo.InvariantCulture));
                    sb.Append(",\"initial_copies\":").Append(c.InitialCopies.ToString(CultureInfo.InvariantCulture));
                    sb.Append("}");
                }
                sb.Append("]");
                if (!WriteTextSafe(_seasonCatalogPath, sb.ToString())) return;
                _exportedSeasonCatalog = true;
                Context.Log.Info("已同步当季图鉴：" + all.Count.ToString(CultureInfo.InvariantCulture) + " 张");
            }
            catch (Exception) { }
        }

        static int Level(int id)
        {
            return InitialPool.VoucherPhase(id) > 0 ? 1 : CardFactory.GetCardRarity(id) + 1;
        }

        bool ExportRawJson(LiveSnapshot snap)
        {
            var sb = new StringBuilder(4096);
            sb.Append("{\"connected\":true,");
            sb.Append("\"begin_ts\":").Append(snap.BeginTs.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"sect_id\":").Append(snap.SectId.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"career_id\":").Append(snap.CareerId.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"round\":").Append(snap.Round.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"phase\":").Append(snap.Phase.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"replace_chance\":").Append(snap.ReplaceChance.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"character_id\":").Append(snap.CharacterId.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"deck_first\":").Append(snap.DeckFirst.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"choice_type\":").Append(snap.ChoiceType.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"choice_id\":").Append(snap.ChoiceId.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"pref_sect\":").Append(snap.PrefSect.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"pref_side\":").Append(snap.PrefSide.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"pref_phase\":").Append(snap.PrefPhase.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"luck\":").Append(snap.Luck.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"curiosity\":").Append(snap.Curiosity.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"best_choice\":").Append(snap.BestChoice ? "true," : "false,");
            sb.Append("\"shift_as_cloud\":").Append(snap.ShiftAsCloud ? "true," : "false,");
            sb.Append("\"heavenly_best_choice\":").Append(snap.HeavenlyBestChoice ? "true," : "false,");
            sb.Append("\"perfectly_planned_resonance\":").Append(snap.PerfectlyPlannedResonance ? "true," : "false,");
            sb.Append("\"had_catnip\":").Append(snap.HadCatnip ? "true," : "false,");
            sb.Append("\"can_exchange\":").Append(snap.CanExchange ? "true," : "false,");
            sb.Append("\"exchanges\":").Append(snap.Exchanges.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"events\":[");
            for (int i = 0; i < snap.Events.Count; i++)
            {
                if (i > 0) sb.Append(",");
                Exchange e = snap.Events[i];
                int outgoing = InitialPool.CountKey(GameBridge.BaseId(e.Out));
                int result = InitialPool.CountKey(GameBridge.BaseId(e.Result));
                sb.Append("{\"kind\":\"exchange\",\"out\":").Append(outgoing.ToString(CultureInfo.InvariantCulture));
                sb.Append(",\"out_raw_id\":").Append(e.Out.ToString(CultureInfo.InvariantCulture));
                sb.Append(",\"out_level\":").Append(Level(e.Out).ToString(CultureInfo.InvariantCulture));
                sb.Append(",\"id\":").Append(result.ToString(CultureInfo.InvariantCulture)).Append("}");
            }
            sb.Append("],");

            sb.Append("\"hand_cards\":[");
            if (snap.HandCards != null)
            {
                bool firstHand = true;
                for (int i = 0; i < snap.HandCards.Count; i++)
                {
                    if (snap.HandCards[i] == null) continue;
                    if (!firstHand) sb.Append(",");
                    firstHand = false;
                    int id = snap.HandCards[i].BaseId;
                    int copies = snap.HandCards[i].Copies > 0 ? snap.HandCards[i].Copies : 1;
                    CardInfo ci = _meta.GetOrNull(id);
                    sb.Append("{\"id\":").Append(id.ToString(CultureInfo.InvariantCulture));
                    AppendName(sb, id, ci != null ? ci.Name : id.ToString(CultureInfo.InvariantCulture));
                    int rawId = snap.HandCards[i].RawId;
                    sb.Append(",\"raw_id\":").Append(rawId.ToString(CultureInfo.InvariantCulture));
                    sb.Append(",\"level\":").Append(Level(rawId).ToString(CultureInfo.InvariantCulture));
                    if (!snap.HandCards[i].Exchangeable) sb.Append(",\"exchangeable\":false");
                    sb.Append(",\"copies\":").Append(copies.ToString(CultureInfo.InvariantCulture)).Append("}");
                }
            }

            sb.Append("],\"owned_counts\":[");
            if (snap.OwnedCounts != null)
            {
                for (int i = 0; i < snap.OwnedCounts.Count; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append("[").Append(snap.OwnedCounts.KeyAt(i).ToString(CultureInfo.InvariantCulture));
                    sb.Append(",").Append(snap.OwnedCounts.ValAt(i).ToString(CultureInfo.InvariantCulture)).Append("]");
                }
            }

            sb.Append("],\"held_slots\":[");
            if (snap.HeldSlots != null)
            {
                for (int i = 0; i < snap.HeldSlots.Count; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append("[").Append(snap.HeldSlots.KeyAt(i).ToString(CultureInfo.InvariantCulture));
                    sb.Append(",").Append(snap.HeldSlots.ValAt(i).ToString(CultureInfo.InvariantCulture)).Append("]");
                }
            }

            sb.Append("],\"counts\":[");
            bool firstCount = true;
            for (int i = 0; i < snap.ReportedIds.Count; i++)
            {
                int id = snap.ReportedIds.At(i);
                CardInfo ci = _meta.GetOrNull(id);
                int cnt = (ci != null && ci.IsSideJob) ? snap.SideCounts.GetOrZero(id) : snap.SectCounts.GetOrZero(id);
                if (!firstCount) sb.Append(",");
                firstCount = false;
                sb.Append("[").Append(id.ToString(CultureInfo.InvariantCulture)).Append(",").Append(cnt.ToString(CultureInfo.InvariantCulture)).Append("]");
            }

            sb.Append("],\"extra_meta\":[");
            bool firstExtra = true;
            for (int i = 0; i < snap.ReportedIds.Count; i++)
            {
                int id = snap.ReportedIds.At(i);
                CardInfo ci = _meta.GetOrNull(id);
                if (ci == null) continue;
                if (!firstExtra) sb.Append(",");
                firstExtra = false;
                sb.Append("{\"id\":").Append(id.ToString(CultureInfo.InvariantCulture));
                AppendName(sb, id, ci.Name);
                sb.Append(",\"phase\":").Append(ci.Phase.ToString(CultureInfo.InvariantCulture));
                sb.Append(",\"deck\":\"").Append(ci.IsSideJob ? "side" : "sect").Append("\"}");
            }

            sb.Append("],\"pool_catalog\":[");
            if (snap.PoolCatalog != null)
            {
                for (int i = 0; i < snap.PoolCatalog.Count; i++)
                {
                    if (i > 0) sb.Append(",");
                    SeasonPoolCard sc = snap.PoolCatalog[i];
                    sb.Append("{\"id\":").Append(sc.BaseId.ToString(CultureInfo.InvariantCulture));
                    AppendName(sb, sc.BaseId, sc.Name);
                    sb.Append(",\"phase\":").Append(sc.Phase.ToString(CultureInfo.InvariantCulture));
                    sb.Append(",\"deck\":\"").Append(sc.IsSideJob ? "side" : "sect").Append("\"");
                    sb.Append(",\"initial_copies\":").Append(sc.InitialCopies.ToString(CultureInfo.InvariantCulture));
                    sb.Append("}");
                }
            }
            sb.Append("]}");
            return WriteTextSafe(_liveRawPath, sb.ToString());
        }

        public override void OnDisable()
        {
            _enabled = false;
            if (_stars != null) _stars.Dispose();
            if (_bridge != null) _bridge.Detach();
            const string disabled = "{\"connected\":false,\"mod_disabled\":true}";
            if (_dataDir != null && !WriteTextSafe(_liveRawPath, disabled))
            {
                try { File.WriteAllText(_liveRawPath, disabled, Utf8NoBom); }
                catch (Exception) { }
            }
            ClearAllHalos();
            _lastHand = null;
            _lastWritten = null;
            if (Context != null && Context.Native != null && Context.Native.IsAvailable("overlay"))
                Context.Native.Call("overlay", "overlay_close", "{}", OnNativeResult);
        }
    }

    // The native ABI returns a flat object with string and boolean values.
    internal static class NativeReply
    {
        static char Next(string text, ref int i)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            return i < text.Length ? text[i++] : '\0';
        }

        static string ReadString(string text, ref int i)
        {
            var result = new StringBuilder();
            while (i < text.Length)
            {
                char c = text[i++];
                if (c == '"') return result.ToString();
                if (c < 32) return null;
                if (c == '\\')
                {
                    if (i >= text.Length) return null;
                    c = text[i++];
                    if (c == 'u')
                    {
                        if (i + 4 > text.Length) return null;
                        int code = 0;
                        for (int j = 0; j < 4; j++)
                        {
                            int d = "0123456789abcdef".IndexOf(char.ToLowerInvariant(text[i++]));
                            if (d < 0) return null;
                            code = code * 16 + d;
                        }
                        c = (char)code;
                    }
                    else
                    {
                        int escape = "\"\\/bfnrt".IndexOf(c);
                        if (escape < 0) return null;
                        if (escape >= 3) c = (char)(escape == 3 ? 8 : escape == 4 ? 12 : escape == 5 ? 10 : escape == 6 ? 13 : 9);
                    }
                }
                result.Append(c);
            }
            return null;
        }

        internal static string DataDir(string text)
        {
            if (text == null) return null;
            int i = 0;
            if (Next(text, ref i) != '{') return null;
            string dir = null;
            while (Next(text, ref i) == '"')
            {
                string key = ReadString(text, ref i);
                if (key == null || Next(text, ref i) != ':') return null;
                char first = Next(text, ref i);
                if (first == '"')
                {
                    string value = ReadString(text, ref i);
                    if (value == null) return null;
                    if (key == "dataDir") dir = value;
                }
                else
                {
                    if (first == '\0' || key == "dataDir") return null;
                    int start = i - 1;
                    while (i < text.Length && char.IsLetter(text[i])) i++;
                    string literal = text.Substring(start, i - start);
                    if (literal != "true" && literal != "false") return null;
                    if (key == "ok" && literal != "true") return null;
                }
                char sep = Next(text, ref i);
                if (sep == '}') return Next(text, ref i) == '\0' ? dir : null;
                if (sep != ',') return null;
            }
            return null;
        }
    }
}
