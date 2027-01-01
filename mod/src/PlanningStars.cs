using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace YxDrawPredict
{
    internal sealed class PlanningStars
    {
        const int SwordTalent = 189;
        const string CardLink = "LINK_CARD_";
        readonly GameBridge bridge;
        readonly Func<string,string,bool> write;
        // Bound outstanding work if the native host exits mid-match.
        readonly int[] pending = new int[64];
        int pendingCount;
        readonly IntSet selected = new IntSet();
        readonly List<Star> stars = new List<Star>();
        Texture2D on, off;
        Transform handLayout;
        CanvasGroup handGroup;
        string session, clickPath;
        int acknowledged;
        float nextUpdate;
        public List<HandCardRef> Hand;
        public string Error;

        public PlanningStars(GameBridge bridge, Func<string,string,bool> write)
        {
            this.bridge = bridge;
            this.write = write;
        }

        // Two shared icons. Do not depend on the current CJK/TMP font having
        // both star glyphs, or add a raycast surface over the rest of the card.
        static Texture2D Icon(bool filled)
        {
            const int n = 48;
            var pixels = new Color32[n*n];
            var ink = new Color32(21, 25, 24, 228);
            var gold = filled ? new Color32(255, 211, 97, 255) : new Color32(254, 241, 207, 255);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = x - 23.5f, dy = y - 23.5f;
                float radius = Mathf.Sqrt(dx*dx + dy*dy);
                if (radius > 24) continue;
                const float sector = (float)Math.PI * 0.4f;
                float a = Mathf.Abs(Mathf.Repeat(Mathf.Atan2(dx,dy) + sector/2, sector) - sector/2);
                float edge = radius * (Mathf.Cos(a) + 2.75f * Mathf.Sin(a));
                pixels[y*n+x] = edge <= 21 && (filled || edge >= 12) ? gold : ink;
            }
            var texture = new Texture2D(n, n, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        sealed class Star
        {
            public RectTransform Rt, Slot;
            public RawImage Image;
            public PlanningStars Owner;
            public HandCardRef Card;
            public TMP_Text Tip;
            public string Text;
            public int Id;
            public bool Used;

            public bool AtRest()
            {
                // OnPointerEnter lifts only this card's face to ReadyLayer.
                // ResetMoveableRect puts it back when the pointer leaves.
                return Slot != null && Card.Rt != null && Card.Rt.parent == Slot &&
                    Slot.parent == Owner.handLayout && Slot.gameObject.activeInHierarchy &&
                    Card.Item?.cardInfo?.id == Card.RawId;
            }

            public void Click()
            {
                if (Rt == null || !Rt.gameObject.activeInHierarchy || CardItem.draggingCard != null) return;
                if (Card != null ? !AtRest() || !Owner.bridge.StillInHand(Card) : Tip == null || Tip.text != Text) return;
                Owner.Toggle(Id);
            }
        }

        void Toggle(int id)
        {
            if (session == null || pendingCount == pending.Length) return;
            var batch = new StringBuilder(session).Append('\n').Append(acknowledged);
            for (int i = 0; i < pendingCount; i++) batch.Append('\n').Append(pending[i]);
            batch.Append('\n').Append(id);
            if (!write(clickPath, batch.ToString())) return;
            pending[pendingCount++] = id;
            Paint();
        }

        void Paint()
        {
            for (int i = 0; i < stars.Count; i++)
            {
                var star = stars[i];
                if (star.Image == null) continue;
                bool marked = selected.Contains(star.Id);
                for (int j = 0; j < pendingCount; j++)
                    if (pending[j] == star.Id) marked = !marked;
                var icon = marked ? on : off;
                if (star.Image.texture != icon) star.Image.texture = icon;
            }
        }

        Star Find(RectTransform parent, int id, HandCardRef card)
        {
            for (int i = 0; i < stars.Count; i++)
            {
                var s = stars[i];
                if (!s.Used && s.Id == id && s.Card?.Item == card?.Item &&
                    s.Rt != null && s.Rt.parent == parent) return s;
            }
            return null;
        }

        void Place(RectTransform parent, int id, Vector2 pos, float size, HandCardRef card, TMP_Text tip)
        {
            var star = Find(parent, id, card);
            if (star == null)
            {
                if (off == null) off = Icon(false);
                if (on == null) on = Icon(true);
                var go = new GameObject("YxPlanningStar");
                go.transform.SetParent(parent, false);
                var rt = go.AddComponent(typeof(RectTransform)) as RectTransform;
                star = new Star { Rt = rt, Id = id, Owner = this };
                stars.Add(star);
                rt.anchorMin = rt.anchorMax = parent.pivot;
                star.Image = go.AddComponent(typeof(RawImage)) as RawImage;
                var button = go.AddComponent(typeof(Button)) as Button;
                button.targetGraphic = star.Image;
                button.onClick.AddListener(star.Click);
            }
            star.Used = true;
            star.Card = card;
            star.Slot = card?.Item.transform as RectTransform;
            star.Tip = tip;
            star.Text = tip == null ? null : tip.text;
            if (star.Rt.anchoredPosition != pos) star.Rt.anchoredPosition = pos;
            if (star.Rt.sizeDelta.x != size) star.Rt.sizeDelta = new Vector2(size,size);
        }

        void HandStars()
        {
            handLayout = bridge.HandLayout;
            if (Hand == null || handLayout == null) return;
            // HandCardLayout treats every direct child as a CardItem. Keep our
            // buttons as siblings of the layout and outside the card hover tree.
            var parent = handLayout.parent as RectTransform;
            if (parent == null) return;
            handGroup = handLayout.GetComponent(typeof(CanvasGroup)) as CanvasGroup;
            for (int i = 0; i < Hand.Count; i++)
            {
                var card = Hand[i];
                if (card.Rt == null || card.Item?.cardInfo?.id != card.RawId) continue;
                var slot = card.Item.transform as RectTransform;
                if (slot == null || slot.parent != handLayout) continue;
                var rect = card.Rt.rect;
                if (rect.width < 20 || rect.height < 20) continue;
                // Follow the fan angle and scale of the stationary slot, never
                // the animated face. Offset above the exposed left edge.
                var center = slot.rect.center;
                var point = new Vector3(center.x - .32f * rect.width,
                    center.y + .5f * rect.height + .17f * rect.width, 0f);
                var pos = parent.InverseTransformPoint(slot.TransformPoint(point));
                float width = parent.InverseTransformVector(slot.TransformVector(new Vector3(rect.width,0,0))).magnitude;
                Place(parent, card.BaseId, pos, width * .17f, card, null);
            }
        }

        void UpdateHandVisibility()
        {
            bool visible = handLayout != null && (handGroup == null || handGroup.blocksRaycasts);
            for (int i = 0; i < stars.Count; i++)
            {
                var star = stars[i];
                if (star.Card == null || star.Rt == null) continue;
                bool show = visible && star.AtRest();
                var go = star.Rt.gameObject;
                if (go.activeSelf != show) go.SetActive(show);
            }
        }

        void SwordStars()
        {
            var player = BattleManager.Instance?.currentGameStatus?.GetMainPlayerData();
            if (player?.talentDatas == null || !player.talentDatas.ContainsKey(SwordTalent)) return;
            var panel = ILRPanelBase.FindILRPanel<TooltipsPanel>()?.FindILRSubPanel<TalentDescriptionPanel>();
            if (panel == null || !panel.transform.gameObject.activeInHierarchy) return;
            var title = panel.FindComponent<TextMeshProUGUI>("Title", true);
            var text = panel.FindComponent<TextMeshProUGUI>("Text", true);
            if (title == null || text == null || !title.text.Contains(TranslateUtil.GetTalentTranslate(SwordTalent))) return;
            var swords = BattleCharacter.GetLingWuCards(player);
            var info = text.textInfo;
            if (swords == null || info == null || text.havePropertiesChanged) return;
            for (int i = 0; i < info.linkCount; i++)
            {
                var link = info.linkInfo[i];
                string key = link.GetLinkID();
                int raw;
                if (!key.StartsWith(CardLink, StringComparison.Ordinal) ||
                    !int.TryParse(key.Substring(CardLink.Length), out raw) || !swords.Contains(raw)) continue;
                int first = link.linkTextfirstCharacterIndex;
                if (first < 0 || first >= info.characterCount) continue;
                var ch = info.characterInfo[first];
                float height = ch.ascender - ch.descender;
                if (height <= 0) continue;
                int id = InitialPool.CountKey(GameBridge.BaseId(raw));
                Place(text.rectTransform, id,
                    new Vector2(ch.origin - height*.58f, (ch.ascender + ch.descender)*.5f),
                    height*.87f, null, text);
            }
        }

        public void Update(string dir, long begin)
        {
            float now = Time.realtimeSinceStartup;
            if (now < nextUpdate)
            {
                if (session != null) UpdateHandVisibility();
                return;
            }
            nextUpdate = now + .1f;
            string[] state;
            try { state = File.ReadAllLines(Path.Combine(dir, "live_plan.txt")); }
            catch (IOException) { return; }
            // Windows can briefly deny reads during atomic replacement. Keep
            // the current click batch until the next successful poll.
            catch (UnauthorizedAccessException) { return; }
            int ack;
            if (state.Length < 2 || !state[0].StartsWith(begin.ToString(CultureInfo.InvariantCulture) + ":", StringComparison.Ordinal) ||
                !int.TryParse(state[1], out ack) || ack < 0)
            {
                Clear();
                nextUpdate = now + .4f;
                return;
            }
            if (session != state[0])
            {
                Clear();
                session = state[0];
                clickPath = Path.Combine(dir, "live_clicks.txt");
            }
            if (ack > acknowledged)
            {
                int done = Math.Min(pendingCount, ack - acknowledged);
                pendingCount -= done;
                Array.Copy(pending, done, pending, 0, pendingCount);
            }
            acknowledged = ack;
            selected.Clear();
            for (int i = 2; i < state.Length; i++)
            {
                int id;
                if (int.TryParse(state[i], out id)) selected.Add(id);
            }
            for (int i = 0; i < stars.Count; i++) stars[i].Used = false;
            HandStars();
            SwordStars();
            RetireUnused();
            UpdateHandVisibility();
            Paint();
        }

        void RetireUnused()
        {
            for (int i = stars.Count - 1; i >= 0; i--)
            {
                var star = stars[i];
                if (star.Used) continue;
                if (star.Rt != null)
                {
                    star.Rt.gameObject.SetActive(false);
                    Object.Destroy(star.Rt.gameObject);
                }
                stars.RemoveAt(i);
            }
        }

        public void Clear()
        {
            session = null;
            handLayout = null;
            handGroup = null;
            pendingCount = 0;
            acknowledged = 0;
            for (int i = 0; i < stars.Count; i++) stars[i].Used = false;
            RetireUnused();
        }

        public void Dispose()
        {
            Clear();
            if (on != null) Object.Destroy(on);
            if (off != null) Object.Destroy(off);
        }
    }
}
